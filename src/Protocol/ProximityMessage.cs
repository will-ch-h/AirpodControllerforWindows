using System.Buffers.Binary;
using AirpodController.Contracts;

namespace AirpodController.Protocol;

/// <summary>
/// The readable part of what AirPods broadcast. Anyone can send one, so believe it only once the sender's address
/// has been resolved.
/// </summary>
/// <param name="Model">Unknown for models whose broadcast number is not known here.</param>
/// <param name="IsLeftPrimary">Which pod the first battery level belongs to.</param>
/// <param name="IsSenderInCase">Only then is the case's level current.</param>
/// <remarks>Ported from ble/blemanager.cpp:120-216. That checked for 10 bytes and then read the eleventh.</remarks>
public readonly record struct ProximityMessage(PodModel Model, bool IsLeftPrimary, bool IsSenderInCase)
{
    public const int MinLength = PayloadOffset + PayloadLength;
    public const int PayloadLength = 16;

    private const byte ProximityType = 0x07;
    private const byte PairingMode = 0x00;
    private const int ModeOffset = 2;
    private const int ModelOffset = 3;
    private const int StatusOffset = 5;
    private const int PayloadOffset = 11;

    /// <param name="data">Apple's manufacturer data, without the company id.</param>
    /// <param name="message">The readable part.</param>
    /// <param name="payload">The encrypted part, a slice of <paramref name="data"/>.</param>
    public static bool TryParse(ReadOnlySpan<byte> data, out ProximityMessage message, out ReadOnlySpan<byte> payload)
    {
        message = default;
        payload = default;

        // While pairing, the same bytes mean other things.
        if (data.Length < MinLength || data[0] != ProximityType || data[ModeOffset] == PairingMode)
        {
            return false;
        }

        byte status = data[StatusOffset];
        message = new ProximityMessage(
            ModelFrom(BinaryPrimitives.ReadUInt16BigEndian(data[ModelOffset..])),
            IsLeftPrimary: (status & 0x20) != 0,
            IsSenderInCase: (status & 0x40) != 0);
        payload = data.Slice(PayloadOffset, PayloadLength);
        return true;
    }

    // From ble/blemanager.cpp:8-26.
    private static PodModel ModelFrom(ushort number) => number switch
    {
        0x0220 => PodModel.AirPods1,
        0x0F20 => PodModel.AirPods2,
        0x1320 => PodModel.AirPods3,
        0x1920 => PodModel.AirPods4,
        0x1B20 => PodModel.AirPods4Anc,
        0x0A20 => PodModel.AirPodsMaxLightning,
        0x1F20 => PodModel.AirPodsMaxUsbC,
        0x0E20 => PodModel.AirPodsPro,
        0x1420 => PodModel.AirPodsPro2Lightning,
        0x2420 => PodModel.AirPodsPro2UsbC,
        _ => PodModel.Unknown,
    };
}
