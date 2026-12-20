using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using System.Windows.Input;

namespace Gallean.Client;

internal sealed record RadialOption(IconMoniker Icon, string Label, ICommand Command, object? Parameter = null);

internal sealed class RadialMenu : StackPanel
{
    private const double OuterRadius = 108;
    private const double MapInnerRadius = 37;
    private const double HeroInnerRadius = 60;
    private const double FirstAngle = -Math.PI / 2;

    private static readonly IBrush RestingFill = new ImmutableSolidColorBrush(Color.Parse("#F21F1A17"));
    private static readonly IBrush SelectedFill = new ImmutableSolidColorBrush(Color.Parse("#895D2E"));
    private static readonly ImmutableSolidColorBrush Rim = new ImmutableSolidColorBrush(Color.Parse("#BA9B69"));
    private static readonly IBrush IconColor = new ImmutableSolidColorBrush(Color.Parse("#FFF0D0"));

    private readonly TextBlock title = new() { Foreground = IconColor, FontSize = 18 };
    private static readonly ImmutablePen BorderPen = new(Rim, 1.5);
    private IReadOnlyList<RadialOption> options = [];
    private StreamGeometry[] sectors = [];
    private AssetSpriteKey? portraitKey;
    private readonly Canvas wheel = new()
    {
        Width = OuterRadius * 2,
        Height = OuterRadius * 2,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center
    };
    private readonly WheelSurface surface;
    private int selectedIndex;

    public RadialMenu()
    {
        IsHitTestVisible = false;
        Spacing = 10;
        Children.Add(new Border
        {
            Background = RestingFill,
            BorderBrush = Rim,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12, 5),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            Child = title
        });

        surface = new WheelSurface(this) { Width = wheel.Width, Height = wheel.Height };
        wheel.Children.Add(surface);

        Children.Add(wheel);
    }

    private void DrawWheel(DrawingContext context)
    {
        for (int i = 0; i < sectors.Length; i++)
        {
            context.DrawGeometry(i == selectedIndex ? SelectedFill : RestingFill, BorderPen, sectors[i]);
        }

        if (portraitKey is not null)
        {
            context.DrawEllipse(RestingFill, BorderPen, new Point(OuterRadius, OuterRadius), HeroInnerRadius, HeroInnerRadius);
        }
    }

    public void Open(IReadOnlyList<RadialOption> menuOptions, AssetSpriteKey? portrait = null, string? name = null)
    {
        options = menuOptions;
        portraitKey = portrait;
        double innerRadius = portraitKey is null ? MapInnerRadius : HeroInnerRadius;
        double sectorAngle = Math.Tau / options.Count;
        sectors = new StreamGeometry[options.Count];
        wheel.Children.Clear();
        wheel.Children.Add(surface);

        for (int i = 0; i < options.Count; i++)
        {
            RadialOption option = options[i];
            double angle = FirstAngle + i * sectorAngle;
            sectors[i] = CreateSector(angle, sectorAngle, innerRadius);
            IconVisual icon = new()
            {
                Moniker = option.Icon,
                Width = 32,
                Height = 32,
                Foreground = IconColor,
                Opacity = option.Command.CanExecute(option.Parameter) ? 1 : 0.45
            };
            Point point = OnCircle((innerRadius + OuterRadius) / 2, angle);
            Canvas.SetLeft(icon, point.X - icon.Width / 2);
            Canvas.SetTop(icon, point.Y - icon.Height / 2);
            wheel.Children.Add(icon);
        }

        if (portraitKey is not null)
        {
            double diameter = 2 * (HeroInnerRadius - 1);
            EllipseClipDecorator plate = new()
            {
                Width = diameter,
                Height = diameter,
                Child = new Panel
                {
                    Children =
                    {
                        new SpriteVisual { SpriteKey = portraitKey, Stretch = Stretch.UniformToFill },
                        new Border
                        {
                            Background = RestingFill,
                            CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(5, 2),
                            Margin = new Thickness(0, 0, 0, 12),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            MaxWidth = 82,
                            Child = new TextBlock
                            {
                                Text = name,
                                Foreground = IconColor,
                                TextAlignment = TextAlignment.Center,
                                TextTrimming = TextTrimming.CharacterEllipsis,
                                FontSize = 14
                            }
                        }
                    }
                }
            };
            Canvas.SetLeft(plate, OuterRadius - diameter / 2);
            Canvas.SetTop(plate, OuterRadius - diameter / 2);
            wheel.Children.Add(plate);
        }

        Select(0);
        IsVisible = true;
    }

    public void Confirm()
    {
        if (!IsVisible)
        {
            return;
        }

        RadialOption option = options[selectedIndex];
        if (option.Command.CanExecute(option.Parameter))
        {
            IsVisible = false;
            option.Command.Execute(option.Parameter);
        }
    }

    public void UpdateSelection(GamepadSnapshot snapshot)
    {
        if (!IsVisible)
        {
            return;
        }

        Vector dpad = snapshot.ResolveDpadVector();
        int index = ResolveSector(dpad != default ? dpad : snapshot.ResolveCursorVector(), options.Count);
        if (index >= 0 && index != selectedIndex)
        {
            Select(index);
        }
    }

    internal static int ResolveSector(Vector direction, int count)
    {
        if (direction is { X: 0, Y: 0 })
        {
            return -1;
        }

        double sectorAngle = Math.Tau / count;
        double angle = Math.Atan2(direction.Y, direction.X) - FirstAngle + sectorAngle / 2;
        angle = (angle + Math.Tau) % Math.Tau;
        return (int)(angle / sectorAngle);
    }

    private void Select(int index)
    {
        selectedIndex = index;
        title.Text = options[index].Label;
        surface.InvalidateVisual();
    }

    private static StreamGeometry CreateSector(double angle, double sectorAngle, double innerRadius)
    {
        double start = angle - sectorAngle / 2;
        double end = angle + sectorAngle / 2;
        StreamGeometry geometry = new();
        using StreamGeometryContext context = geometry.Open();
        context.BeginFigure(OnCircle(OuterRadius, start), true);
        context.ArcTo(OnCircle(OuterRadius, end), new Size(OuterRadius, OuterRadius), 0, false, SweepDirection.Clockwise);
        context.LineTo(OnCircle(innerRadius, end));
        context.ArcTo(OnCircle(innerRadius, start), new Size(innerRadius, innerRadius), 0, false, SweepDirection.CounterClockwise);
        context.EndFigure(true);
        return geometry;
    }

    private static Point OnCircle(double radius, double angle) =>
        new(OuterRadius + Math.Cos(angle) * radius, OuterRadius + Math.Sin(angle) * radius);

    private sealed class WheelSurface(RadialMenu menu) : Control
    {
        public override void Render(DrawingContext context) => menu.DrawWheel(context);
    }

}
