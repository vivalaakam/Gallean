using Avalonia;
using Avalonia.Skia;
using SkiaSharp;

namespace Gallean.Client;

internal sealed class CapitalBackdropCache(double blurStrength, double edgeFadeWidth) : IDisposable
{
    private const double Tolerance = 0.5;
    private const int MaxEdge = 640;

    private SKImage? image;
    private Sprite? sprite;
    private Rect viewport;
    private float cachedWidth;
    private float cachedHeight;

    public SKImage? Get(SKCanvas canvas, Rect bounds, Rect viewport, Sprite sprite)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return null;
        }

        SKRect mapped = canvas.TotalMatrix.MapRect(bounds.ToSKRect());
        float width = Math.Abs(mapped.Width);
        float height = Math.Abs(mapped.Height);

        if (width < 1 || height < 1)
        {
            return null;
        }

        if (image is not null
            && ReferenceEquals(this.sprite, sprite)
            && Math.Abs(cachedWidth - width) < Tolerance
            && Math.Abs(cachedHeight - height) < Tolerance
            && Close(this.viewport, viewport))
        {
            return image;
        }

        SKImage rendered = Render(bounds, viewport, sprite, width, height);
        image?.Dispose();
        image = rendered;
        this.sprite = sprite;
        this.viewport = viewport;
        cachedWidth = width;
        cachedHeight = height;

        return image;
    }

    public void Dispose()
    {
        image?.Dispose();
        image = null;
        sprite = null;
    }

    private SKImage Render(Rect bounds, Rect viewport, Sprite sprite, float width, float height)
    {
        int pixelWidth = Math.Max(1, (int)Math.Ceiling(width));
        int pixelHeight = Math.Max(1, (int)Math.Ceiling(height));
        int longest = Math.Max(pixelWidth, pixelHeight);

        if (longest > MaxEdge)
        {
            double down = (double)MaxEdge / longest;
            pixelWidth = Math.Max(1, (int)Math.Round(pixelWidth * down));
            pixelHeight = Math.Max(1, (int)Math.Round(pixelHeight * down));
        }

        float scaleX = pixelWidth / (float)bounds.Width;
        float scaleY = pixelHeight / (float)bounds.Height;

        SKRect pixelBounds = new(0, 0, pixelWidth, pixelHeight);
        SKRect pixelViewport = new(
            (float)((viewport.X - bounds.X) * scaleX),
            (float)((viewport.Y - bounds.Y) * scaleY),
            (float)((viewport.Right - bounds.X) * scaleX),
            (float)((viewport.Bottom - bounds.Y) * scaleY));

        SKImageInfo info = new(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        SKSurface? created = SKSurface.Create(info);

        if (created is null)
        {
            throw new InvalidOperationException($"Failed to create a {info.Width}×{info.Height} backdrop surface.");
        }

        using SKSurface surface = created;
        SKCanvas canvas = surface.Canvas;

        SKMatrix transform = SKMatrix.CreateScaleTranslation(
            pixelViewport.Width / sprite.Image.Width,
            pixelViewport.Height / sprite.Image.Height,
            pixelViewport.Left,
            pixelViewport.Top);

        using SKShader shader = sprite.Image.ToShader(SKShaderTileMode.Mirror, SKShaderTileMode.Mirror, RenderSamplingOptions.Linear, transform);
        using SKImageFilter blur = SKImageFilter.CreateBlur((float)(blurStrength * scaleX), (float)(blurStrength * scaleY), SKShaderTileMode.Clamp);
        using SKPaint paint = new()
        {
            Shader = shader,
            ImageFilter = blur
        };

        using SKShader edgeFadeShader = CreateEdgeFadeShader(pixelViewport);
        using SKPaint edgeFadePaint = new()
        {
            Shader = edgeFadeShader,
            BlendMode = SKBlendMode.DstOut
        };

        canvas.DrawRect(pixelBounds, paint);
        canvas.DrawRect(pixelViewport, edgeFadePaint);

        return surface.CreateRasterImage();
    }

    private SKShader CreateEdgeFadeShader(SKRect viewport)
    {
        SKColor opaque = Theme.CapitalScene.EdgeMaskColor.ToSKColor();
        SKColor transparent = Theme.CapitalScene.EdgeMaskFadeColor.ToSKColor();
        SKColor[] colors = [transparent, opaque, opaque, transparent];
        float[] positions = [0.0f, (float)edgeFadeWidth, (float)(1 - edgeFadeWidth), 1.0f];
        SKPoint topLeft = new(viewport.Left, viewport.Top);

        using SKShader horizontal = SKShader.CreateLinearGradient(topLeft, new SKPoint(viewport.Right, viewport.Top), colors, positions, SKShaderTileMode.Clamp);
        using SKShader vertical = SKShader.CreateLinearGradient(topLeft, new SKPoint(viewport.Left, viewport.Bottom), colors, positions, SKShaderTileMode.Clamp);

        return SKShader.CreateCompose(horizontal, vertical, SKBlendMode.DstIn);
    }

    private static bool Close(Rect left, Rect right)
    {
        return Math.Abs(left.X - right.X) < Tolerance
            && Math.Abs(left.Y - right.Y) < Tolerance
            && Math.Abs(left.Width - right.Width) < Tolerance
            && Math.Abs(left.Height - right.Height) < Tolerance;
    }
}
