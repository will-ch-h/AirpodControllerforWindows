using System.Runtime.InteropServices;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace AirpodController.Platform.Interop;

/// <summary>Makes the tray icon: a picture, or a glyph from Windows' own icon font in the taskbar's colour.</summary>
internal static unsafe class TrayGlyph
{
    private const string Font = "Segoe Fluent Icons";
    private const char Headphones = '\uE7F6';

    /// <summary>The width and height of a tray icon now, in pixels.</summary>
    public static int Size =>
        PInvoke.GetSystemMetricsForDpi(SYSTEM_METRICS_INDEX.SM_CXSMICON, PInvoke.GetDpiForSystem());

    /// <summary>The caller owns the icon and must destroy it. Null on failure.</summary>
    /// <param name="pixels">A square, rows from the top, each pixel 0xAARRGGBB.</param>
    public static HICON Create(ReadOnlySpan<uint> pixels)
    {
        int size = (int)Math.Sqrt(pixels.Length);
        if (size == 0 || size * size != pixels.Length)
        {
            return HICON.Null;
        }

        HBITMAP mask = PInvoke.CreateBitmap(size, size, 1, 1, null);
        HBITMAP colour;
        fixed (uint* first = pixels)
        {
            colour = PInvoke.CreateBitmap(size, size, 1, 32, first);
        }

        try
        {
            ICONINFO icon = new() { fIcon = true, hbmMask = mask, hbmColor = colour };
            return mask.IsNull || colour.IsNull ? HICON.Null : PInvoke.CreateIconIndirect(&icon);
        }
        finally
        {
            PInvoke.DeleteObject(mask);
            PInvoke.DeleteObject(colour);
        }
    }

    /// <summary>The caller owns the icon and must destroy it. Null on failure.</summary>
    public static HICON Create()
    {
        int size = Size;
        BITMAPINFO info = new()
        {
            bmiHeader = new()
            {
                biSize = (uint)sizeof(BITMAPINFOHEADER),
                biWidth = size,
                biHeight = -size,
                biPlanes = 1,
                biBitCount = 32,
            },
        };

        HDC dc = PInvoke.CreateCompatibleDC(HDC.Null);
        void* bits = null;
        HBITMAP colour = PInvoke.CreateDIBSection(dc, &info, DIB_USAGE.DIB_RGB_COLORS, &bits, HANDLE.Null, 0);
        HBITMAP mask = PInvoke.CreateBitmap(size, size, 1, 1, null);
        HFONT font;
        fixed (char* name = Font)
        {
            font = PInvoke.CreateFont(
                -size, 0, 0, 0, 400, 0, 0, 0, FONT_CHARSET.DEFAULT_CHARSET, FONT_OUTPUT_PRECISION.OUT_DEFAULT_PRECIS,
                FONT_CLIP_PRECISION.CLIP_DEFAULT_PRECIS, FONT_QUALITY.ANTIALIASED_QUALITY, 0, name);
        }

        try
        {
            if (dc.IsNull || colour.IsNull || mask.IsNull || font.IsNull || bits is null)
            {
                return HICON.Null;
            }

            HGDIOBJ oldBitmap = PInvoke.SelectObject(dc, colour);
            HGDIOBJ oldFont = PInvoke.SelectObject(dc, font);
            PInvoke.SetBkMode(dc, BACKGROUND_MODE.TRANSPARENT);
            PInvoke.SetTextColor(dc, new COLORREF(0x00FFFFFF));
            RECT area = new(0, 0, size, size);
            char glyph = Headphones;
            bool drawn = PInvoke.DrawText(
                dc, &glyph, 1, &area,
                DRAW_TEXT_FORMAT.DT_CENTER | DRAW_TEXT_FORMAT.DT_VCENTER | DRAW_TEXT_FORMAT.DT_SINGLELINE) != 0;
            PInvoke.GdiFlush();
            PInvoke.SelectObject(dc, oldFont);
            PInvoke.SelectObject(dc, oldBitmap);

            if (!drawn)
            {
                return HICON.Null;
            }

            Tint(new Span<uint>(bits, size * size), Colour());

            ICONINFO icon = new() { fIcon = true, hbmMask = mask, hbmColor = colour };
            return PInvoke.CreateIconIndirect(&icon);
        }
        finally
        {
            PInvoke.DeleteObject(font);
            PInvoke.DeleteObject(mask);
            PInvoke.DeleteObject(colour);
            PInvoke.DeleteDC(dc);
        }
    }

    // GDI drew white on black without alpha, so each pixel's brightness is its coverage.
    private static void Tint(Span<uint> pixels, (uint R, uint G, uint B) colour)
    {
        foreach (ref uint pixel in pixels)
        {
            uint alpha = pixel & 0xFF;
            pixel = alpha << 24
                | colour.R * alpha / 255 << 16
                | colour.G * alpha / 255 << 8
                | colour.B * alpha / 255;
        }
    }

    private static (uint R, uint G, uint B) Colour()
    {
        HIGHCONTRASTW contrast = new() { cbSize = (uint)sizeof(HIGHCONTRASTW) };
        if (PInvoke.SystemParametersInfo(
                SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETHIGHCONTRAST, contrast.cbSize, &contrast, 0)
            && contrast.dwFlags.HasFlag(HIGHCONTRASTW_FLAGS.HCF_HIGHCONTRASTON))
        {
            uint text = PInvoke.GetSysColor(SYS_COLOR_INDEX.COLOR_WINDOWTEXT);
            return (text & 0xFF, text >> 8 & 0xFF, text >> 16 & 0xFF);
        }

        // The taskbar has its own light or dark setting, separate from the one apps follow.
        object? light = Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "SystemUsesLightTheme", 0);
        return light is 1 ? (0u, 0u, 0u) : (255u, 255u, 255u);
    }
}
