using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace Gallean.Client;

internal static class BackdropBlur
{
    public const double Radius = 30;

    // Stretched over the screen after a blur, so a retina-sized capture only stalls the UI thread.
    public const int MaxEdge = 640;

    public static Bitmap Create(Control source, double radius)
    {
        Size size = source.Bounds.Size;

        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new InvalidOperationException("Cannot blur a control before it has been arranged.");
        }

        double scaling = TopLevel.GetTopLevel(source)?.RenderScaling ?? 1;

        if (scaling <= 0 || !double.IsFinite(scaling))
        {
            scaling = 1;
        }

        double longest = Math.Max(size.Width, size.Height);

        if (longest > 0 && longest * scaling > MaxEdge)
        {
            scaling = MaxEdge / longest;
        }

        PixelSize pixelSize = PixelSize.FromSize(size, scaling);
        Vector dpi = new(96 * scaling, 96 * scaling);
        Rect rect = new(size);

        using RenderTargetBitmap sharp = new(pixelSize, dpi);

        using (DrawingContext clear = sharp.CreateDrawingContext())
        {
            clear.FillRectangle(Brushes.Black, rect);
        }

        sharp.Render(source);

        float sigma = BlurSigma(radius) * pixelSize.Width / (float)size.Width;

        return Blur(sharp, dpi, sigma);
    }

    private static float BlurSigma(double radius)
    {
        if (radius <= 0)
        {
            return 0;
        }

        return (0.288675f * (float)radius) + 0.5f;
    }

    private static WriteableBitmap Blur(RenderTargetBitmap source, Vector dpi, float sigma)
    {
        PixelSize size = source.PixelSize;
        SKImageInfo info = new(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);

        using SKBitmap pixels = new(info);
        source.CopyPixels(new PixelRect(size), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);

        WriteableBitmap result = new(size, dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);

        using (ILockedFramebuffer framebuffer = result.Lock())
        {
            SKSurface? created = SKSurface.Create(info, framebuffer.Address, framebuffer.RowBytes);

            if (created is null)
            {
                throw new InvalidOperationException($"Failed to blur a {size.Width}×{size.Height} backdrop.");
            }

            using SKSurface surface = created;
            using SKImageFilter filter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp);
            using SKPaint paint = new()
            {
                ImageFilter = filter
            };

            surface.Canvas.DrawBitmap(pixels, 0, 0, RenderSamplingOptions.Linear, paint);
            surface.Canvas.Flush();
        }

        return result;
    }
}
