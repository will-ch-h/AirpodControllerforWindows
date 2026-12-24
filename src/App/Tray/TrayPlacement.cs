using AirpodController.Platform.Interop;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace AirpodController.App.Tray;

/// <summary>Sizes a window to its content and places it on the tray icon's screen, inside the work area.</summary>
internal static class TrayPlacement
{
    private const int MarginDip = 12;

    /// <summary>Puts the window by the tray icon.</summary>
    public static void Place(AppWindow window, TrayIcon tray, UIElement content, int widthDip) =>
        Place(window, tray, content, widthDip, isCentered: false);

    /// <summary>Halfway across the screen, with its outer edge level with that of a window placed by the icon.</summary>
    public static void Center(AppWindow window, TrayIcon tray, UIElement content, int widthDip) =>
        Place(window, tray, content, widthDip, isCentered: true);

    private static void Place(AppWindow window, TrayIcon tray, UIElement content, int widthDip, bool isCentered)
    {
        RectInt32 icon = tray.GetBounds() is { } b ? new(b.X, b.Y, b.Width, b.Height) : default;
        PointInt32 anchor = new(icon.X + (icon.Width / 2), icon.Y + (icon.Height / 2));
        DisplayArea display = icon.Width > 0
            ? DisplayArea.GetFromPoint(anchor, DisplayAreaFallback.Nearest)
            : DisplayArea.Primary;
        RectInt32 area = display.WorkArea;
        double scale = WindowHelper.GetDpiAt(area.X + (area.Width / 2), area.Y + (area.Height / 2)) / 96.0;

        int margin = (int)Math.Round(MarginDip * scale);
        int width = (int)Math.Round(widthDip * scale);

        // The window's size includes a frame that is not content. Nothing scrolls, so it has to be counted. Its
        // width matters too: text that just fits without it wraps to another line with it.
        SizeInt32 outer = window.Size;
        SizeInt32 inner = window.ClientSize;
        content.Measure(new((width - (outer.Width - inner.Width)) / scale, double.PositiveInfinity));
        int frame = outer.Height - inner.Height;
        int height = Math.Min(
            (int)Math.Ceiling(content.DesiredSize.Height * scale) + frame, area.Height - (2 * margin));

        // The frame at the sides and the bottom is invisible, so it does not count as distance from the taskbar.
        int unseen = (outer.Width - inner.Width) / 2;
        int left = area.X + margin - unseen;
        int right = area.X + area.Width - width - margin + unseen;
        int top = area.Y + margin;
        int bottom = area.Y + area.Height - height - margin + unseen;

        // The icon sits outside the work area on the taskbar's side. In the overflow panel it is inside, and
        // the bottom edge is right then too.
        int x = icon.Width > 0 ? Math.Clamp(anchor.X - (width / 2), left, Math.Max(left, right)) : right;
        if (isCentered)
        {
            x = area.X + ((area.Width - width) / 2);
        }

        int y = icon.Width > 0 && anchor.Y < area.Y ? top : bottom;
        window.MoveAndResize(new(x, y, width, height));
    }
}
