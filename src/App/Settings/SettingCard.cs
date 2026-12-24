using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AirpodController.App.Settings;

/// <summary>A row like those in Windows Settings: icon, title, description, and a control on the right.</summary>
public sealed partial class SettingCard : ContentControl
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
        nameof(Header), typeof(string), typeof(SettingCard), new PropertyMetadata(""));

    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
        nameof(Description), typeof(string), typeof(SettingCard), new PropertyMetadata("", OnLookChanged));

    /// <summary>Shows the description in the colour for errors.</summary>
    public static readonly DependencyProperty IsErrorProperty = DependencyProperty.Register(
        nameof(IsError), typeof(bool), typeof(SettingCard), new PropertyMetadata(false, OnLookChanged));

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(
        nameof(Glyph), typeof(string), typeof(SettingCard), new PropertyMetadata(""));

    /// <summary>"On" or "Off", placed before a switch as Windows Settings does. Empty for other controls.</summary>
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(string), typeof(SettingCard), new PropertyMetadata(""));

    public string Header
    {
        get => (string)GetValue(HeaderProperty);
        set => SetValue(HeaderProperty, value);
    }

    public string Description
    {
        get => (string)GetValue(DescriptionProperty);
        set => SetValue(DescriptionProperty, value);
    }

    public bool IsError
    {
        get => (bool)GetValue(IsErrorProperty);
        set => SetValue(IsErrorProperty, value);
    }

    public string Glyph
    {
        get => (string)GetValue(GlyphProperty);
        set => SetValue(GlyphProperty, value);
    }

    public string State
    {
        get => (string)GetValue(StateProperty);
        private set => SetValue(StateProperty, value);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        UpdateLook();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (newContent is ToggleSwitch toggle)
        {
            void Update() => State = toggle.IsOn ? "On" : "Off";
            toggle.Toggled += (_, _) => Update();
            Update();
        }
    }

    private static void OnLookChanged(DependencyObject card, DependencyPropertyChangedEventArgs e) =>
        ((SettingCard)card).UpdateLook();

    // Without a description, the title is centred instead of leaving a gap below it.
    private void UpdateLook() => VisualStateManager.GoToState(
        this,
        string.IsNullOrEmpty(Description) ? "WithoutDescription" : IsError ? "WithError" : "WithDescription",
        useTransitions: false);
}
