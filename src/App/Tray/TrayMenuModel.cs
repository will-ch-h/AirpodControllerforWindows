using AirpodController.Contracts;

namespace AirpodController.App.Tray;

public sealed record TrayMenuItem(
    string Text, Func<Task> Invoke, bool IsEnabled = true, bool? IsChecked = null, bool IsRadio = false);

public sealed record TrayMenuActions(Action Open, Action Settings, Action Quit);

/// <summary>
/// What the tray menu holds, without any UI types so it can be tested. Built fresh from the session each time the
/// menu opens, so a check mark always shows what the AirPods last reported.
/// </summary>
/// <remarks>Same items and order as trayiconmanager.cpp:55-108.</remarks>
public static class TrayMenuModel
{
    /// <summary>Groups of items; the menu draws a separator between groups.</summary>
    public static IReadOnlyList<IReadOnlyList<TrayMenuItem>> Build(IPodSession session, TrayMenuActions actions)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(actions);
        PodState state = session.Current;
        bool connected = state.Link == LinkState.Connected;
        bool awareness = state.ConversationAwareness == true;

        TrayMenuItem Mode(string text, ListeningMode mode) => new(
            text,
            () => session.SetModeAsync(mode, CancellationToken.None),
            connected,
            connected && state.Mode == mode,
            IsRadio: true);

        return
        [
            [new("Open", Do(actions.Open)), new("Settings", Do(actions.Settings))],
            [
                new(
                    "Conversation Awareness",
                    () => session.SetConversationAwarenessAsync(!awareness, CancellationToken.None),
                    connected && state.ConversationAwareness is not null,
                    awareness),
            ],
            [
                Mode("Adaptive", ListeningMode.Adaptive),
                Mode("Transparency", ListeningMode.Transparency),
                Mode("Noise cancellation", ListeningMode.NoiseCancellation),
                Mode("Off", ListeningMode.Off),
            ],
            [new("Quit", Do(actions.Quit))],
        ];
    }

    private static Func<Task> Do(Action action) => () =>
    {
        action();
        return Task.CompletedTask;
    };
}
