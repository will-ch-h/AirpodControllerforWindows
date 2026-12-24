using AirpodController.Contracts;

namespace AirpodController.App.Flyout;

/// <summary>Which pictures belong to a model.</summary>
/// <param name="Left">Null for a headset, which has one picture.</param>
/// <param name="Right">The right pod, or the headset.</param>
/// <param name="Case">Null for a headset, whose case has no battery to show.</param>
/// <remarks>
/// From github.com/kavishdevar/librepods, android/app/src/main/res-apple, commit 4589176f7b79. That set has no
/// headset, so podmax.png is still the old app's.
/// </remarks>
internal sealed record PodImages(string? Left, string Right, string? Case)
{
    public static PodImages For(PodModel model) => model switch
    {
        PodModel.AirPods1 => Pair("1"),
        PodModel.AirPods2 => Pair("2"),
        PodModel.AirPods3 => Pair("3"),
        PodModel.AirPods5 => Pair("5"),
        PodModel.AirPodsPro => Pair("pro_1"),
        PodModel.AirPodsPro2Lightning or PodModel.AirPodsPro2UsbC => Pair("pro_2"),
        PodModel.AirPodsPro3 => Pair("pro_3"),
        PodModel.AirPodsMaxLightning or PodModel.AirPodsMaxUsbC or PodModel.AirPodsMax2 =>
            new(null, "podmax.png", null),

        // AirPods 4 look the same with and without noise cancellation, and stand in for a model we do not know.
        _ => Pair("4"),
    };

    private static PodImages Pair(string name) =>
        new($"airpods_{name}_left.png", $"airpods_{name}_right.png", $"airpods_{name}_case.png");
}
