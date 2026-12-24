using System.Security.Cryptography;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Cryptography;

namespace AirpodController.Engine.Interop;

/// <summary>Encrypts data so that only this Windows user can read it (DPAPI).</summary>
internal static unsafe class DataProtection
{
    // Nothing we store comes close; a larger answer is refused before it is copied.
    private const uint MaxSize = 64 * 1024;

    /// <summary>Null if Windows refused.</summary>
    public static byte[]? Protect(ReadOnlySpan<byte> secret)
    {
        fixed (byte* data = secret)
        {
            CRYPT_INTEGER_BLOB input = new() { cbData = (uint)secret.Length, pbData = data };
            CRYPT_INTEGER_BLOB output = default;
            return PInvoke.CryptProtectData(
                &input, default(PCWSTR), null, null, null, PInvoke.CRYPTPROTECT_UI_FORBIDDEN, &output)
                ? Take(output)
                : null;
        }
    }

    /// <summary>
    /// Null if the data is damaged or belongs to another user. The result is pinned so that the caller can erase it.
    /// </summary>
    public static byte[]? Unprotect(ReadOnlySpan<byte> data)
    {
        fixed (byte* start = data)
        {
            CRYPT_INTEGER_BLOB input = new() { cbData = (uint)data.Length, pbData = start };
            CRYPT_INTEGER_BLOB output = default;
            return PInvoke.CryptUnprotectData(
                &input, null, null, null, null, PInvoke.CRYPTPROTECT_UI_FORBIDDEN, &output)
                ? Take(output)
                : null;
        }
    }

    // Copies what Windows allocated, then erases and frees the original.
    private static byte[]? Take(CRYPT_INTEGER_BLOB blob)
    {
        if (blob.pbData == null)
        {
            return null;
        }

        try
        {
            if (blob.cbData > MaxSize)
            {
                return null;
            }

            byte[] copy = GC.AllocateUninitializedArray<byte>((int)blob.cbData, pinned: true);
            new ReadOnlySpan<byte>(blob.pbData, copy.Length).CopyTo(copy);
            return copy;
        }
        finally
        {
            if (blob.cbData <= int.MaxValue)
            {
                CryptographicOperations.ZeroMemory(new Span<byte>(blob.pbData, (int)blob.cbData));
            }

            PInvoke.LocalFree(new HLOCAL(blob.pbData));
        }
    }
}
