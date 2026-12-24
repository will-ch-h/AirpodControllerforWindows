using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AirpodController.Engine.Transport;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Devices.Properties;
using Windows.Win32.Foundation;

namespace AirpodController.Engine.Interop;

/// <summary>Lists and watches one class of device interface through the configuration manager.</summary>
/// <remarks>Ported from winl2capsocket.cpp:35-99, with notifications in place of polling.</remarks>
internal sealed unsafe class DeviceInterfaces(Guid interfaceClass) : IDeviceInterfaces
{
    /// <summary>The interface our driver exposes for each connected AirPods. From winl2capsocket.cpp:16-18.</summary>
    internal static readonly Guid PodChannel = new("9eec98bb-3c54-45d4-a843-7900c4635e08");

    // Far above any real list or id; anything larger is treated as an error.
    private const int MaxListChars = 1 << 20;
    private const int MaxIdBytes = 4096;

    // Offsets in CM_NOTIFY_EVENT_DATA for a device interface.
    private const int LinkOffset = 24;

    public IReadOnlyList<string>? ListPresent()
    {
        Guid id = interfaceClass;
        const CM_GET_DEVICE_INTERFACE_LIST_FLAGS Present =
            CM_GET_DEVICE_INTERFACE_LIST_FLAGS.CM_GET_DEVICE_INTERFACE_LIST_PRESENT;

        // The list can grow between the two calls, so allow a few attempts.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            uint length;
            if (PInvoke.CM_Get_Device_Interface_List_Size(&length, &id, default, Present) != CONFIGRET.CR_SUCCESS
                || length is 0 or > MaxListChars)
            {
                return null;
            }

            char[] list = new char[length];
            CONFIGRET result;
            fixed (char* start = list)
            {
                result = PInvoke.CM_Get_Device_Interface_List(&id, default, new PZZWSTR(start), length, Present);
            }

            if (result == CONFIGRET.CR_SUCCESS)
            {
                return ParseList(list);
            }

            if (result != CONFIGRET.CR_BUFFER_SMALL)
            {
                return null;
            }
        }

        return null;
    }

    public Guid? FindContainerId(string path)
    {
        DEVPROPKEY instanceKey = PInvoke.DEVPKEY_Device_InstanceId;
        DEVPROPTYPE type;
        byte[] instance = new byte[MaxIdBytes];
        uint size = MaxIdBytes;
        fixed (char* name = path)
        fixed (byte* id = instance)
        {
            if (PInvoke.CM_Get_Device_Interface_Property(name, &instanceKey, &type, id, &size, 0)
                    != CONFIGRET.CR_SUCCESS
                || type != DEVPROPTYPE.DEVPROP_TYPE_STRING
                || size > MaxIdBytes
                || !MemoryMarshal.Cast<byte, char>(instance.AsSpan(0, (int)size)).Contains('\0'))
            {
                return null;
            }

            uint node;
            if (PInvoke.CM_Locate_DevNode(&node, new PWSTR((char*)id), CM_LOCATE_DEVNODE_FLAGS.CM_LOCATE_DEVNODE_NORMAL)
                != CONFIGRET.CR_SUCCESS)
            {
                return null;
            }

            DEVPROPKEY containerKey = PInvoke.DEVPKEY_Device_ContainerId;
            Guid container;
            size = (uint)sizeof(Guid);
            return PInvoke.CM_Get_DevNode_Property(node, &containerKey, &type, (byte*)&container, &size, 0)
                    == CONFIGRET.CR_SUCCESS
                && type == DEVPROPTYPE.DEVPROP_TYPE_GUID
                && size == sizeof(Guid)
                    ? container
                    : null;
        }
    }

    public IDisposable? Subscribe(Action<string, bool> onChange)
    {
        CM_NOTIFY_FILTER filter = new()
        {
            cbSize = (uint)sizeof(CM_NOTIFY_FILTER),
            FilterType = CM_NOTIFY_FILTER_TYPE.CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE,
        };
        filter.u.DeviceInterface.ClassGuid = interfaceClass;

        GCHandle context = GCHandle.Alloc(onChange);
        HCMNOTIFICATION notification;
        if (PInvoke.CM_Register_Notification(&filter, (void*)GCHandle.ToIntPtr(context), &OnNotify, &notification)
            != CONFIGRET.CR_SUCCESS)
        {
            context.Free();
            return null;
        }

        return new Subscription(notification, context);
    }

    /// <summary>Splits a list of null-terminated strings that ends with an empty one.</summary>
    internal static List<string> ParseList(ReadOnlySpan<char> list)
    {
        List<string> result = [];
        while (list.IndexOf('\0') is var end and > 0)
        {
            result.Add(list[..end].ToString());
            list = list[(end + 1)..];
        }

        return result;
    }

    /// <summary>Reads the path from a CM_NOTIFY_EVENT_DATA, using only the bytes Windows said are there.</summary>
    internal static string? ReadPath(ReadOnlySpan<byte> eventData)
    {
        if (eventData.Length < LinkOffset
            || BinaryPrimitives.ReadInt32LittleEndian(eventData)
                != (int)CM_NOTIFY_FILTER_TYPE.CM_NOTIFY_FILTER_TYPE_DEVICEINTERFACE)
        {
            return null;
        }

        ReadOnlySpan<char> link = MemoryMarshal.Cast<byte, char>(eventData[LinkOffset..]);
        int end = link.IndexOf('\0');
        return end > 0 ? link[..end].ToString() : null;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint OnNotify(
        HCMNOTIFICATION notification, void* context, CM_NOTIFY_ACTION action, CM_NOTIFY_EVENT_DATA* data, uint size)
    {
        try
        {
            bool arrived = action == CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEINTERFACEARRIVAL;
            if ((arrived || action == CM_NOTIFY_ACTION.CM_NOTIFY_ACTION_DEVICEINTERFACEREMOVAL)
                && size <= MaxListChars
                && ReadPath(new ReadOnlySpan<byte>(data, (int)size)) is { } path)
            {
                ((Action<string, bool>)GCHandle.FromIntPtr((nint)context).Target!)(path, arrived);
            }
        }
        catch (Exception)
        {
            // An exception must not cross into Windows. The handler only queues, so this is out of memory at worst.
        }

        return Win32Error.Success;
    }

    private sealed class Subscription(HCMNOTIFICATION notification, GCHandle context) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            // Waits for a callback in progress. If it fails, callbacks may continue, so the context must live on.
            if (Interlocked.Exchange(ref _disposed, 1) == 0
                && PInvoke.CM_Unregister_Notification(notification) == CONFIGRET.CR_SUCCESS)
            {
                context.Free();
            }
        }
    }
}
