using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace Gallean.Client;

internal sealed class CapitalBackdropRenderOperation(
    Rect bounds,
    Rect viewport,
    Sprite sprite,
    CapitalBackdropCache cache) : ICustomDrawOperation
{
    public Rect Bounds => bounds;

    public bool HitTest(Point point)
    {
        return false;
    }

    public bool Equals(ICustomDrawOperation? other)
    {
        return ReferenceEquals(this, other);
    }

    public void Dispose()
    {
    }

    public void Render(ImmediateDrawingContext context)
    {
        using ISkiaSharpApiLease lease = context.GetSkiaApiLease();
        SKCanvas canvas = lease.SkCanvas;
        SKImage? image = cache.Get(canvas, bounds, viewport, sprite);

        if (image is null)
        {
            return;
        }

        byte alpha = (byte)Math.Clamp(Math.Round(lease.CurrentOpacity * byte.MaxValue), byte.MinValue, byte.MaxValue);

        using SKPaint paint = new()
        {
            Color = new SKColor(byte.MaxValue, byte.MaxValue, byte.MaxValue, alpha)
        };

        canvas.DrawImage(image, bounds.ToSKRect(), RenderSamplingOptions.Linear, paint);
    }
}
