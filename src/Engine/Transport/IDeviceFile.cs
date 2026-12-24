namespace AirpodController.Engine.Transport;

/// <param name="Error">A Win32 error code, or 0.</param>
/// <param name="Bytes">As claimed by the driver: check it before use.</param>
internal readonly record struct IoResult(uint Error, uint Bytes);

/// <summary>One read or write that the driver may still be working on.</summary>
internal interface IPendingIo
{
    /// <summary>
    /// Completes only when the driver can no longer touch the buffer, which may be long after
    /// <see cref="Cancel"/>, or never. Never faults.
    /// </summary>
    Task<IoResult> Completion { get; }

    /// <summary>Asks the driver to stop. Returns at once; safe at any time.</summary>
    void Cancel();
}

/// <summary>An open device handle. Nothing here throws; failures arrive as results.</summary>
internal interface IDeviceFile
{
    /// <summary>Keeps <paramref name="buffer"/> alive and pinned until the operation completes.</summary>
    IPendingIo Read(byte[] buffer);

    /// <inheritdoc cref="Read"/>
    IPendingIo Write(byte[] buffer);

    /// <summary>Cancels everything and closes the handle. Can block: the driver waits for the Bluetooth disconnect.</summary>
    void Close();
}

internal interface IDeviceFileOpener
{
    /// <summary>Can block for as long as the driver likes. Never throws; returns null and a Win32 error instead.</summary>
    IDeviceFile? Open(string path, out uint error);
}

internal static class Win32Error
{
    public const uint Success = 0;
    public const uint FileNotFound = 2;
    public const uint PathNotFound = 3;
    public const uint AccessDenied = 5;
    public const uint InvalidHandle = 6;
    public const uint SharingViolation = 32;
    public const uint InsufficientBuffer = 122;
    public const uint Busy = 170;
    public const uint MoreData = 234;
    public const uint NoSuchDevice = 433;
    public const uint OperationAborted = 995;
    public const uint IoPending = 997;
    public const uint DeviceNotConnected = 1167;
}
