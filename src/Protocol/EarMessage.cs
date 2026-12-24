using AirpodController.Contracts;

namespace AirpodController.Protocol;

/// <summary>
/// Where the pods are. Which pod is primary comes from <see cref="BatteryMessage.Primary"/>, so this cannot
/// be mapped to left and right until a battery message has arrived.
/// </summary>
/// <remarks>Ported from eardetection.hpp:34-90.</remarks>
public sealed record EarMessage(PodPlacement Primary, PodPlacement Secondary) : IPodMessage
{
    private const int PrimaryOffset = 6;
    private const int SecondaryOffset = 7;
    private const int Length = 8;

    internal static ReadOnlySpan<byte> Header => [0x04, 0x00, 0x04, 0x00, 0x06, 0x00];

    internal static EarMessage? Parse(ReadOnlySpan<byte> packet) =>
        packet.Length == Length && packet.StartsWith(Header)
            ? new EarMessage(Read(packet[PrimaryOffset]), Read(packet[SecondaryOffset]))
            : null;

    private static PodPlacement Read(byte value) => value switch
    {
        0x00 => PodPlacement.InEar,
        0x01 => PodPlacement.OutOfEar,
        0x02 => PodPlacement.InCase,
        _ => PodPlacement.Unknown,
    };
}
