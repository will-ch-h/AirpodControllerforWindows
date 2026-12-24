using System.Security.Cryptography;

namespace AirpodController.Engine.Keys;

/// <summary>The broadcast keys of one set of AirPods. Dispose it to erase them.</summary>
/// <remarks>Not a record: a record would print its members and share the buffers between copies.</remarks>
internal sealed class PodKeys : IDisposable
{
    public const int KeyLength = 16;

    // Pinned, so the garbage collector cannot leave copies behind.
    private readonly byte[] _irk = GC.AllocateUninitializedArray<byte>(KeyLength, pinned: true);
    private readonly byte[] _encryptionKey = GC.AllocateUninitializedArray<byte>(KeyLength, pinned: true);
    private bool _disposed;

    /// <param name="setId">From <see cref="Transport.PodDevice.SetId"/>.</param>
    /// <param name="irk">16 bytes, in the order the AirPods send them.</param>
    /// <param name="encryptionKey">16 bytes, in the order the AirPods send them.</param>
    public PodKeys(string setId, ReadOnlySpan<byte> irk, ReadOnlySpan<byte> encryptionKey)
    {
        SetId = setId;
        irk[..KeyLength].CopyTo(_irk);
        encryptionKey[..KeyLength].CopyTo(_encryptionKey);
    }

    public string SetId { get; }

    public ReadOnlySpan<byte> Irk
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _irk;
        }
    }

    public ReadOnlySpan<byte> EncryptionKey
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _encryptionKey;
        }
    }

    public override string ToString() => $"{nameof(PodKeys)} {{ [redacted] }}";

    public void Dispose()
    {
        _disposed = true;
        CryptographicOperations.ZeroMemory(_irk);
        CryptographicOperations.ZeroMemory(_encryptionKey);
    }
}
