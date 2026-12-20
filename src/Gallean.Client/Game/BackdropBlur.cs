using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Gallean.Client;

internal static class BackdropBlur
{
    public const double Radius = 30;

    public static RenderTargetBitmap Create(Control source, double radius)
    {
        Size size = source.Bounds.Size;

        if (size.Width <= 0 || size.Height <= 0)
        {
            throw new InvalidOperationException("Cannot blur a control before it has been arranged.");
        }

        double scaling = TopLevel.GetTopLevel(source)?.RenderScaling ?? 1;
        PixelSize pixelSize = PixelSize.FromSize(size, scaling);
        Vector dpi = new(96 * scaling, 96 * scaling);
        Rect rect = new(size);

        using RenderTargetBitmap sharp = new(pixelSize, dpi);

        using (DrawingContext clear = sharp.CreateDrawingContext())
        {
            clear.FillRectangle(Brushes.Black, rect);
        }

        sharp.Render(source);

        RenderTargetBitmap blurred = new(pixelSize, dpi);

        using (DrawingContext context = blurred.CreateDrawingContext())
        {
            using (context.PushEffect(new ImmutableBlurEffect(radius), rect))
            {
                context.DrawImage(sharp, rect);
            }
        }

        return blurred;
    }
}
