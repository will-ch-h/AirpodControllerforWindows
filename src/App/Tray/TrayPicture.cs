using AirpodController.App.Flyout;
using Windows.Graphics.Imaging;

namespace AirpodController.App.Tray;

/// <summary>Makes a small picture of the AirPods for the tray.</summary>
internal static class TrayPicture
{
    /// <summary>Between the pods, as a part of their height.</summary>
    private const double Gap = 0.06;

    /// <summary>
    /// Both pods side by side, or the headset, as large as fits. Rows from the top, each pixel 0xAARRGGBB. Null if a
    /// picture cannot be read.
    /// </summary>
    public static async Task<uint[]?> LoadAsync(PodImages images, int size)
    {
        try
        {
            return await Task.Run(async () =>
            {
                Part right = await ReadAsync(images.Right);
                Part[] parts = images.Left is { } left ? [await ReadAsync(left), right] : [right];
                return Shrink(parts, size);
            });
        }
        catch (Exception)
        {
            // Windows reports a damaged picture with many different errors. The tray keeps its usual icon.
            return null;
        }
    }

    private static async Task<Part> ReadAsync(string file)
    {
        await using FileStream stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Assets", file));
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream.AsRandomAccessStream());

        // Premultiplied, so that averaging does not bring in the colour of invisible pixels.
        PixelDataProvider data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage);
        return new Part(data.DetachPixelData(), (int)decoder.PixelWidth, (int)decoder.PixelHeight);
    }

    private static uint[] Shrink(Part[] parts, int size)
    {
        // Laid out at the height of the tallest pod, then shrunk to fit the square.
        double height = parts.Max(p => p.Height);
        double gap = height * Gap;
        double width = parts.Sum(p => p.Width) + (gap * (parts.Length - 1));
        double step = Math.Max(width, height) / size;
        double top = (height - (step * size)) / 2;
        double x = (width - (step * size)) / 2;
        uint[] result = new uint[size * size];
        for (int i = 0; i < result.Length; i++)
        {
            double fromX = x + (i % size * step);
            double fromY = top + (i / size * step);
            (double B, double G, double R, double A) sum = default;
            double left = 0;
            foreach (Part part in parts)
            {
                part.AddTo(ref sum, fromX - left, fromY - ((height - part.Height) / 2), step);
                left += part.Width + gap;
            }

            // Icons want colours that are not multiplied by their opacity.
            double alpha = sum.A / (step * step);
            uint Channel(double value) => sum.A < 1 ? 0 : (uint)Math.Clamp(Math.Round(value / sum.A * 255), 0, 255);
            result[i] = ((uint)Math.Clamp(Math.Round(alpha), 0, 255) << 24)
                | (Channel(sum.R) << 16) | (Channel(sum.G) << 8) | Channel(sum.B);
        }

        return result;
    }

    /// <summary>One picture without its empty border.</summary>
    private sealed class Part
    {
        private readonly byte[] _pixels;
        private readonly int _stride;
        private readonly int _left;
        private readonly int _top;

        public Part(byte[] pixels, int width, int height)
        {
            _pixels = pixels;
            _stride = width;
            (_left, _top, int right, int bottom) = (width, height, -1, -1);
            for (int i = 0; i < width * height; i++)
            {
                if (pixels[(i * 4) + 3] > 16)
                {
                    _left = Math.Min(_left, i % width);
                    right = Math.Max(right, i % width);
                    _top = Math.Min(_top, i / width);
                    bottom = i / width;
                }
            }

            if (right < 0)
            {
                throw new InvalidDataException("The picture is empty.");
            }

            Width = right - _left + 1;
            Height = bottom - _top + 1;
        }

        public int Width { get; }

        public int Height { get; }

        /// <summary>Adds the pixels under a square, each by how much of it is covered.</summary>
        public void AddTo(ref (double B, double G, double R, double A) sum, double x, double y, double side)
        {
            for (int row = Math.Max(0, (int)y); row < Math.Min(Height, y + side); row++)
            {
                double high = Math.Min(row + 1, y + side) - Math.Max(row, y);
                for (int column = Math.Max(0, (int)x); column < Math.Min(Width, x + side); column++)
                {
                    double covered = high * (Math.Min(column + 1, x + side) - Math.Max(column, x));
                    int at = (((row + _top) * _stride) + column + _left) * 4;
                    sum.B += _pixels[at] * covered;
                    sum.G += _pixels[at + 1] * covered;
                    sum.R += _pixels[at + 2] * covered;
                    sum.A += _pixels[at + 3] * covered;
                }
            }
        }
    }
}
