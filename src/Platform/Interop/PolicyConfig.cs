using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace AirpodController.Platform.Interop;

/// <summary>Sets the default audio output.</summary>
/// <remarks>
/// Windows has no documented way to do this. IPolicyConfig is what its own Sound page uses and has kept this layout
/// since Windows 7. Ported from windowsaudiocontroller.cpp:18-37 and 351-377; keep all use of it in this class.
/// </remarks>
internal static unsafe class PolicyConfig
{
    // 3 slots of IUnknown, then 10 methods we do not use.
    private const int SetDefaultEndpointSlot = 13;

    private static readonly Guid ClassId = new("870af99c-171d-4f9e-af0d-e63df40c2bc9");
    private static readonly Guid InterfaceId = new("f8679f50-850a-41cf-9c72-430f290290c8");

    /// <summary>For media, system sounds and calls alike, as the old app did.</summary>
    public static bool SetDefaultOutput(string outputId)
    {
        Guid classId = ClassId;
        Guid interfaceId = InterfaceId;
        void* config;
        if (PInvoke.CoCreateInstance(&classId, null, CLSCTX.CLSCTX_INPROC_SERVER, &interfaceId, &config).Failed)
        {
            return false;
        }

        var setDefault = (delegate* unmanaged[Stdcall]<void*, char*, ERole, HRESULT>)
            (*(void***)config)[SetDefaultEndpointSlot];
        bool ok = true;
        fixed (char* id = outputId)
        {
            foreach (ERole role in (ReadOnlySpan<ERole>)[ERole.eConsole, ERole.eMultimedia, ERole.eCommunications])
            {
                ok &= setDefault(config, id, role).Succeeded;
            }
        }

        Marshal.Release((nint)config);
        return ok;
    }
}
