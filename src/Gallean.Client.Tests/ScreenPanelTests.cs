using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SkiaSharp;

namespace Gallean.Client.Tests;

[NonParallelizable]
public sealed class ScreenPanelTests
{
    [AvaloniaTest]
    public void HidesBackdropTest()
    {
        ScreenPanel panel = new()
        {
            Width = 100,
            Height = 80
        };

        Border world = new()
        {
            Background = Brushes.Red,
            DataContext = new OpaqueScreen()
        };

        Border menu = new()
        {
            Background = new SolidColorBrush(Color.FromArgb(120, 8, 7, 10)),
            DataContext = new BlurScreen()
        };

        panel.Children.Add(world);
        panel.Children.Add(menu);

        Window window = new()
        {
            Width = 100,
            Height = 80,
            Content = panel
        };

        try
        {
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.That(world.IsVisible, Is.False);
            Assert.That(menu.IsVisible, Is.True);

            panel.Children.Remove(menu);
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            Assert.That(world.IsVisible, Is.True);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void BlurMixesColorTest()
    {
        Grid grid = new()
        {
            Width = 80,
            Height = 40
        };

        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

        Border left = new() { Background = Brushes.Red };
        Border right = new() { Background = Brushes.Blue };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);

        Window window = new()
        {
            Width = 80,
            Height = 40,
            Content = grid
        };

        try
        {
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            using Bitmap bitmap = BackdropBlur.Create(grid, BackdropBlur.Radius);
            PixelSize fullSize = PixelSize.FromSize(grid.Bounds.Size, window.RenderScaling);
            SKColor center = ReadPixel(bitmap, bitmap.PixelSize.Width / 2, bitmap.PixelSize.Height / 2);

            Assert.That(bitmap.PixelSize, Is.EqualTo(fullSize));
            Assert.That(Math.Abs(center.Red - center.Blue), Is.LessThan(80), $"center {center}");
            Assert.That(center.Red + center.Blue, Is.GreaterThan(80), $"center {center}");
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void CapsBackdropResolutionTest()
    {
        Grid grid = new()
        {
            Width = 1600,
            Height = 900
        };

        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));

        Border left = new() { Background = Brushes.Red };
        Border right = new() { Background = Brushes.Blue };
        Grid.SetColumn(right, 1);
        grid.Children.Add(left);
        grid.Children.Add(right);

        Window window = new()
        {
            Width = 1600,
            Height = 900,
            Content = grid
        };

        try
        {
            window.Show();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            using Bitmap bitmap = BackdropBlur.Create(grid, BackdropBlur.Radius);
            int longest = Math.Max(bitmap.PixelSize.Width, bitmap.PixelSize.Height);
            SKColor center = ReadPixel(bitmap, bitmap.PixelSize.Width / 2, bitmap.PixelSize.Height / 2);

            Assert.That(longest, Is.LessThanOrEqualTo(BackdropBlur.MaxEdge));
            Assert.That(longest, Is.GreaterThan(BackdropBlur.MaxEdge / 2));
            Assert.That(Math.Abs(center.Red - center.Blue), Is.LessThan(80), $"center {center}");
            Assert.That(center.Red + center.Blue, Is.GreaterThan(80), $"center {center}");
        }
        finally
        {
            window.Close();
        }
    }

    private static SKColor ReadPixel(Bitmap bitmap, int x, int y)
    {
        SKImageInfo info = new(bitmap.PixelSize.Width, bitmap.PixelSize.Height, SKColorType.Bgra8888, SKAlphaType.Premul);

        using SKBitmap pixels = new(info);
        bitmap.CopyPixels(new PixelRect(bitmap.PixelSize), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);

        return pixels.GetPixel(x, y);
    }

    private sealed class BlurScreen : AbstractScreenViewModel
    {
        public override bool BlurBackdrop => true;
    }

    private sealed class OpaqueScreen : AbstractScreenViewModel
    {
        public override bool PaintsOwnBackground => true;
    }
}
