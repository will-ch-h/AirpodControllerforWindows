using System.Collections.Concurrent;
using AirpodController.Contracts;
using AirpodController.Engine.Transport;

namespace AirpodController.Engine.Tests.Transport;

[TestClass]
public sealed class DeviceWatcherTests : IDisposable
{
    private const string PathA = @"\\?\bthenum#{74ec2172}_test#7&1&0&001122334455_c00000000#{9eec98bb}";
    private const string PathB = @"\\?\bthenum#{74ec2172}_test#7&1&0&66778899aabb_c00000000#{9eec98bb}";

    private static readonly Guid Container = new("11111111-2222-3333-4444-555555555555");

    private readonly FakeInterfaces _interfaces = new();
    private readonly BlockingCollection<DeviceChange> _changes = [];
    private readonly DeviceWatcher _watcher;

    public DeviceWatcherTests()
    {
        _watcher = new DeviceWatcher(_interfaces, Log.None);
        _watcher.Changed += _changes.Add;
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _changes.Dispose();
    }

    [TestMethod]
    public void Devices_already_present_are_reported_with_their_container()
    {
        _interfaces.Present.Add(PathA);
        Assert.IsTrue(_watcher.Start());
        DeviceChange change = Next();
        Assert.IsTrue(change.Present);
        Assert.AreEqual(PathA, change.Device.Path);
        Assert.AreEqual(Container, change.Device.ContainerId);
    }

    [TestMethod]
    public void Arrivals_and_removals_are_reported_in_order()
    {
        _watcher.Start();
        _interfaces.Report(PathA, true);
        _interfaces.Report(PathB, true);
        _interfaces.Report(PathA, false);
        _interfaces.Report(PathA, true);
        AssertNext(PathA, true);
        AssertNext(PathB, true);
        AssertNext(PathA, false);
        AssertNext(PathA, true);
    }

    [TestMethod]
    public void Arrival_while_starting_is_reported_once()
    {
        _interfaces.Present.Add(PathA);
        _interfaces.OnSubscribed = () => _interfaces.Report(PathA.ToUpperInvariant(), true);
        _watcher.Start();
        _interfaces.Report(PathB, true);
        AssertNext(PathA, true);
        AssertNext(PathB, true);
    }

    [TestMethod]
    public void Removal_while_starting_ends_removed()
    {
        _interfaces.Present.Add(PathA);
        _interfaces.OnSubscribed = () => _interfaces.Report(PathA, false);
        _watcher.Start();
        AssertNext(PathA, true);
        AssertNext(PathA, false);
    }

    [TestMethod]
    public void Unknown_removals_and_foreign_paths_are_ignored()
    {
        _interfaces.Present.Add(@"\\?\bthenum#no-address#{9eec98bb}");
        _watcher.Start();
        _interfaces.Report(PathA, false);
        _interfaces.Report(@"\\.\pipe\x&001122334455_c", true);
        _interfaces.Report("", true);
        _interfaces.Report(PathB, true);
        AssertNext(PathB, true);
    }

    [TestMethod]
    public void A_failing_handler_does_not_stop_later_events()
    {
        _watcher.Changed += _ => throw new InvalidOperationException();
        _watcher.Start();
        _interfaces.Report(PathA, true);
        _interfaces.Report(PathA, false);
        AssertNext(PathA, true);
        AssertNext(PathA, false);
    }

    [TestMethod]
    public void Disposing_from_a_handler_unsubscribes_and_silences()
    {
        _watcher.Changed += _ => _watcher.Dispose();
        _watcher.Start();
        _interfaces.Report(PathA, true);
        _interfaces.Report(PathB, true);
        AssertNext(PathA, true);
        Wait.Until(_interfaces.Unsubscribed);
        Assert.IsFalse(_changes.TryTake(out _, 50));
    }

    [TestMethod]
    public void Refused_registration_is_reported()
    {
        _interfaces.Refuse = true;
        Assert.IsFalse(_watcher.Start());
    }

    [TestMethod]
    public void A_change_never_prints_the_address()
    {
        string text = new DeviceChange(new PodDevice(PathA, Container), true).ToString();
        Assert.DoesNotContain("001122334455", text);
        Assert.DoesNotContain("11111111", text);
    }

    private DeviceChange Next() =>
        _changes.TryTake(out DeviceChange change, Wait.Limit) ? change : throw new TimeoutException("No change.");

    private void AssertNext(string path, bool present)
    {
        DeviceChange change = Next();
        Assert.AreEqual(path, change.Device.Path);
        Assert.AreEqual(present, change.Present);
    }

    private sealed class FakeInterfaces : IDeviceInterfaces, IDisposable
    {
        private Action<string, bool>? _onChange;

        public List<string> Present { get; } = [];

        public Action? OnSubscribed { get; set; }

        public bool Refuse { get; set; }

        public ManualResetEventSlim Unsubscribed { get; } = new();

        public IReadOnlyList<string> ListPresent() => Present;

        public Guid? FindContainerId(string path) => Container;

        public IDisposable? Subscribe(Action<string, bool> onChange)
        {
            if (Refuse)
            {
                return null;
            }

            _onChange = onChange;
            OnSubscribed?.Invoke();
            return this;
        }

        public void Report(string path, bool present) => _onChange!(path, present);

        public void Dispose() => Unsubscribed.Set();
    }
}
