using System.Text;
using AirpodController.Contracts;

namespace AirpodController.Protocol;

/// <summary>
/// Name and model. The message also carries serial numbers; they are never decoded. The strings are exactly
/// what the device sent, so treat them as untrusted text, and they are left out of <see cref="ToString"/>.
/// </summary>
/// <remarks>Ported from main.cpp:543-593.</remarks>
public sealed record MetadataMessage : IPodMessage
{
    private const int UnknownFieldLength = 6;

    /// <summary>Null if missing or empty.</summary>
    public string? Name { get; private init; }

    /// <summary>Null if missing or empty.</summary>
    public string? ModelNumber { get; private init; }

    /// <summary>Null if missing or empty.</summary>
    public string? Manufacturer { get; private init; }

    public PodModel Model { get; private init; }

    internal static ReadOnlySpan<byte> Header => [0x04, 0x00, 0x04, 0x00, 0x1D];

    public override string ToString() => $"{nameof(MetadataMessage)} {{ Model = {Model} }}";

    internal static MetadataMessage? Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < Header.Length + UnknownFieldLength || !packet.StartsWith(Header))
        {
            return null;
        }

        ReadOnlySpan<byte> rest = packet[(Header.Length + UnknownFieldLength)..];
        string? name = ReadString(ref rest);
        string? modelNumber = ReadString(ref rest);
        string? manufacturer = ReadString(ref rest);
        return new MetadataMessage
        {
            Name = name,
            ModelNumber = modelNumber,
            Manufacturer = manufacturer,
            Model = PodModels.FromModelNumber(modelNumber),
        };
    }

    // Invalid UTF-8 becomes U+FFFD. A missing terminator ends the string at the end of the packet.
    private static string? ReadString(ref ReadOnlySpan<byte> rest)
    {
        int end = rest.IndexOf((byte)0);
        ReadOnlySpan<byte> text = end < 0 ? rest : rest[..end];
        rest = end < 0 ? [] : rest[(end + 1)..];
        return text.IsEmpty ? null : Encoding.UTF8.GetString(text);
    }
}
