using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using AirpodController.Contracts;

namespace AirpodController.Platform.Settings;

/// <summary>Keeps the user's choices as JSON in their local app data.</summary>
/// <remarks>
/// Replaces main.cpp:427-438. A save writes a second file and swaps it in, so a crash or power cut leaves either the
/// old settings or the new ones. A file that is missing, damaged or edited into nonsense gives the defaults.
/// </remarks>
[SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "Lives as long as the app, and this semaphore never creates the wait handle that would need disposing.")]
public sealed class SettingsStore : ISettingsStore
{
    private const string Area = "settings";

    // The real file is a few hundred bytes. Anything far larger is not ours.
    private const long MaxFileBytes = 64 * 1024;

    private readonly string _path;
    private readonly SemaphoreSlim _saving = new(1, 1);
    private volatile AppSettings _current;

    public SettingsStore(Log log)
        : this(DefaultPath, log)
    {
    }

    public SettingsStore(string path, Log log)
    {
        _path = path;
        _current = Load(path, log);
    }

    public event Action<AppSettings>? Changed;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AirpodController", "settings.json");

    public AppSettings Current => _current;

    /// <exception cref="IOException">The file could not be written. <see cref="Current"/> is unchanged.</exception>
    /// <exception cref="UnauthorizedAccessException">As above.</exception>
    public async Task SaveAsync(AppSettings settings, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await _saving.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (settings == _current)
            {
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string next = _path + ".new";
            await using (FileStream file = new(next, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(file, settings, SettingsJson.Default.AppSettings, ct)
                    .ConfigureAwait(false);

                // On disk before the swap; otherwise a power cut could leave an empty file in its place.
                file.Flush(flushToDisk: true);
            }

            File.Move(next, _path, overwrite: true);
            _current = settings;
        }
        finally
        {
            _saving.Release();
        }

        Changed?.Invoke(settings);
    }

    private static AppSettings Load(string path, Log log)
    {
        try
        {
            FileInfo file = new(path);
            if (!file.Exists)
            {
                return new AppSettings();
            }

            if (file.Length <= MaxFileBytes)
            {
                using FileStream stream = file.OpenRead();
                if (JsonSerializer.Deserialize(stream, SettingsJson.Default.AppSettings) is { } settings
                    && Enum.IsDefined(settings.Pause)
                    && Enum.IsDefined(settings.Transparency))
                {
                    return settings;
                }
            }

            log.Write(LogLevel.Warning, Area, "The settings file is not valid; using defaults");
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            log.Write(LogLevel.Warning, Area, "The settings file could not be read; using defaults", e);
        }

        return new AppSettings();
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class SettingsJson : JsonSerializerContext;
