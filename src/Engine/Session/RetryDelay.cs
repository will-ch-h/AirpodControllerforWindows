namespace AirpodController.Engine.Session;

/// <summary>How long to wait before connecting again: 1.5 seconds at first, then twice as long each time, up to 30.</summary>
/// <remarks>
/// Adapted from main.cpp:633-651, which waited 1.5 seconds, never reset its counter after a success, and was bypassed
/// by a 2 second poll.
/// </remarks>
internal sealed class RetryDelay
{
    private static readonly TimeSpan First = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(30);

    /// <summary>Calls are hung in the driver. Only time can free them, so asking often is pointless.</summary>
    private static readonly TimeSpan WhenStuck = TimeSpan.FromMinutes(2);

    // Reaches the longest delay well before the shift could overflow.
    private const int MaxDoublings = 5;

    private int _failures;

    public void Reset() => _failures = 0;

    /// <summary>Varied by up to 20% either way, so it never falls into step with something else that repeats.</summary>
    public TimeSpan Next(bool stuck)
    {
        TimeSpan delay = First * (1 << _failures);
        _failures = Math.Min(_failures + 1, MaxDoublings);
        if (stuck)
        {
            delay = WhenStuck;
        }
        else if (delay > Longest)
        {
            delay = Longest;
        }

        return delay * (0.8 + (0.4 * Random.Shared.NextDouble()));
    }
}
