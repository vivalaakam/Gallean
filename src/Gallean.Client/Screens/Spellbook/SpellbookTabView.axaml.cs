using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Gallean.Client;

internal sealed partial class SpellbookTabView : UserControl
{
    private SpellbookTabViewModel? subscribedViewModel;
    private IDisposable? topLevelKeyDownSubscription;

    public SpellbookTabView()
    {
        AvaloniaXamlLoader.Load(this);
    }

    private SpellbookTabViewModel? CurrentViewModel => DataContext as SpellbookTabViewModel;
    private SpellbookTabViewModel ViewModel => (SpellbookTabViewModel)DataContext!;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (subscribedViewModel is not null)
        {
            subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            subscribedViewModel.SetGamepadConnected(false);
            subscribedViewModel = null;
        }

        if (CurrentViewModel is { } viewModel)
        {
            subscribedViewModel = viewModel;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;

            if (this.IsAttachedToVisualTree())
            {
                SyncGamepadConnected();
                ScheduleRefocusSelectedSpell();
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        TopLevel? topLevel = TopLevel.GetTopLevel(this);

        if (topLevel is not null)
        {
            topLevelKeyDownSubscription = topLevel.AddDisposableHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        }

        SyncGamepadConnected();
        ScheduleRefocusSelectedSpell();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        topLevelKeyDownSubscription?.Dispose();
        topLevelKeyDownSubscription = null;
        CurrentViewModel?.SetGamepadConnected(false);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == GamepadScope.IsConnectedProperty)
        {
            SyncGamepadConnected();
            ScheduleRefocusSelectedSpell();
        }
    }

    private void SyncGamepadConnected()
    {
        CurrentViewModel?.SetGamepadConnected(GamepadScope.GetIsConnected(this));
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SpellbookTabViewModel.SelectedSpell) or nameof(SpellbookTabViewModel.Levels))
        {
            ScheduleRefocusSelectedSpell();
        }
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (e.Handled ||
            e.KeyDeviceType != KeyDeviceType.Gamepad ||
            CurrentViewModel is not { IsSelected: true, IsInForeground: true } viewModel)
        {
            return;
        }

        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right)
        {
            MoveGamepadSelection(viewModel, e.Key);
            RefocusSelectedSpell();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            if (viewModel.ActivateCommand.CanExecute(null))
            {
                viewModel.ActivateCommand.Execute(null);
            }

            e.Handled = true;
        }
        else if (e.Key == GamepadVirtualKeys.Triangle)
        {
            viewModel.ToggleDetails();
            e.Handled = true;
        }
    }

    private void MoveGamepadSelection(SpellbookTabViewModel viewModel, Key direction)
    {
        Visual referenceVisual = this.FindControl<ItemsControl>("LevelsControl") as Visual ?? this;
        List<(Button Button, SpellbookItemViewModel Spell, Point Center, Rect Bounds)> tiles = [];

        foreach (Button button in this.GetVisualDescendants().OfType<Button>())
        {
            if (button.DataContext is SpellbookItemViewModel spell &&
                button.IsEffectivelyVisible &&
                button.Bounds.Width > 0 &&
                button.Bounds.Height > 0)
            {
                Point? center = button.TranslatePoint(new Point(button.Bounds.Width / 2.0, button.Bounds.Height / 2.0), referenceVisual);

                if (center is { } point)
                {
                    tiles.Add((button, spell, point, button.Bounds));
                }
            }
        }

        if (tiles.Count == 0)
        {
            viewModel.MoveGamepadSelection(direction);
            return;
        }

        int currentIndex = -1;

        if (viewModel.SelectedSpell is { } selected)
        {
            for (int index = 0; index < tiles.Count; index++)
            {
                if (ReferenceEquals(tiles[index].Spell, selected))
                {
                    currentIndex = index;
                    break;
                }
            }
        }

        if (currentIndex < 0)
        {
            viewModel.SelectGamepadSpell(tiles[0].Spell);
            return;
        }

        (Button _, SpellbookItemViewModel _, Point currentCenter, Rect currentBounds) = tiles[currentIndex];
        SpellbookItemViewModel? next = null;

        if (direction is Key.Left or Key.Right)
        {
            double rowTolerance = Math.Max(32.0, currentBounds.Height * 0.5);
            double bestDistance = double.MaxValue;

            foreach ((_, SpellbookItemViewModel spell, Point center, _) in tiles)
            {
                if (ReferenceEquals(spell, viewModel.SelectedSpell))
                {
                    continue;
                }

                double dx = center.X - currentCenter.X;
                double dy = Math.Abs(center.Y - currentCenter.Y);

                if (dy > rowTolerance)
                {
                    continue;
                }

                double primary = direction == Key.Right ? dx : -dx;

                if (primary > 2.0 && primary < bestDistance)
                {
                    bestDistance = primary;
                    next = spell;
                }
            }
        }
        else if (direction is Key.Up or Key.Down)
        {
            double minRowDistance = double.MaxValue;

            foreach ((_, SpellbookItemViewModel spell, Point center, _) in tiles)
            {
                if (ReferenceEquals(spell, viewModel.SelectedSpell))
                {
                    continue;
                }

                double dy = direction == Key.Down
                    ? center.Y - currentCenter.Y
                    : currentCenter.Y - center.Y;

                if (dy > 20.0 && dy < minRowDistance)
                {
                    minRowDistance = dy;
                }
            }

            if (minRowDistance < double.MaxValue)
            {
                double bestHorizontalDistance = double.MaxValue;
                double bestVerticalDistance = double.MaxValue;

                foreach ((_, SpellbookItemViewModel spell, Point center, _) in tiles)
                {
                    if (ReferenceEquals(spell, viewModel.SelectedSpell))
                    {
                        continue;
                    }

                    double dy = direction == Key.Down
                        ? center.Y - currentCenter.Y
                        : currentCenter.Y - center.Y;

                    if (dy <= 20.0 || Math.Abs(dy - minRowDistance) > 32.0)
                    {
                        continue;
                    }

                    double dx = Math.Abs(center.X - currentCenter.X);

                    if (dx < bestHorizontalDistance - 0.5 ||
                        (Math.Abs(dx - bestHorizontalDistance) <= 0.5 && dy < bestVerticalDistance))
                    {
                        bestHorizontalDistance = dx;
                        bestVerticalDistance = dy;
                        next = spell;
                    }
                }
            }
        }

        if (next is not null)
        {
            viewModel.SelectGamepadSpell(next);
        }
    }

    private void ScheduleRefocusSelectedSpell()
    {
        if (!this.IsAttachedToVisualTree() || !GamepadScope.GetIsConnected(this))
        {
            return;
        }

        Dispatcher.UIThread.Post(RefocusSelectedSpell, DispatcherPriority.Loaded);
    }

    private void RefocusSelectedSpell()
    {
        if (!this.IsAttachedToVisualTree() ||
            !GamepadScope.GetIsConnected(this) ||
            CurrentViewModel is not { IsSelected: true, IsInForeground: true, SelectedSpell: { } selected })
        {
            return;
        }

        foreach (Button button in this.GetVisualDescendants().OfType<Button>())
        {
            if (ReferenceEquals(button.DataContext, selected) &&
                button.IsEffectivelyVisible &&
                button.Focusable &&
                button.IsEffectivelyEnabled)
            {
                button.BringIntoView();
                button.Focus();
                return;
            }
        }
    }

    private void OnContentPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel.SelectedSpell is not null)
        {
            ViewModel.ClearSelectionCommand.Execute(null);
        }
    }

    private void OnActionZonePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnSpellDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (ViewModel.CastSelectedCommand.CanExecute(null))
        {
            ViewModel.CastSelectedCommand.Execute(null);
            e.Handled = true;
        }
    }
}
