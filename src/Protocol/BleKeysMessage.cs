using System.Security.Cryptography;

namespace AirpodController.Protocol;

/// <summary>
/// The two secrets that identify and decrypt this device's broadcasts. Dispose it to erase them.
/// </summary>
/// <remarks>
/// Deliberately not a record: a record would print its members and share the buffers between copies.
/// Ported from airpods_packets.h:181-228.
/// </remarks>
public sealed class BleKeysMessage : IPodMessage, IDisposable
{
    public const int KeyLength = 16;

    private const byte IrkType = 0x01;
    private const byte EncryptionKeyType = 0x04;
    private const int KeyOffset = 4;
    private const int EntryLength = KeyOffset + KeyLength;

    private readonly byte[] _irk;
    private readonly byte[] _encryptionKey;
    private bool _disposed;

    private BleKeysMessage(ReadOnlySpan<byte> irk, ReadOnlySpan<byte> encryptionKey)
    {
        _irk = CopyPinned(irk);
        _encryptionKey = CopyPinned(encryptionKey);
    }

    /// <summary>Resolves the device's changing addresses. Valid until disposed; never log it.</summary>
    public ReadOnlySpan<byte> Irk
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _irk;
        }
    }

    /// <summary>Decrypts the broadcast payload. Valid until disposed; never log it.</summary>
    public ReadOnlySpan<byte> EncryptionKey
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _encryptionKey;
        }
    }

    internal static ReadOnlySpan<byte> Header => [0x04, 0x00, 0x04, 0x00, 0x31, 0x00, 0x02];

    public override string ToString() => $"{nameof(BleKeysMessage)} {{ [redacted] }}";

    public void Dispose()
    {
        _disposed = true;
        CryptographicOperations.ZeroMemory(_irk);
        CryptographicOperations.ZeroMemory(_encryptionKey);
    }

    internal static BleKeysMessage? Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < Header.Length + (2 * EntryLength) || !packet.StartsWith(Header))
        {
            return null;
        }

        ReadOnlySpan<byte> irk = packet.Slice(Header.Length, EntryLength);
        ReadOnlySpan<byte> encryptionKey = packet.Slice(Header.Length + EntryLength, EntryLength);
        return IsKey(irk, IrkType) && IsKey(encryptionKey, EncryptionKeyType)
            ? new BleKeysMessage(irk[KeyOffset..], encryptionKey[KeyOffset..])
            : null;
    }

    // Pinned, so the garbage collector cannot move the key and leave a copy that Dispose never erases.
    private static byte[] CopyPinned(ReadOnlySpan<byte> key)
    {
        byte[] copy = GC.AllocateUninitializedArray<byte>(key.Length, pinned: true);
        key.CopyTo(copy);
        return copy;
    }

    // Type, length as two big-endian bytes, one reserved byte, then the key.
    private static bool IsKey(ReadOnlySpan<byte> entry, byte type) =>
        entry[0] == type && entry[1] == 0 && entry[2] == KeyLength;
}
