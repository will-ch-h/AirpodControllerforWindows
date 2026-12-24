using System.Buffers.Binary;
using System.Security.Cryptography;
using AirpodController.Engine.Keys;
using AirpodController.Protocol;

namespace AirpodController.Engine.Ble;

/// <summary>Recognises and decrypts the broadcasts of one set of AirPods. Not for use by two threads at once.</summary>
/// <remarks>Ported from ble/bleutils.cpp:14-160, using Windows' own AES instead of OpenSSL.</remarks>
internal sealed class BroadcastCipher : IDisposable
{
    private const int HashMask = 0xFFFFFF;
    private const int BlockLength = 16;

    private readonly Aes _address;
    private readonly Aes _payload;

    /// <summary>Copies what it needs, so <paramref name="keys"/> can be disposed afterwards.</summary>
    public BroadcastCipher(PodKeys keys)
    {
        SetId = keys.SetId;

        // The AirPods send this key lowest byte first; AES takes it highest first. The other key is used as sent.
        Span<byte> irk = stackalloc byte[PodKeys.KeyLength];
        keys.Irk.CopyTo(irk);
        irk.Reverse();
        _address = Create(irk);
        CryptographicOperations.ZeroMemory(irk);
        _payload = Create(keys.EncryptionKey);
    }

    public string SetId { get; }

    /// <summary>
    /// True if this set made the address: its low half must be a hash of its high half (Bluetooth's "ah" function).
    /// One in 16 million strangers matches by chance.
    /// </summary>
    public bool Resolves(ulong address)
    {
        Span<byte> block = stackalloc byte[BlockLength];
        block.Clear();
        BinaryPrimitives.WriteUInt32BigEndian(block[^sizeof(uint)..], (uint)(address >> 24) & HashMask);
        Span<byte> hash = stackalloc byte[BlockLength];
        _address.EncryptEcb(block, hash, PaddingMode.None);
        return (BinaryPrimitives.ReadUInt32BigEndian(hash[^sizeof(uint)..]) & HashMask) == (address & HashMask);
    }

    /// <summary>False if the content makes no sense, which means the key is out of date.</summary>
    public bool TryDecrypt(ReadOnlySpan<byte> payload, out BleBattery battery)
    {
        battery = default;
        if (payload.Length != BlockLength)
        {
            return false;
        }

        // One block with a zero IV, as the old app used, is the same as ECB.
        Span<byte> plain = stackalloc byte[BlockLength];
        _payload.DecryptEcb(payload, plain, PaddingMode.None);
        return BleBattery.TryParse(plain, out battery);
    }

    /// <summary>Erases the keys.</summary>
    public void Dispose()
    {
        _address.Dispose();
        _payload.Dispose();
    }

    private static Aes Create(ReadOnlySpan<byte> key)
    {
        Aes aes = Aes.Create();
        aes.SetKey(key);
        return aes;
    }
}
