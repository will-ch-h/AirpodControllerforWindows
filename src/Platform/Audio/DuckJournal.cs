using System.Text.Json;
using System.Text.Json.Serialization;
using AirpodController.Contracts;

namespace AirpodController.Platform.Audio;

/// <param name="Lowered">The level we left it at. If it is anything else later, the user has chosen a new one.</param>
internal sealed record DuckRecord(string OutputId, float Original, float Lowered)
{
    public bool IsValid => OutputId is { Length: > 0 and < 512 } && Original is >= 0 and <= 1 && Lowered is >= 0 and <= 1;
}

/// <summary>Remembers on disk that a volume is lowered. Not safe for use from two threads at once.</summary>
internal sealed class DuckJournal(string path, Log log)
{
    private const string Area = "ducker";
    private const long MaxFileBytes = 4096;

    private bool _loaded;
    private DuckRecord? _current;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirpodController", "volume.json");

    public DuckRecord? Current
    {
        get
        {
            if (!_loaded)
            {
                _loaded = true;
                _current = Load();
            }

            return _current;
        }
    }

    public void Save(DuckRecord record)
    {
        _loaded = true;
        _current = record;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(record, DuckJson.Default.DuckRecord));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write(LogLevel.Warning, Area, "Could not save the original volume", e);
        }
    }

    public void Clear()
    {
        _loaded = true;
        _current = null;
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            // Never saved.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log.Write(LogLevel.Warning, Area, "Could not remove the saved volume", e);
        }
    }

    private DuckRecord? Load()
    {
        try
        {
            FileInfo file = new(path);
            if (file.Exists && file.Length <= MaxFileBytes)
            {
                DuckRecord? record = JsonSerializer.Deserialize(File.ReadAllBytes(path), DuckJson.Default.DuckRecord);
                return record is { IsValid: true } ? record : null;
            }
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            log.Write(LogLevel.Warning, Area, "Could not read the saved volume", e);
        }

        return null;
    }
}

[JsonSerializable(typeof(DuckRecord))]
internal sealed partial class DuckJson : JsonSerializerContext;
