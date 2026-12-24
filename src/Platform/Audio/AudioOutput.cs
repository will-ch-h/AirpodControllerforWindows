namespace AirpodController.Platform.Audio;

/// <summary>One active audio output.</summary>
/// <param name="Id">Windows' own random id. Identifies nobody.</param>
/// <param name="ContainerId">The device it belongs to. Can be derived from a Bluetooth address, so never log it.</param>
/// <param name="HandsFree">The low quality output used for calls.</param>
internal readonly record struct AudioOutput(string Id, Guid? ContainerId, bool HandsFree)
{
    public override string ToString() => $"{nameof(AudioOutput)} {{ [redacted], hands-free {HandsFree} }}";
}

/// <summary>Levels are 0 to 1. Null means the output is gone or refused.</summary>
internal interface IEndpointVolume
{
    float? Get(string outputId);

    /// <summary>Returns the level the device settled on.</summary>
    float? Set(string outputId, float level);
}
