using System.Security.Cryptography;
using System.Text;

namespace AirpodController.Engine.Transport;

/// <summary>AirPods that the driver can currently reach.</summary>
/// <remarks>Not a record: the path contains the Bluetooth address and must never be printed.</remarks>
public sealed class PodDevice : IEquatable<PodDevice>
{
    internal PodDevice(string path, Guid? containerId)
    {
        Path = path;
        ContainerId = containerId;

        ReadOnlySpan<char> address = DeviceLocator.AddressIn(path);
        string identity = (address.IsEmpty ? path : address.ToString()).ToUpperInvariant();
        SetId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    /// <summary>Links the pods to their audio endpoint. Can be derived from the address, so never log it.</summary>
    public Guid? ContainerId { get; }

    internal string Path { get; }

    /// <summary>
    /// Stays the same for one set of AirPods. A hash of the address, which can be guessed back: never log it or store
    /// it unencrypted.
    /// </summary>
    internal string SetId { get; }

    public bool Equals(PodDevice? other) =>
        other is not null && string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => Equals(obj as PodDevice);

    public override int GetHashCode() => StringComparer.OrdinalIgnoreCase.GetHashCode(Path);

    public override string ToString() => $"{nameof(PodDevice)} {{ [redacted] }}";
}
