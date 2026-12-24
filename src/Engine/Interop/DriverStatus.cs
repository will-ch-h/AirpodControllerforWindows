using AirpodController.Engine.Transport;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Devices.Properties;
using Windows.Win32.Foundation;

namespace AirpodController.Engine.Interop;

/// <summary>
/// Looks at the Bluetooth service node that Windows creates when AirPods are paired. The driver's own interface
/// cannot answer this, because it exists only while the AirPods are connected.
/// </summary>
internal sealed unsafe class DriverStatus : IDriverStatus
{
    // The AirPods service. Followed by more text and the address, so ids must never be logged.
    private const string NodePrefix = @"BTHENUM\{74ec2172-0bad-4d01-8f77-997b2be0722a}";

    // Far above any real list; anything larger is treated as an error.
    private const int MaxListChars = 1 << 20;

    public bool IsDriverMissing()
    {
        // Every paired set has a node, so one working driver is enough to say it is installed.
        bool missing = false;
        foreach (string id in ListBluetoothNodes())
        {
            if (id.StartsWith(NodePrefix, StringComparison.OrdinalIgnoreCase) && HasDriver(id) is { } hasDriver)
            {
                if (hasDriver)
                {
                    return false;
                }

                missing = true;
            }
        }

        return missing;
    }

    private static List<string> ListBluetoothNodes()
    {
        // The list can grow between the two calls, so allow a few attempts.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            fixed (char* filter = "BTHENUM")
            {
                uint length;
                if (PInvoke.CM_Get_Device_ID_List_Size(&length, filter, PInvoke.CM_GETIDLIST_FILTER_ENUMERATOR)
                        != CONFIGRET.CR_SUCCESS
                    || length is 0 or > MaxListChars)
                {
                    return [];
                }

                char[] list = new char[length];
                CONFIGRET result;
                fixed (char* start = list)
                {
                    result = PInvoke.CM_Get_Device_ID_List(
                        filter, new PZZWSTR(start), length, PInvoke.CM_GETIDLIST_FILTER_ENUMERATOR);
                }

                if (result == CONFIGRET.CR_SUCCESS)
                {
                    return DeviceInterfaces.ParseList(list);
                }

                if (result != CONFIGRET.CR_BUFFER_SMALL)
                {
                    return [];
                }
            }
        }

        return [];
    }

    // Null if the node cannot be read, for example because it was just unpaired.
    private static bool? HasDriver(string id)
    {
        uint node;
        fixed (char* name = id)
        {
            // Phantom also finds nodes that are paired but not connected now.
            if (PInvoke.CM_Locate_DevNode(&node, new PWSTR(name), CM_LOCATE_DEVNODE_FLAGS.CM_LOCATE_DEVNODE_PHANTOM)
                != CONFIGRET.CR_SUCCESS)
            {
                return null;
            }
        }

        // Only whether a service is named matters, so the name itself is not read.
        DEVPROPKEY key = PInvoke.DEVPKEY_Device_Service;
        DEVPROPTYPE type;
        uint size = 0;
        CONFIGRET found = PInvoke.CM_Get_DevNode_Property(node, &key, &type, null, &size, 0);
        if (found == CONFIGRET.CR_NO_SUCH_VALUE)
        {
            return false;
        }

        if (found != CONFIGRET.CR_BUFFER_SMALL)
        {
            return null;
        }

        // One character is only the terminator.
        if (type != DEVPROPTYPE.DEVPROP_TYPE_STRING || size <= sizeof(char))
        {
            return false;
        }

        key = PInvoke.DEVPKEY_Device_ProblemCode;
        uint problem;
        size = sizeof(uint);
        bool hasProblemCode =
            PInvoke.CM_Get_DevNode_Property(node, &key, &type, (byte*)&problem, &size, 0) == CONFIGRET.CR_SUCCESS
            && type == DEVPROPTYPE.DEVPROP_TYPE_UINT32
            && size == sizeof(uint);

        // These two only mean that the AirPods are not connected now.
        return !hasProblemCode
            || (CM_PROB)problem is 0 or CM_PROB.CM_PROB_PHANTOM or CM_PROB.CM_PROB_DEVICE_NOT_THERE;
    }
}
