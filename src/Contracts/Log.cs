using System.Text.RegularExpressions;

namespace AirpodController.Contracts;

public enum LogLevel { Debug, Info, Warning, Error }

/// <summary>
/// Diagnostic log, off unless a sink is supplied. Every message passes through <see cref="Redact.Scrub"/>.
/// </summary>
/// <remarks>
/// Scrubbing is a safety net, not permission: never pass keys, raw packets, addresses, serial numbers or
/// device names. Serial numbers and names have no recognisable shape, so nothing can catch them here.
/// </remarks>
public abstract class Log
{
    public static Log None { get; } = new NullLog();

    public virtual bool IsEnabled => true;

    public void Write(LogLevel level, string area, string message)
    {
        if (IsEnabled)
        {
            WriteScrubbed(level, area, Redact.Scrub(message));
        }
    }

    /// <summary>Logs only the exception's type and HRESULT: exception text can contain device paths.</summary>
    public void Write(LogLevel level, string area, string message, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Write(level, area, $"{message} ({exception.GetType().Name}, 0x{exception.HResult:X8})");
    }

    protected abstract void WriteScrubbed(LogLevel level, string area, string message);

    private sealed class NullLog : Log
    {
        public override bool IsEnabled => false;

        protected override void WriteScrubbed(LogLevel level, string area, string message)
        {
        }
    }
}

public static partial class Redact
{
    private const string Mark = "[redacted]";

    /// <summary>Removes anything shaped like an address, a key, a hex dump or a GUID.</summary>
    public static string Scrub(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return Sensitive().Replace(message, Mark);
    }

    // In order: GUIDs (a container id can embed the address), six or more separated hex pairs (addresses and
    // dumps), and unbroken runs of 12 or more hex digits (addresses in device paths, keys).
    [GeneratedRegex(
        @"[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}|(?:(?:0x)?[0-9a-f]{2}[:\-, ]{1,2}){5,}(?:0x)?[0-9a-f]{2}|[0-9a-f]{12,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Sensitive();
}
