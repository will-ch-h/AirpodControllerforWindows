using AirpodController.Contracts;

namespace AirpodController.Protocol;

/// <summary>Battery levels from a decrypted broadcast. Null means the AirPods did not say.</summary>
/// <param name="Primary">The pod that <see cref="ProximityMessage.IsLeftPrimary"/> tells the side of.</param>
/// <param name="Secondary">The other pod.</param>
/// <param name="Case">The case.</param>
/// <remarks>Ported from battery.hpp:157-224 and 280-285.</remarks>
public readonly record struct BleBattery(BatteryLevel? Primary, BatteryLevel? Secondary, BatteryLevel? Case)
{
    private const int NotKnown = 0x7F;

    /// <summary>False if a level is impossible, which means the payload was decrypted with the wrong key.</summary>
    public static bool TryParse(ReadOnlySpan<byte> payload, out BleBattery battery)
    {
        battery = default;
        if (payload.Length != ProximityMessage.PayloadLength
            || !TryRead(payload[1], out BatteryLevel? primary)
            || !TryRead(payload[2], out BatteryLevel? secondary)
            || !TryRead(payload[3], out BatteryLevel? @case))
        {
            return false;
        }

        battery = new BleBattery(primary, secondary, @case);
        return true;
    }

    // The top bit means charging, the rest is the percentage.
    private static bool TryRead(byte value, out BatteryLevel? level)
    {
        int percent = value & 0x7F;
        level = percent == NotKnown ? null : new BatteryLevel(percent, (value & 0x80) != 0);
        return percent is <= 100 or NotKnown;
    }
}
