using System.Diagnostics.CodeAnalysis;
using System.Text;
using AirpodController.Contracts;

namespace AirpodController.Protocol;

/// <summary>Messages we send to the AirPods. The Try methods return false for a value that must not be sent.</summary>
/// <remarks>Ported from airpods_packets.h:135-144, 167-182 and main.cpp:300-328.</remarks>
public static class Commands
{
    /// <summary>The old app's limit, in UTF-16 units. At most 96 bytes of UTF-8, so the length byte cannot wrap.</summary>
    public const int MaxNameLength = 32;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Must be sent first; the AirPods ignore everything before it.</summary>
    public static ReadOnlySpan<byte> Handshake =>
        [0x00, 0x00, 0x04, 0x00, 0x01, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    /// <summary>
    /// Offset 6 is a feature bitmask. FF enables adaptive mode and conversation awareness while audio plays.
    /// </summary>
    public static ReadOnlySpan<byte> SetFeatures =>
        [0x04, 0x00, 0x04, 0x00, 0x4D, 0x00, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];

    /// <summary>Asks for battery, ear, mode and speech messages.</summary>
    public static ReadOnlySpan<byte> Subscribe =>
        [0x04, 0x00, 0x04, 0x00, 0x0F, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];

    /// <summary>Answered by <see cref="BleKeysMessage"/>.</summary>
    public static ReadOnlySpan<byte> RequestBleKeys => [0x04, 0x00, 0x04, 0x00, 0x30, 0x00, 0x05, 0x00];

    // Opcode 1A comes from the old code; docs/opcodes.md says 1E. To be confirmed on hardware.
    private static ReadOnlySpan<byte> RenameHeader => [0x04, 0x00, 0x04, 0x00, 0x1A, 0x00, 0x01];

    public static bool TrySetMode(ListeningMode mode, [NotNullWhen(true)] out byte[]? packet)
    {
        packet = ControlCommand.EncodeMode(mode);
        return packet is not null;
    }

    /// <param name="level">0 to 100. Anything else is refused, not clamped.</param>
    /// <param name="packet">The message to send.</param>
    public static bool TrySetAdaptiveLevel(int level, [NotNullWhen(true)] out byte[]? packet)
    {
        packet = ControlCommand.EncodeAdaptiveLevel(level);
        return packet is not null;
    }

    public static byte[] SetConversationAwareness(bool enabled) => ControlCommand.EncodeConversationAwareness(enabled);

    public static byte[] SetOneBudAnc(bool enabled) => ControlCommand.EncodeOneBudAnc(enabled);

    /// <summary>
    /// Refuses names that are blank, longer than <see cref="MaxNameLength"/>, not valid Unicode, or that
    /// contain control characters. The AirPods report names null-terminated, so a null would truncate it.
    /// </summary>
    public static bool TryRename(string? name, [NotNullWhen(true)] out byte[]? packet)
    {
        packet = null;
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength || !IsCleanText(name))
        {
            return false;
        }

        int size = StrictUtf8.GetByteCount(name);
        int sizeOffset = RenameHeader.Length;
        packet = new byte[sizeOffset + 2 + size];
        RenameHeader.CopyTo(packet);
        packet[sizeOffset] = checked((byte)size);
        StrictUtf8.GetBytes(name, packet.AsSpan(sizeOffset + 2));
        return true;
    }

    private static bool IsCleanText(string name)
    {
        ReadOnlySpan<char> rest = name;
        while (!rest.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(rest, out Rune rune, out int used) != System.Buffers.OperationStatus.Done
                || Rune.IsControl(rune))
            {
                return false;
            }

            rest = rest[used..];
        }

        return true;
    }
}
