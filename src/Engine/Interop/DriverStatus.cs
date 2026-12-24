using System.Buffers;
using AirpodController.Engine.Transport;
using Microsoft.Win32;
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

    // Far above any real version, such as 19.57.43.736.
    private const int MaxVersionChars = 64;

    private static readonly SearchValues<char> VersionChars = SearchValues.Create("0123456789.");

    // The driver's service, under its old and its new name.
    private static readonly string[] ServiceKeys =
    [
        @"SYSTEM\CurrentControlSet\Services\BthEchoSampleCli",
        @"SYSTEM\CurrentControlSet\Services\L2capBridge",
    ];

    public bool IsDriverMissing()
    {
        // Every paired set has a node, so one working driver is enough to say it is installed.
        bool missing = false;
        foreach (string id in ListPodNodes() ?? [])
        {
            switch (Inspect(id, out _))
            {
                case DriverCondition.Working:
                    return false;
                case DriverCondition.NotInstalled or DriverCondition.NotWorking:
                    missing = true;
                    break;
            }
        }

        return missing;
    }

    /// <summary>The best driver found on any paired set. Can throw if the registry cannot be read.</summary>
    public static DriverInfo ReadInfo()
    {
        if (ListPodNodes() is not { } ids)
        {
            return default;
        }

        if (ids.Count == 0)
        {
            return new DriverInfo(IsServiceRegistered() ? DriverCondition.Working : DriverCondition.NotInstalled, null);
        }

        DriverInfo best = default;
        foreach (string id in ids)
        {
            // The conditions are declared from worst to best.
            DriverCondition condition = Inspect(id, out uint node);
            if (condition > best.Condition)
            {
                best = new DriverInfo(
                    condition, condition == DriverCondition.NotInstalled ? null : ReadVersion(node));
            }
        }

        return best;
    }

    private static bool IsServiceRegistered()
    {
        foreach (string name in ServiceKeys)
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(name, writable: false);
            if (key is not null)
            {
                return true;
            }
        }

        return false;
    }

    // Null if Windows could not list the nodes.
    private static List<string>? ListPodNodes()
    {
        List<string>? ids = ListBluetoothNodes();
        ids?.RemoveAll(id => !id.StartsWith(NodePrefix, StringComparison.OrdinalIgnoreCase));
        return ids;
    }

    private static List<string>? ListBluetoothNodes()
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
                    return null;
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
                    return null;
                }
            }
        }

        return null;
    }

    // Unknown if the node cannot be read, for example because it was just unpaired.
    private static DriverCondition Inspect(string id, out uint node)
    {
        fixed (uint* found = &node)
        fixed (char* name = id)
        {
            // Phantom also finds nodes that are paired but not connected now.
            if (PInvoke.CM_Locate_DevNode(found, new PWSTR(name), CM_LOCATE_DEVNODE_FLAGS.CM_LOCATE_DEVNODE_PHANTOM)
                != CONFIGRET.CR_SUCCESS)
            {
                return DriverCondition.Unknown;
            }
        }

        // Only whether a service is named matters, so the name itself is not read.
        DEVPROPKEY key = PInvoke.DEVPKEY_Device_Service;
        DEVPROPTYPE type;
        uint size = 0;
        CONFIGRET result = PInvoke.CM_Get_DevNode_Property(node, &key, &type, null, &size, 0);
        if (result == CONFIGRET.CR_NO_SUCH_VALUE)
        {
            return DriverCondition.NotInstalled;
        }

        if (result != CONFIGRET.CR_BUFFER_SMALL)
        {
            return DriverCondition.Unknown;
        }

        // One character is only the terminator.
        if (type != DEVPROPTYPE.DEVPROP_TYPE_STRING || size <= sizeof(char))
        {
            return DriverCondition.NotInstalled;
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
            || (CM_PROB)problem is 0 or CM_PROB.CM_PROB_PHANTOM or CM_PROB.CM_PROB_DEVICE_NOT_THERE
                ? DriverCondition.Working
                : DriverCondition.NotWorking;
    }

    // Null if there is no version, or if it is not plain digits and dots.
    private static string? ReadVersion(uint node)
    {
        char* buffer = stackalloc char[MaxVersionChars];
        DEVPROPKEY key = PInvoke.DEVPKEY_Device_DriverVersion;
        DEVPROPTYPE type;
        uint size = MaxVersionChars * sizeof(char);
        if (PInvoke.CM_Get_DevNode_Property(node, &key, &type, (byte*)buffer, &size, 0) != CONFIGRET.CR_SUCCESS
            || type != DEVPROPTYPE.DEVPROP_TYPE_STRING
            || size > MaxVersionChars * sizeof(char))
        {
            return null;
        }

        ReadOnlySpan<char> version = new ReadOnlySpan<char>(buffer, (int)(size / sizeof(char))).TrimEnd('\0');
        return version.IsEmpty || version.ContainsAnyExcept(VersionChars) ? null : version.ToString();
    }
}
