using AirpodController.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AirpodController.App;

/// <summary>Gives a window its see-through background, or a solid one if the user turned the effect off.</summary>
/// <remarks>The see-through materials turn solid by themselves when transparency is off in Windows.</remarks>
internal static class Transparency
{
    /// <param name="window">The window. Follows the setting until it closes.</param>
    /// <param name="root">Fills the window.</param>
    /// <param name="solid">A style from App.xaml, because a brush set in code would not follow the theme.</param>
    /// <param name="material">Makes the see-through background.</param>
    public static void Attach(
        Window window, Grid root, ISettingsStore store, string solid, Func<SystemBackdrop> material)
    {
        bool? shown = null;
        store.Changed += OnChanged;
        window.Closed += (_, _) => store.Changed -= OnChanged;
        Apply();

        void OnChanged(AppSettings settings) => window.DispatcherQueue.TryEnqueue(Apply);

        void Apply()
        {
            bool transparent = store.Current.Transparency != TransparencyEffects.Off;
            if (shown == transparent)
            {
                return;
            }

            shown = transparent;
            root.Style = transparent ? null : (Style)Application.Current.Resources[solid];
            window.SystemBackdrop = transparent ? material() : null;
        }
    }
}
