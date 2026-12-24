using AirpodController.Contracts;

namespace AirpodController.Protocol;

/// <summary>The values are the ones sent by the AirPods.</summary>
public enum BatteryPart
{
    Headset = 0x01,
    Right = 0x02,
    Left = 0x04,
    Case = 0x08,
}

public enum BatteryStatus { Unknown, Charging, Discharging, Disconnected }

/// <param name="Status">
/// Disconnected means the part is out of reach, such as a closed case. The old app kept showing its last level.
/// </param>
/// <param name="Level">The percentage is null when disconnected or not known.</param>
public readonly record struct BatteryReading(BatteryStatus Status, BatteryLevel Level);

/// <summary>Battery levels. A null part was not in the message.</summary>
/// <remarks>Ported from battery.hpp:71-155.</remarks>
public sealed record BatteryMessage : IPodMessage
{
    private const int CountOffset = 6;
    private const int EntriesOffset = 7;
    private const int EntryLength = 5;
    private const int MaxEntries = 3;

    public BatteryReading? Headset { get; private init; }

    public BatteryReading? Left { get; private init; }

    public BatteryReading? Right { get; private init; }

    public BatteryReading? Case { get; private init; }

    /// <summary>
    /// The pod listed first, which is the one <see cref="EarMessage.Primary"/> refers to. Null if only the
    /// case was listed: keep the previous primary then.
    /// </summary>
    public BatteryPart? Primary { get; private init; }

    internal static ReadOnlySpan<byte> Header => [0x04, 0x00, 0x04, 0x00, 0x04, 0x00];

    internal static BatteryMessage? Parse(ReadOnlySpan<byte> packet)
    {
        if (packet.Length <= CountOffset || !packet.StartsWith(Header))
        {
            return null;
        }

        int count = packet[CountOffset];
        if (count is < 1 or > MaxEntries || packet.Length != EntriesOffset + (count * EntryLength))
        {
            return null;
        }

        BatteryReading? headset = null, left = null, right = null, @case = null;
        BatteryPart? primary = null;
        for (ReadOnlySpan<byte> rest = packet[EntriesOffset..]; !rest.IsEmpty; rest = rest[EntryLength..])
        {
            // Type, 01, level, status, 01.
            if (rest[1] != 0x01 || rest[4] != 0x01)
            {
                return null;
            }

            BatteryPart part = (BatteryPart)rest[0];
            BatteryReading reading = Read(rest[2], rest[3]);
            bool isNew;
            switch (part)
            {
                case BatteryPart.Headset:
                    isNew = headset is null;
                    headset = reading;
                    break;
                case BatteryPart.Left:
                    isNew = left is null;
                    left = reading;
                    break;
                case BatteryPart.Right:
                    isNew = right is null;
                    right = reading;
                    break;
                case BatteryPart.Case:
                    isNew = @case is null;
                    @case = reading;
                    break;
                default:
                    return null;
            }

            if (!isNew)
            {
                return null;
            }

            if (part != BatteryPart.Case)
            {
                primary ??= part;
            }
        }

        return new BatteryMessage { Headset = headset, Left = left, Right = right, Case = @case, Primary = primary };
    }

    private static BatteryReading Read(byte level, byte rawStatus)
    {
        BatteryStatus status = rawStatus switch
        {
            0x01 => BatteryStatus.Charging,
            0x02 => BatteryStatus.Discharging,
            0x04 => BatteryStatus.Disconnected,
            _ => BatteryStatus.Unknown,
        };

        // Without a known status, 0 is far more likely to mean "no reading" than an empty battery.
        bool known = level <= 100
            && status != BatteryStatus.Disconnected
            && (level > 0 || status != BatteryStatus.Unknown);
        return new(status, new(known ? level : null, status == BatteryStatus.Charging));
    }
}
