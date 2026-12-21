using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Gallean.Client.Texts;

namespace Gallean.Client;

internal sealed partial class StackTabView : UserControl
{
    private UnitGridSlotReference? focusedUnitSlot;
    private UnitGridSlotReference? hoveredUnitSlot;
    private StackTabViewModel? subscribedViewModel;

    public StackTabView()
    {
        InitializeComponent();
        PurchaseWheel = new PurchaseWheel(RadialMenu);

        DragDropBehavior.Attach(this);
        AddHandler(GotFocusEvent, OnGotFocus, RoutingStrategies.Bubble, true);
        AddHandler(LostFocusEvent, OnLostFocus, RoutingStrategies.Bubble, true);
        AddHandler(PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, true);
        AddHandler(PointerExitedEvent, OnPointerExited, RoutingStrategies.Direct, true);
        AddHandler(PointerPressedEvent, OnTargetingPointerPressed, RoutingStrategies.Bubble);
        AddHandler(PointerReleasedEvent, OnItemPointerReleased, RoutingStrategies.Bubble, true);
    }

    private StackTabViewModel? CurrentViewModel => DataContext as StackTabViewModel;
    private StackTabViewModel ViewModel => (StackTabViewModel)DataContext!;

    private PurchaseWheel PurchaseWheel { get; }

    internal RadialMenu ActionWheel => RadialMenu;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (RadialMenu is { } wheel)
        {
            wheel.IsVisible = false;
        }

        focusedUnitSlot = null;
        hoveredUnitSlot = null;

        if (subscribedViewModel is not null)
        {
            subscribedViewModel.FocusSlotRequested -= OnFocusSlotRequested;
            subscribedViewModel.LeaderHireRequested -= OnLeaderHireRequested;
            subscribedViewModel = null;
        }

        PurchaseWheel.Release();

        if (CurrentViewModel is { } viewModel)
        {
            subscribedViewModel = viewModel;
            viewModel.FocusSlotRequested += OnFocusSlotRequested;
            viewModel.LeaderHireRequested += OnLeaderHireRequested;

            if (this.IsAttachedToVisualTree())
            {
                ScheduleInitialFocus();
            }
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        ScheduleInitialFocus();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        RadialMenu.IsVisible = false;
        PurchaseWheel.Release();
        focusedUnitSlot = null;
        hoveredUnitSlot = null;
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

    internal void OpenRadialMenu()
    {
        PurchaseWheel.Release();

        if (CurrentViewModel is not { IsSelected: true, TargetedAction: null, HasStack: true } viewModel)
        {
            RadialMenu.IsVisible = false;
            return;
        }

        UnitGridSlotReference? reference = hoveredUnitSlot ?? focusedUnitSlot;
        UnitGridSlotViewModel? slot = reference?.Grid.Slots.FirstOrDefault(item => item.Reference == reference);
        List<RadialOption> options = [];
        if (slot?.UnitId is { } unitId)
        {
            UnitGridSlotReference target = slot.Reference;
            options.Add(UnitOption(StackTabViewModel.UnitActionType.Dismiss, IconMoniker.Delete, "Dismiss unit"));
            options.Add(UnitOption(StackTabViewModel.UnitActionType.LockType, IconMoniker.Locked, "Lock unit type"));

            RadialOption UnitOption(StackTabViewModel.UnitActionType action, IconMoniker icon, string label) =>
                new(icon, TextKey.For(label).Translation, new AsyncRelayCommand(
                    () => viewModel.TryExecuteUnitMenuActionAsync(action, target, unitId),
                    () => viewModel.CanExecuteUnitMenuAction(action, target, unitId)));
        }

        if (options.Count == 0)
        {
            RadialMenu.IsVisible = false;
            return;
        }

        RadialMenu.Open(options, slot?.FaceKey, slot?.Details?.Name);
    }

    private void OnFocusSlotRequested(UnitGridSlotReference targetSlot)
    {
        Dispatcher.UIThread.Post(() => RefocusUnitSlot(targetSlot), DispatcherPriority.Loaded);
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
    }

    private void OnLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focused &&
            this.IsVisualAncestorOf(focused))
        {
            return;
        }

        focusedUnitSlot = null;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        UnitGridSlotReference? slot = FindUnitSlotReference(e.Source);

        if (slot != hoveredUnitSlot)
        {
            hoveredUnitSlot = slot;
        }
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        if (hoveredUnitSlot is not null)
        {
            hoveredUnitSlot = null;
        }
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

    private void OnLeaderHireRequested(LeaderPurchaseViewModel purchase)
    {
        PurchaseWheel.Show(purchase, purchase.Options);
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

    private void OnBagDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is StyledElement { DataContext: InventoryItemViewModel item })
        {
            e.Handled = true;

            ViewModel.InventoryTransfer.TransferItemAsync(item.GroupReference).FileAndForget();
        }
    }

    private void OnInventoryFilterKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is ComboBox { IsDropDownOpen: true } comboBox && IsFilterHotkey(e.Key))
        {
            comboBox.IsDropDownOpen = false;
        }
    }

    private static bool IsFilterHotkey(Key key)
    {
        return key is Key.OemTilde or >= Key.D1 and <= Key.D9 or >= Key.NumPad1 and <= Key.NumPad9;
    }

    private void OnItemPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left &&
            e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
            e.Source is StyledElement element)
        {
            switch (element.DataContext)
            {
                case InventoryItemViewModel item:
                    e.Handled = true;
                    ViewModel.EquipItemAsync(item.Reference).FileAndForget();
                    break;

                case LeaderEquipmentSlotViewModel slot:
                    e.Handled = true;
                    ViewModel.UnequipItemAsync(slot.Reference).FileAndForget();
                    break;
            }
        }
    }
}
