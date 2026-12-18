using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Gallean.Client;

internal sealed partial class CityTabView : UserControl
{
    private UnitGridSlotReference? focusedUnitSlot;
    private UnitGridSlotReference? hoveredUnitSlot;
    private CityTabViewModel? subscribedViewModel;
    private IDisposable? topLevelKeyDownSubscription;

    public CityTabView()
    {
        InitializeComponent();

        DragDropBehavior.Attach(this);
        AddHandler(GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble, true);
        AddHandler(LostFocusEvent, OnLostFocus, RoutingStrategies.Bubble, true);
        AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, true);
        AddHandler(PointerExitedEvent, OnPointerExited, RoutingStrategies.Direct, true);
        AddHandler(PointerReleasedEvent, OnItemPointerReleased, RoutingStrategies.Bubble, true);
        AddHandler(PointerPressedEvent, OnTargetingPointerPressed, RoutingStrategies.Bubble);
    }

    private CityTabViewModel? CurrentViewModel => DataContext as CityTabViewModel;
    private CityTabViewModel ViewModel => (CityTabViewModel)DataContext!;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (subscribedViewModel is not null)
        {
            subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            subscribedViewModel.FocusSlotRequested -= OnFocusSlotRequested;
            subscribedViewModel.SetActiveUnitSlot(null);
            subscribedViewModel.SetLeftTriggerHeld(false);
            subscribedViewModel = null;
        }

        if (CurrentViewModel is { } viewModel)
        {
            subscribedViewModel = viewModel;
            viewModel.PropertyChanged += OnViewModelPropertyChanged;
            viewModel.FocusSlotRequested += OnFocusSlotRequested;
            viewModel.SetLeftTriggerHeld(GamepadScope.GetIsLeftTriggerHeld(this));
            SyncActiveUnitSlot();
            UpdateChordHighlight();

            if (this.IsAttachedToVisualTree())
            {
                ScheduleInitialFocus();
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

        ScheduleInitialFocus();
    }

    private void ScheduleInitialFocus()
    {
        Dispatcher.UIThread.Post(FocusInitialUnitSlot, DispatcherPriority.Loaded);
    }

    private void FocusInitialUnitSlot()
    {
        if (!this.IsAttachedToVisualTree() ||
            CurrentViewModel is not { IsSelected: true, TargetedAction: null } viewModel ||
            !ReferenceEquals(viewModel.Screen.Game.TopScreen, viewModel.Screen))
        {
            return;
        }

        if (viewModel.GetInitialFocusSlot() is { } targetSlot)
        {
            RefocusUnitSlot(targetSlot);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        topLevelKeyDownSubscription?.Dispose();
        topLevelKeyDownSubscription = null;
        focusedUnitSlot = null;
        hoveredUnitSlot = null;
        CurrentViewModel?.SetActiveUnitSlot(null);
        CurrentViewModel?.SetLeftTriggerHeld(false);
        ActionButtonsPanel.Classes.Set("gamepad-chord-ready", false);
        ActionButtonsPanel.Classes.Set("gamepad-r2-ready", false);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == GamepadScope.IsLeftTriggerHeldProperty)
        {
            CurrentViewModel?.SetLeftTriggerHeld(GamepadScope.GetIsLeftTriggerHeld(this));
            UpdateChordHighlight();
        }
        else if (change.Property == GamepadScope.IsRightTriggerHeldProperty)
        {
            UpdateChordHighlight();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CityTabViewModel.HasActiveUnit))
        {
            UpdateChordHighlight();
        }
    }

    private void OnFocusSlotRequested(UnitGridSlotReference targetSlot)
    {
        Dispatcher.UIThread.Post(() => RefocusUnitSlot(targetSlot), DispatcherPriority.Loaded);
    }

    private void UpdateChordHighlight()
    {
        bool l2Ready = CurrentViewModel is { HasActiveUnit: true } && GamepadScope.GetIsLeftTriggerHeld(this);
        bool r2Ready = CurrentViewModel is { TargetedAction: null } &&
                       !GamepadScope.GetIsLeftTriggerHeld(this) &&
                       GamepadScope.GetIsRightTriggerHeld(this);
        ActionButtonsPanel.Classes.Set("gamepad-chord-ready", l2Ready);
        ActionButtonsPanel.Classes.Set("gamepad-r2-ready", r2Ready);
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (e.Handled ||
            e.KeyDeviceType != KeyDeviceType.Gamepad ||
            CurrentViewModel is not { IsSelected: true } viewModel ||
            !ReferenceEquals(viewModel.Screen.Game.TopScreen, viewModel.Screen))
        {
            return;
        }

        CityTabViewModel.UnitActionType? action = e.Key switch
        {
            GamepadVirtualKeys.LeftTriggerA => CityTabViewModel.UnitActionType.Heal,
            GamepadVirtualKeys.LeftTriggerB => CityTabViewModel.UnitActionType.Resurrect,
            GamepadVirtualKeys.LeftTriggerX => CityTabViewModel.UnitActionType.Dismiss,
            GamepadVirtualKeys.LeftTriggerY => CityTabViewModel.UnitActionType.LockType,
            _ => null
        };

        if (action is not null)
        {
            e.Handled = true;
            ExecuteActiveUnitActionAsync(viewModel, action.Value).FileAndForget();
            return;
        }

        if (TryHandleCityChord(viewModel, e.Key))
        {
            e.Handled = true;
        }
    }

    private static bool TryHandleCityChord(CityTabViewModel viewModel, Key key)
    {
        switch (key)
        {
            case GamepadVirtualKeys.LeftTriggerLeft:
                if (viewModel.TargetedAction is null &&
                    viewModel.TransferAllCommand.CanExecute(InventoryTransferDirection.FromOther))
                {
                    viewModel.TransferAllCommand.Execute(InventoryTransferDirection.FromOther);
                }

                return true;

            case GamepadVirtualKeys.LeftTriggerRight:
                if (viewModel.TargetedAction is null &&
                    viewModel.TransferAllCommand.CanExecute(InventoryTransferDirection.ToOther))
                {
                    viewModel.TransferAllCommand.Execute(InventoryTransferDirection.ToOther);
                }

                return true;

            case GamepadVirtualKeys.RightTriggerB:
                if (viewModel.TargetedAction is null && viewModel.ExitStackCommand.CanExecute(null))
                {
                    viewModel.ExitStackCommand.Execute(null);
                }

                return true;

            case GamepadVirtualKeys.RightTriggerA:
                if (viewModel.TargetedAction is null &&
                    !viewModel.HasStack &&
                    viewModel.LeaderBlankslate.HireCommand.CanExecute(null))
                {
                    viewModel.LeaderBlankslate.HireCommand.Execute(null);
                }

                return true;

            case GamepadVirtualKeys.RightTriggerX:
                if (viewModel.TargetedAction is null && viewModel.UpgradeCommand.CanExecute(null))
                {
                    viewModel.UpgradeCommand.Execute(null);
                }

                return true;

            case GamepadVirtualKeys.RightTriggerY:
                if (viewModel.TargetedAction is null && viewModel.AutoFitCommand.CanExecute(null))
                {
                    viewModel.AutoFitCommand.Execute(null);
                }

                return true;

            default:
                return false;
        }
    }

    private async Task ExecuteActiveUnitActionAsync(CityTabViewModel viewModel, CityTabViewModel.UnitActionType action)
    {
        UnitGridSlotReference? previousFocusedSlot = focusedUnitSlot;

        if (await viewModel.TryExecuteActiveUnitActionAsync(action) &&
            previousFocusedSlot is { } targetSlot &&
            action is CityTabViewModel.UnitActionType.Heal or CityTabViewModel.UnitActionType.Resurrect)
        {
            Dispatcher.UIThread.Post(() => RefocusUnitSlot(targetSlot), DispatcherPriority.Loaded);
        }
    }

    private void RefocusUnitSlot(UnitGridSlotReference slotReference)
    {
        if (!this.IsAttachedToVisualTree())
        {
            return;
        }

        foreach (Button button in this.GetVisualDescendants().OfType<Button>())
        {
            if (button.DataContext is UnitGridSlotViewModel slot &&
                slot.Reference == slotReference &&
                button.IsEffectivelyVisible &&
                button.IsEffectivelyEnabled)
            {
                button.Focus();
                return;
            }
        }
    }

    private void OnGotFocus(object? sender, FocusChangedEventArgs e)
    {
        focusedUnitSlot = FindUnitSlotReference(e.Source);
        hoveredUnitSlot = null;
        SyncActiveUnitSlot();
    }

    private void OnLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused &&
            this.IsVisualAncestorOf(focused))
        {
            return;
        }

        focusedUnitSlot = null;
        SyncActiveUnitSlot();
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        UnitGridSlotReference? slot = FindUnitSlotReference(e.Source);

        if (slot != hoveredUnitSlot)
        {
            hoveredUnitSlot = slot;
            SyncActiveUnitSlot();
        }
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        if (hoveredUnitSlot is not null)
        {
            hoveredUnitSlot = null;
            SyncActiveUnitSlot();
        }
    }

    private void SyncActiveUnitSlot()
    {
        CurrentViewModel?.SetActiveUnitSlot(hoveredUnitSlot ?? focusedUnitSlot);
    }

    private static UnitGridSlotReference? FindUnitSlotReference(object? source)
    {
        for (Visual? current = source as Visual; current is not null; current = current.GetVisualParent())
        {
            if (current is Button { DataContext: UnitGridSlotViewModel slot })
            {
                return slot.Reference;
            }
        }

        return null;
    }

    private void OnTargetingPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel.TargetedAction is not null)
        {
            e.Handled = true;

            ViewModel.CancelTargetingCommand.Execute(null);
        }
    }

    private void OnInventoryDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is StyledElement { DataContext: InventoryItemViewModel item })
        {
            e.Handled = true;

            item.InvokeAsync().FileAndForget();
        }
    }

    private void OnItemPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left &&
            e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
            e.Source is StyledElement { DataContext: InventoryItemViewModel item })
        {
            e.Handled = true;

            ViewModel.InventoryTransfer.TransferItemAsync(item.GroupReference).FileAndForget();
        }
    }
}
