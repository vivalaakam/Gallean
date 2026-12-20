using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using AvaloniaAnimation = Avalonia.Animation.Animation;

namespace Gallean.Client;

internal sealed partial class ScreenPanel : Panel
{
    private readonly Dictionary<Control, AbstractScreenViewModel> screens = [];
    private const double BackdropSizeSlack = 1;

    private Bitmap? backdropImage;
    private Control? backdropSource;
    private Control? pendingBackdrop;
    private Size backdropSize;
    private bool capturing;

    public ScreenPanel()
    {
        XYFocus.SetNavigationModes(this, XYFocusNavigationModes.Disabled);
    }

    [GeneratedAttachedProperty(DefaultValue = true, Inherits = true)]
    public static partial bool GetIsTopmost(Control control);

    protected override void ChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        base.ChildrenChanged(sender, e);

        if (e.OldItems is not null)
        {
            foreach (Control child in e.OldItems)
            {
                if (screens.Remove(child, out AbstractScreenViewModel? screen))
                {
                    screen.PropertyChanged -= OnScreenPropertyChanged;
                }
            }
        }

        if (e.NewItems is not null)
        {
            foreach (Control child in e.NewItems)
            {
                Reveal(child);

                if (child.DataContext is AbstractScreenViewModel screen)
                {
                    screens.Add(child, screen);
                    screen.PropertyChanged += OnScreenPropertyChanged;
                }
            }
        }

        UpdateVisibility();
        UpdateTopmost();
    }

    private static void Reveal(Control child)
    {
        if (child.DataContext is AbstractScreenViewModel screen && screen.RevealDuration > TimeSpan.Zero)
        {
            AvaloniaAnimation animation = new()
            {
                Delay = screen.RevealDelay,
                Duration = screen.RevealDuration,
                Easing = new SineEaseInOut(),
                FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 0.0) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1.0) } }
                }
            };

            RenderOptions.SetRequiresFullOpacityHandling(child, true);

            child.Opacity = 0;
            animation.RunAsync(child).FileAndForget();
        }
    }

    private void OnScreenPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AbstractScreenViewModel.PaintsOwnBackground))
        {
            UpdateVisibility();
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Size result = base.ArrangeOverride(finalSize);

        if (!capturing && pendingBackdrop is Control source && CanCapture(source, finalSize) && !HasCurrentBackdrop(source, finalSize))
        {
            CaptureNow(finalSize);
        }

        return result;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);

        if (capturing || backdropSource is null || backdropImage is null)
        {
            return;
        }

        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0 || SameBackdropSize(e.NewSize, backdropSize))
        {
            return;
        }

        pendingBackdrop = backdropSource;
        backdropSource.IsVisible = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ClearBackdrop();
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateVisibility()
    {
        bool isCovered = false;
        bool isBlurred = false;
        Control? blurSource = null;

        for (int index = Children.Count - 1; index >= 0; index--)
        {
            Control child = Children[index];
            bool blurThis = isBlurred && !isCovered;

            if (blurThis && blurSource is null)
            {
                blurSource = child;
            }
            else
            {
                child.IsVisible = !isCovered;
            }

            if (child.DataContext is AbstractScreenViewModel { PaintsOwnBackground: true })
            {
                isCovered = true;
            }

            if (child.DataContext is AbstractScreenViewModel { BlurBackdrop: true })
            {
                isBlurred = true;
            }
        }

        UpdateBackdrop(blurSource);
    }

    private void UpdateBackdrop(Control? source)
    {
        if (capturing)
        {
            return;
        }

        if (source is null)
        {
            ClearBackdrop();
            return;
        }

        if (HasCurrentBackdrop(source, Bounds.Size))
        {
            source.IsVisible = false;
            return;
        }

        source.IsVisible = true;
        pendingBackdrop = source;

        if (CanCapture(source, Bounds.Size))
        {
            CaptureNow(Bounds.Size);
        }
    }

    private void CaptureNow(Size panelSize)
    {
        if (capturing || pendingBackdrop is not Control source || !CanCapture(source, panelSize))
        {
            return;
        }

        capturing = true;

        try
        {
            Bitmap image = BackdropBlur.Create(source, BackdropBlur.Radius);
            Bitmap? previous = backdropImage;
            backdropImage = image;
            backdropSource = source;
            backdropSize = panelSize;
            pendingBackdrop = null;
            Background = new ImageBrush(image) { Stretch = Stretch.Fill };
            source.IsVisible = false;
            previous?.Dispose();
        }
        finally
        {
            capturing = false;
        }
    }

    private void ClearBackdrop()
    {
        pendingBackdrop = null;
        backdropSource = null;
        backdropSize = default;

        if (backdropImage is not null)
        {
            Bitmap image = backdropImage;
            backdropImage = null;
            Background = null;
            image.Dispose();
        }
    }

    private bool HasCurrentBackdrop(Control source, Size panelSize)
    {
        return backdropImage is not null
            && ReferenceEquals(backdropSource, source)
            && SameBackdropSize(backdropSize, panelSize)
            && panelSize.Width > 0
            && panelSize.Height > 0;
    }

    private static bool SameBackdropSize(Size left, Size right)
    {
        return Math.Abs(left.Width - right.Width) < BackdropSizeSlack
            && Math.Abs(left.Height - right.Height) < BackdropSizeSlack;
    }

    private static bool CanCapture(Control source, Size panelSize)
    {
        return source.Bounds.Width > 0
            && source.Bounds.Height > 0
            && panelSize.Width > 0
            && panelSize.Height > 0;
    }

    private void UpdateTopmost()
    {
        for (int index = 0; index < Children.Count; index++)
        {
            Control child = Children[index];
            bool isTopmost = index == Children.Count - 1;

            child.SetValue(IsTopmostProperty, isTopmost);

            KeyboardNavigationMode navigationMode;
            if (isTopmost)
            {
                navigationMode = KeyboardNavigationMode.Cycle;
            }
            else
            {
                navigationMode = KeyboardNavigationMode.None;
            }

            KeyboardNavigation.SetTabNavigation(child, navigationMode);

            XYFocus.SetNavigationModes(
                child,
                isTopmost
                    ? XYFocusNavigationModes.Gamepad | XYFocusNavigationModes.Remote
                    : XYFocusNavigationModes.Disabled);
        }
    }
}
