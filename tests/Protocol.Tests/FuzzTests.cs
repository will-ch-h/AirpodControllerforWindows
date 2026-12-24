using System.Collections.Concurrent;
using System.Diagnostics;

namespace AirpodController.Protocol.Tests;

[TestClass]
public sealed class FuzzTests
{
    private const int Seed = 20261224;
    private const int Inputs = 10_000_000;

    // Fixed, so the inputs do not depend on how many cores the machine has.
    private const int Chunks = 200;
    private const int MaxLength = 1100;
    private const int HeaderLength = 7;

    public required TestContext TestContext { get; init; }

    /// <summary>
    /// The library has no unsafe code, so reading outside a packet always throws and is caught here.
    /// </summary>
    [TestMethod]
    [DoNotParallelize]
    public void Ten_million_random_and_mutated_inputs_are_safe()
    {
        ConcurrentDictionary<Type, int> totals = new();
        Stopwatch time = Stopwatch.StartNew();

        Parallel.For(0, Chunks, new ParallelOptions { CancellationToken = TestContext.CancellationToken }, chunk =>
        {
            foreach ((Type type, int count) in RunChunk(chunk))
            {
                totals.AddOrUpdate(type, count, (_, total) => total + count);
            }
        });

        TestContext.WriteLine($"Seed {Seed}, {totals.Values.Sum():N0} inputs in {time.Elapsed.TotalSeconds:F1} s");
        foreach ((Type type, int count) in totals.OrderBy(pair => pair.Key.Name, StringComparer.Ordinal))
        {
            TestContext.WriteLine($"{type.Name}: {count:N0}");
        }

        Assert.AreEqual(Inputs, totals.Values.Sum());

        // Without this the run could pass while never getting past the header checks.
        foreach (Type type in typeof(IPodMessage).Assembly.GetTypes()
            .Where(type => type.IsClass && type.IsAssignableTo(typeof(IPodMessage))))
        {
            Assert.IsGreaterThan(1000, totals.GetValueOrDefault(type), $"{type.Name} was hardly reached.");
        }
    }

    private static Dictionary<Type, int> RunChunk(int chunk)
    {
        Random random = new(unchecked(Seed + (chunk * 7919)));
        byte[] buffer = new byte[MaxLength];
        Dictionary<Type, int> counts = [];
        for (int i = 0; i < Inputs / Chunks; i++)
        {
            ReadOnlySpan<byte> packet = (i % 4) switch
            {
                0 => RandomBytes(random, buffer),
                1 => RandomBody(random, buffer),
                _ => Mutated(random, buffer),
            };

            try
            {
                Type type = MessageChecks.DecodeAndCheck(packet);
                counts[type] = counts.GetValueOrDefault(type) + 1;
            }
            catch (Exception e)
            {
                throw new AssertFailedException(
                    $"Seed {Seed}, chunk {chunk}, input {i}: {Convert.ToHexString(packet)}", e);
            }
        }

        return counts;
    }

    private static int RandomLength(Random random) => random.Next(random.Next(8) == 0 ? MaxLength + 1 : 64);

    private static ReadOnlySpan<byte> RandomBytes(Random random, byte[] buffer)
    {
        Span<byte> packet = buffer.AsSpan(0, RandomLength(random));
        random.NextBytes(packet);
        return packet;
    }

    /// <summary>A real header with a random body.</summary>
    private static ReadOnlySpan<byte> RandomBody(Random random, byte[] buffer)
    {
        Span<byte> packet = buffer.AsSpan(0, RandomLength(random));
        random.NextBytes(packet);
        byte[] sample = Pick(random);
        int kept = Math.Min(random.Next(4, 10), Math.Min(sample.Length, packet.Length));
        sample.AsSpan(0, kept).CopyTo(packet);
        return packet;
    }

    /// <summary>A valid message with one to four edits.</summary>
    private static ReadOnlySpan<byte> Mutated(Random random, byte[] buffer)
    {
        byte[] sample = Pick(random);
        sample.CopyTo(buffer, 0);
        int length = sample.Length;
        for (int edits = random.Next(1, 5); edits > 0; edits--)
        {
            switch (random.Next(6))
            {
                case 0 when length > 0:
                    buffer[random.Next(length)] ^= (byte)(1 << random.Next(8));
                    break;
                case 1 when length > 0:
                    buffer[random.Next(length)] = (byte)random.Next(256);
                    break;
                case 2 when length > 0:
                    ReadOnlySpan<byte> edges = [0x00, 0x01, 0x7F, 0x80, 0xFF];
                    buffer[random.Next(length)] = edges[random.Next(edges.Length)];
                    break;
                case 3:
                    length = random.Next(length + 1);
                    break;
                case 4:
                    int added = random.Next(1, 32);
                    random.NextBytes(buffer.AsSpan(length, added));
                    length += added;
                    break;
                case 5:
                    // Splice in part of another message.
                    byte[] other = Pick(random);
                    int from = random.Next(other.Length);
                    int at = random.Next(length + 1);
                    other.AsSpan(from).CopyTo(buffer.AsSpan(at));
                    length = Math.Max(length, at + other.Length - from);
                    break;
            }
        }

        // Most edits to a header only make the message unknown, so half the time keep it and test the body.
        Span<byte> packet = buffer.AsSpan(0, length);
        if (random.Next(2) == 0)
        {
            sample.AsSpan(0, Math.Min(HeaderLength, Math.Min(sample.Length, length))).CopyTo(packet);
        }

        return packet;
    }

    private static byte[] Pick(Random random) => Samples.All[random.Next(Samples.All.Length)];
}
