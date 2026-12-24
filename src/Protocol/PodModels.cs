using AirpodController.Contracts;

namespace AirpodController.Protocol;

/// <summary>Apple's model numbers, from https://support.apple.com/en-us/109525.</summary>
/// <remarks>Ported from enums.h:41-69.</remarks>
public static class PodModels
{
    public static PodModel FromModelNumber(string? modelNumber) => modelNumber switch
    {
        "A1523" or "A1722" => PodModel.AirPods1,
        "A2031" or "A2032" => PodModel.AirPods2,
        "A2564" or "A2565" => PodModel.AirPods3,
        "A3050" or "A3053" or "A3054" => PodModel.AirPods4,
        "A3055" or "A3056" or "A3057" => PodModel.AirPods4Anc,
        "A3531" or "A3532" or "A3533" or "A3439" or "A3440" or "A3441" => PodModel.AirPods5,
        "A2083" or "A2084" => PodModel.AirPodsPro,
        "A2698" or "A2699" or "A2931" => PodModel.AirPodsPro2Lightning,
        "A3047" or "A3048" or "A3049" => PodModel.AirPodsPro2UsbC,
        "A3063" or "A3064" or "A3065" => PodModel.AirPodsPro3,
        "A2096" => PodModel.AirPodsMaxLightning,
        "A3184" => PodModel.AirPodsMaxUsbC,
        "A3454" => PodModel.AirPodsMax2,
        _ => PodModel.Unknown,
    };
}
