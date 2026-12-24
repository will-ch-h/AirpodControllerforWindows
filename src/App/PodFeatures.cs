using AirpodController.Contracts;

namespace AirpodController.App;

/// <summary>What each model can do. An unknown model gets everything, so new models are not locked out.</summary>
internal static class PodFeatures
{
    public static bool IsHeadset(PodModel model) =>
        model is PodModel.AirPodsMaxLightning or PodModel.AirPodsMaxUsbC or PodModel.AirPodsMax2;

    /// <summary>The modes to offer. A mode the AirPods report is always included.</summary>
    public static ListeningMode[] Modes(PodState state)
    {
        bool adaptive = state.Mode == ListeningMode.Adaptive || state.Model is PodModel.Unknown
            or PodModel.AirPodsPro2Lightning or PodModel.AirPodsPro2UsbC or PodModel.AirPodsPro3
            or PodModel.AirPods4Anc or PodModel.AirPods5 or PodModel.AirPodsMax2;
        bool any = adaptive || state.Mode != ListeningMode.Unknown || IsHeadset(state.Model)
            || state.Model == PodModel.AirPodsPro;
        return (any, adaptive) switch
        {
            (false, _) => [],
            (_, false) => [ListeningMode.Off, ListeningMode.Transparency, ListeningMode.NoiseCancellation],
            _ => [ListeningMode.Off, ListeningMode.Transparency, ListeningMode.Adaptive, ListeningMode.NoiseCancellation],
        };
    }
}
