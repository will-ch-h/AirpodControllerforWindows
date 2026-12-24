using System.Security.Cryptography;
using AirpodController.Contracts;
using AirpodController.Engine.Interop;
using AirpodController.Protocol;

namespace AirpodController.Engine.Keys;

/// <summary>Keeps the broadcast keys in one file that only this Windows user can decrypt.</summary>
/// <remarks>
/// Replaces deviceinfo.hpp:179-198, which kept them readable in the registry. The whole content is encrypted,
/// including which set each key belongs to. A missing, damaged or foreign file means no keys; saving replaces it.
/// Use from one thread at a time.
/// </remarks>
internal sealed class KeyStore(string folder, Log log)
{
    private const string Area = "keys";
    private const string FileName = "keys.dat";

    // A version, then per set: the id's 32 bytes, the IRK and the encryption key.
    private const byte Version = 1;
    private const int IdLength = SHA256.HashSizeInBytes;
    private const int EntryLength = IdLength + (2 * PodKeys.KeyLength);
    private const int MaxSets = 8;

    // Eight sets need about 800 bytes once encrypted.
    private const int MaxFileSize = 4096;

    private readonly string _path = Path.Combine(folder, FileName);

    // False if Windows did not name the user's folder. A relative path must never be used instead.
    private bool HasFolder => Path.IsPathFullyQualified(folder);

    public static KeyStore ForCurrentUser(Log log) => new(
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
            "AirpodController"),
        log);

    /// <summary>The stored keys, newest first. The caller must dispose each.</summary>
    public List<PodKeys> Load()
    {
        byte[]? content = null;
        try
        {
            content = ReadFile() is { } file ? DataProtection.Unprotect(file) : null;
            return content is null ? [] : Parse(content);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write(LogLevel.Warning, Area, "Could not read the stored keys", e);
            return [];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
        }
    }

    /// <summary>Adds or replaces the keys of one set. False if they are unusable or could not be saved.</summary>
    public bool Save(string setId, BleKeysMessage keys)
    {
        // A key of zeros is no secret: anyone could send broadcasts that match it.
        if (!keys.Irk.ContainsAnyExcept((byte)0) || !keys.EncryptionKey.ContainsAnyExcept((byte)0))
        {
            return false;
        }

        List<PodKeys> sets = Load();
        byte[]? content = null;
        try
        {
            sets.Insert(0, new PodKeys(setId, keys.Irk, keys.EncryptionKey));
            content = Format([.. sets.DistinctBy(s => s.SetId).Take(MaxSets)]);
            if (DataProtection.Protect(content) is not { } file)
            {
                log.Write(LogLevel.Warning, Area, "Windows could not encrypt the keys; not stored");
                return false;
            }

            WriteFile(file);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write(LogLevel.Warning, Area, "Could not store the keys", e);
            return false;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(content);
            sets.ForEach(s => s.Dispose());
        }
    }

    /// <summary>Deletes all stored keys. False if the file could not be deleted.</summary>
    public bool Clear()
    {
        try
        {
            if (HasFolder)
            {
                File.Delete(_path);
            }

            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write(LogLevel.Warning, Area, "Could not delete the stored keys", e);
            return false;
        }
    }

    private static List<PodKeys> Parse(ReadOnlySpan<byte> content)
    {
        List<PodKeys> sets = [];
        if (content.IsEmpty || content[0] != Version || (content.Length - 1) % EntryLength != 0)
        {
            return sets;
        }

        for (content = content[1..]; !content.IsEmpty && sets.Count < MaxSets; content = content[EntryLength..])
        {
            sets.Add(new PodKeys(
                Convert.ToHexString(content[..IdLength]),
                content.Slice(IdLength, PodKeys.KeyLength),
                content.Slice(IdLength + PodKeys.KeyLength, PodKeys.KeyLength)));
        }

        return sets;
    }

    private static byte[] Format(PodKeys[] sets)
    {
        byte[] content = GC.AllocateArray<byte>(1 + (sets.Length * EntryLength), pinned: true);
        content[0] = Version;
        Span<byte> rest = content.AsSpan(1);
        foreach (PodKeys set in sets)
        {
            Convert.FromHexString(set.SetId).CopyTo(rest);
            set.Irk.CopyTo(rest[IdLength..]);
            set.EncryptionKey.CopyTo(rest[(IdLength + PodKeys.KeyLength)..]);
            rest = rest[EntryLength..];
        }

        return content;
    }

    private byte[]? ReadFile()
    {
        if (!HasFolder || !File.Exists(_path))
        {
            return null;
        }

        using FileStream file = File.OpenRead(_path);
        if (file.Length is 0 or > MaxFileSize)
        {
            log.Write(LogLevel.Warning, Area, "The stored keys have an impossible size; ignored");
            return null;
        }

        byte[] content = new byte[file.Length];
        file.ReadExactly(content);
        return content;
    }

    // Written beside the old file and then swapped in, so a crash leaves either the old keys or the new ones.
    private void WriteFile(byte[] content)
    {
        if (!HasFolder)
        {
            throw new DirectoryNotFoundException();
        }

        Directory.CreateDirectory(folder);
        string temporary = _path + ".tmp";
        using (FileStream file = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(content);
            file.Flush(flushToDisk: true);
        }

        File.Move(temporary, _path, overwrite: true);
    }
}
