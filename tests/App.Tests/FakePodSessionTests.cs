using AirpodController.Contracts;
using AirpodController.Contracts.Testing;

namespace AirpodController.App.Tests;

[TestClass]
public sealed class FakePodSessionTests
{
    private static readonly TimeSpan LongEnough = TimeSpan.FromMinutes(1);

    public required TestContext TestContext { get; init; }

    private CancellationToken Ct => TestContext.CancellationToken;

    [TestMethod]
    [DataRow(FakeScenario.Connect, LinkState.Connected)]
    [DataRow(FakeScenario.Drain, LinkState.Connected)]
    [DataRow(FakeScenario.OnePodOut, LinkState.Connected)]
    [DataRow(FakeScenario.FastCaseInOut, LinkState.Connected)]
    [DataRow(FakeScenario.ModeChangedOnStem, LinkState.Connected)]
    [DataRow(FakeScenario.Speech, LinkState.Connected)]
    [DataRow(FakeScenario.DropWhileSpeaking, LinkState.Disconnected)]
    [DataRow(FakeScenario.NoDriver, LinkState.NoDriver)]
    [DataRow(FakeScenario.CommandTimeout, LinkState.Connected)]
    [DataRow(FakeScenario.BleOnly, LinkState.Disconnected)]
    [DataRow(FakeScenario.Headset, LinkState.Connected)]
    public async Task Scenario_ends_in_expected_link_state_without_repeating_a_state(
        FakeScenario scenario, LinkState expected)
    {
        ManualClock clock = new();
        await using FakePodSession session = new(scenario, clock);
        List<PodState> seen = [session.Current];
        session.StateChanged += seen.Add;

        await session.StartAsync(Ct);
        clock.Advance(LongEnough);

        Assert.IsTrue(session.Script.IsCompletedSuccessfully);
        Assert.AreEqual(expected, session.Current.Link);
        for (int i = 1; i < seen.Count; i++)
        {
            Assert.AreNotEqual(seen[i - 1], seen[i]);
        }
    }

    [TestMethod]
    public async Task Mode_changes_only_when_echoed()
    {
        (FakePodSession session, ManualClock clock) = await ConnectedAsync(FakeScenario.Connect);
        await using var _ = session;

        Task<CommandResult> command = session.SetModeAsync(ListeningMode.Adaptive, Ct);
        Assert.AreEqual(ListeningMode.NoiseCancellation, session.Current.Mode);
        Assert.IsFalse(command.IsCompleted);

        clock.Advance(FakePodSession.EchoDelay);
        Assert.AreEqual(CommandResult.Confirmed, await command);
        Assert.AreEqual(ListeningMode.Adaptive, session.Current.Mode);
    }

    [TestMethod]
    public async Task Command_without_answer_times_out_and_changes_nothing()
    {
        (FakePodSession session, ManualClock clock) = await ConnectedAsync(FakeScenario.CommandTimeout);
        await using var _ = session;
        PodState before = session.Current;

        Task<CommandResult> command = session.SetOneBudAncAsync(true, Ct);
        clock.Advance(FakePodSession.CommandTimeout);

        Assert.AreEqual(CommandResult.TimedOut, await command);
        Assert.AreEqual(before, session.Current);
    }

    [TestMethod]
    public async Task Invalid_values_are_rejected()
    {
        FakePodSession session = (await ConnectedAsync(FakeScenario.Connect)).Session;
        await using var _ = session;

        Assert.AreEqual(CommandResult.Rejected, await session.SetModeAsync(ListeningMode.Unknown, Ct));
        Assert.AreEqual(CommandResult.Rejected, await session.SetModeAsync((ListeningMode)99, Ct));
        Assert.AreEqual(CommandResult.Rejected, await session.SetAdaptiveLevelAsync(101, Ct));
        Assert.AreEqual(CommandResult.Rejected, await session.RenameAsync(" ", Ct));
        Assert.AreEqual(CommandResult.SentUnconfirmed, await session.RenameAsync("New name", Ct));
    }

    [TestMethod]
    public async Task Commands_report_not_connected()
    {
        await using FakePodSession session = new(FakeScenario.NoDriver, new ManualClock());
        await session.StartAsync(Ct);

        Assert.AreEqual(CommandResult.NotConnected, await session.SetConversationAwarenessAsync(true, Ct));
    }

    [TestMethod]
    public async Task Link_loss_keeps_name_and_model_and_ends_speech()
    {
        ManualClock clock = new();
        await using FakePodSession session = new(FakeScenario.DropWhileSpeaking, clock);
        List<SpeechActivity> speech = [];
        session.SpeechChanged += speech.Add;

        await session.StartAsync(Ct);
        clock.Advance(LongEnough);

        PodState expected = new()
        {
            Link = LinkState.Disconnected,
            Source = StateSource.None,
            Name = "My AirPods",
            Model = PodModel.AirPodsPro2UsbC,
        };
        Assert.AreEqual(expected, session.Current);
        CollectionAssert.AreEqual(new[] { SpeechActivity.Speaking, SpeechActivity.NotSpeaking }, speech);
    }

    [TestMethod]
    public async Task Drain_ends_with_an_unknown_battery_not_zero()
    {
        ManualClock clock = new();
        await using FakePodSession session = new(FakeScenario.Drain, clock);
        await session.StartAsync(Ct);
        clock.Advance(LongEnough);

        Assert.IsNull(session.Current.Left.Percent);
        Assert.AreEqual(5, session.Current.Right.Percent);
    }

    private async Task<(FakePodSession Session, ManualClock Clock)> ConnectedAsync(FakeScenario scenario)
    {
        ManualClock clock = new();
        FakePodSession session = new(scenario, clock);
        await session.StartAsync(Ct);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.AreEqual(LinkState.Connected, session.Current.Link);
        return (session, clock);
    }
}
