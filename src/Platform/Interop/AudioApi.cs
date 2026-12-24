using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using AirpodController.Platform.Audio;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.Media.Audio.Endpoints;
using Windows.Win32.System.Com;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;
using Windows.Win32.UI.Shell.PropertiesSystem;

namespace AirpodController.Platform.Interop;

/// <summary>Windows audio outputs: which exist, which is the default, and their volume.</summary>
/// <remarks>
/// Ported from windowsaudiocontroller.cpp:127-253 and 379-439. Call only from thread pool threads: the calls can take
/// a while, and these objects expect a multithreaded apartment. Lives as long as the app, so nothing is released.
/// </remarks>
internal sealed unsafe class AudioApi : IEndpointVolume
{
    private static readonly Guid DeviceEnumeratorClass = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly StrategyBasedComWrappers Wrappers = new();

    // The same id that the driver's device node carries, which is how an output is matched to its AirPods.
    private static readonly PROPERTYKEY ContainerIdKey = new()
    {
        fmtid = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"),
        pid = 2,
    };

    private readonly IMMDeviceEnumerator* _devices;
    private IMMNotificationClient* _client;

    private AudioApi(IMMDeviceEnumerator* devices) => _devices = devices;

    /// <summary>Null if Windows audio is not available.</summary>
    public static AudioApi? Create() =>
        PInvoke.CoCreateInstance(
            DeviceEnumeratorClass, null, CLSCTX.CLSCTX_INPROC_SERVER, out IMMDeviceEnumerator* devices).Succeeded
            ? new AudioApi(devices)
            : null;

    /// <summary>Calls back on a Windows audio thread, which must not be held up.</summary>
    public bool Subscribe(Action changed)
    {
        nint unknown = Wrappers.GetOrCreateComInterfaceForObject(
            new NotificationClient(changed), CreateComInterfaceFlags.None);
        Guid id = typeof(INotificationClient).GUID;
        int result = Marshal.QueryInterface(unknown, in id, out nint client);
        Marshal.Release(unknown);
        if (result < 0)
        {
            return false;
        }

        // The reference is kept, so Windows can never call an object that is gone.
        _client = (IMMNotificationClient*)client;
        return _devices->RegisterEndpointNotificationCallback(_client).Succeeded;
    }

    public void Unsubscribe()
    {
        if (_client != null)
        {
            _ = _devices->UnregisterEndpointNotificationCallback(_client);
        }
    }

    public AudioOutput? DefaultOutput()
    {
        IMMDevice* device;
        if (_devices->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eConsole, &device).Failed)
        {
            return null;
        }

        AudioOutput? output = Describe(device);
        device->Release();
        return output;
    }

    public List<AudioOutput> ActiveOutputs()
    {
        List<AudioOutput> outputs = [];
        IMMDeviceCollection* list;
        if (_devices->EnumAudioEndpoints(EDataFlow.eRender, DEVICE_STATE.DEVICE_STATE_ACTIVE, &list).Failed)
        {
            return outputs;
        }

        if (list->GetCount(out uint count).Succeeded)
        {
            for (uint i = 0; i < count; i++)
            {
                IMMDevice* device;
                if (list->Item(i, &device).Succeeded)
                {
                    if (Describe(device) is { } output)
                    {
                        outputs.Add(output);
                    }

                    device->Release();
                }
            }
        }

        list->Release();
        return outputs;
    }

    public float? Get(string outputId)
    {
        IAudioEndpointVolume* volume = OpenVolume(outputId);
        if (volume == null)
        {
            return null;
        }

        bool read = volume->GetMasterVolumeLevelScalar(out float level).Succeeded;
        volume->Release();
        return read && level is >= 0 and <= 1 ? level : null;
    }

    public float? Set(string outputId, float level)
    {
        IAudioEndpointVolume* volume = OpenVolume(outputId);
        if (volume == null)
        {
            return null;
        }

        // Read back, because the device rounds to its own steps.
        float actual = 0;
        bool set = volume->SetMasterVolumeLevelScalar(level, null).Succeeded
            && volume->GetMasterVolumeLevelScalar(out actual).Succeeded;
        volume->Release();
        return set && actual is >= 0 and <= 1 ? actual : null;
    }

    private static AudioOutput? Describe(IMMDevice* device)
    {
        PWSTR text;
        if (device->GetId(&text).Failed)
        {
            return null;
        }

        string id = text.ToString();
        PInvoke.CoTaskMemFree(text);

        Guid? container = null;
        bool handsFree = false;
        IPropertyStore* properties;
        if (device->OpenPropertyStore(STGM.STGM_READ, &properties).Succeeded)
        {
            if (properties->GetValue(ContainerIdKey, out PROPVARIANT value).Succeeded)
            {
                if (value.vt == VARENUM.VT_CLSID && value.puuid != null)
                {
                    container = *value.puuid;
                }

                _ = PInvoke.PropVariantClear(ref value);
            }

            // The form factor instead of the words "Hands-Free", which Windows translates.
            if (properties->GetValue(PInvoke.PKEY_AudioEndpoint_FormFactor, out value).Succeeded)
            {
                handsFree = value.vt == VARENUM.VT_UI4 && value.ulVal == (uint)EndpointFormFactor.Headset;
                _ = PInvoke.PropVariantClear(ref value);
            }

            properties->Release();
        }

        return new AudioOutput(id, container, handsFree);
    }

    private IAudioEndpointVolume* OpenVolume(string outputId)
    {
        IMMDevice* device;
        if (_devices->GetDevice(outputId, &device).Failed)
        {
            return null;
        }

        HRESULT result = device->Activate(
            IAudioEndpointVolume.IID_Guid, CLSCTX.CLSCTX_INPROC_SERVER, null, out void* volume);
        device->Release();
        return result.Succeeded ? (IAudioEndpointVolume*)volume : null;
    }
}

/// <summary>IMMNotificationClient, as Windows calls it.</summary>
[GeneratedComInterface]
[Guid("7991eec9-7e89-4d85-8390-6c703cec60c0")]
internal partial interface INotificationClient
{
    void OnDeviceStateChanged(nint id, uint state);

    void OnDeviceAdded(nint id);

    void OnDeviceRemoved(nint id);

    void OnDefaultDeviceChanged(int flow, int role, nint id);

    void OnPropertyValueChanged(nint id, PropertyKey key);
}

/// <summary>PROPERTYKEY, declared here because generated interop cannot pass CsWin32's own type.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct PropertyKey
{
    public readonly Guid Format;
    public readonly uint Id;
}

[GeneratedComClass]
internal sealed partial class NotificationClient(Action changed) : INotificationClient
{
    public void OnDeviceStateChanged(nint id, uint state) => changed();

    public void OnDeviceAdded(nint id) => changed();

    public void OnDeviceRemoved(nint id) => changed();

    public void OnDefaultDeviceChanged(int flow, int role, nint id) => changed();

    public void OnPropertyValueChanged(nint id, PropertyKey key)
    {
        // Frequent, and nothing we use changes this way.
    }
}
