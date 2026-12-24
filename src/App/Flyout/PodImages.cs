using AirpodController.Contracts;

namespace AirpodController.App.Flyout;

/// <summary>Which pictures belong to a model. Ported from enums.h:71-92.</summary>
internal sealed record PodImages(string Pod, string Case)
{
    public static PodImages For(PodModel model) => model switch
    {
        PodModel.AirPods3 => new("pod3.png", "pod3_case.png"),
        PodModel.AirPods4 or PodModel.AirPods4Anc or PodModel.AirPods5 => new("pod3.png", "pod4_case.png"),
        PodModel.AirPodsPro or PodModel.AirPodsPro2Lightning or PodModel.AirPodsPro2UsbC
            or PodModel.AirPodsPro3 =>
            new("podpro.png", "podpro_case.png"),

        // The Max case has no battery, so its picture is never shown.
        PodModel.AirPodsMaxLightning or PodModel.AirPodsMaxUsbC or PodModel.AirPodsMax2 => new("podmax.png", "pod_case.png"),
        _ => new("pod.png", "pod_case.png"),
    };
}
