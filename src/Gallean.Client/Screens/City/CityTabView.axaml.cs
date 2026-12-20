using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Gallean.Client.Texts;

namespace Gallean.Client;

internal sealed partial class CityTabView : UserControl
{
    private UnitGridSlotReference? focusedUnitSlot;
    private UnitGridSlotReference? hoveredUnitSlot;
    private CityTabViewModel? subscribedViewModel;
    private AbstractGameScreenViewModel? pendingPurchase;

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

        if (RadialMenu is { } wheel)
        {
            wheel.IsVisible = false;
        }

        if (subscribedViewModel is not null)
        {
            subscribedViewModel.FocusSlotRequested -= OnFocusSlotRequested;
            subscribedViewModel.LeaderHireRequested -= OnLeaderHireRequested;
            subscribedViewModel.UnitPurchaseRequested -= OnUnitPurchaseRequested;
            subscribedViewModel = null;
        }

        ReleasePendingPurchase();

        if (CurrentViewModel is { } viewModel)
        {
            subscribedViewModel = viewModel;
            viewModel.FocusSlotRequested += OnFocusSlotRequested;
            viewModel.LeaderHireRequested += OnLeaderHireRequested;
            viewModel.UnitPurchaseRequested += OnUnitPurchaseRequested;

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
        RadialMenu.IsVisible = false;
        ReleasePendingPurchase();

        focusedUnitSlot = null;
        hoveredUnitSlot = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Handled || e.Key != GamepadVirtualKeys.Square ||
            CurrentViewModel is not { IsSelected: true, HasStack: false, TargetedAction: null } viewModel ||
            !ReferenceEquals(viewModel.Screen.Game.TopScreen, viewModel.Screen))
        {
            return;
        }

        viewModel.LeaderBlankslate.HireCommand.Execute(null);
        e.Handled = true;
    }

    private void OnFocusSlotRequested(UnitGridSlotReference targetSlot)
    {
        Dispatcher.UIThread.Post(() => RefocusUnitSlot(targetSlot), DispatcherPriority.Loaded);
    }

    internal RadialMenu ActionWheel => RadialMenu;

    internal void OpenRadialMenu(bool forParty)
    {
        ReleasePendingPurchase();

        if (CurrentViewModel is not { IsSelected: true, TargetedAction: null } viewModel)
        {
            return;
        }

        if (!forParty)
        {
            List<RadialOption> cityOptions =
            [
                new(IconMoniker.Fortification, TextKey.For("Upgrade city").Translation, viewModel.UpgradeCommand)
            ];
            if (viewModel.HasStack)
            {
                cityOptions.Add(new(IconMoniker.Transform, TextKey.For("Auto-fit party").Translation, viewModel.AutoFitCommand));
                cityOptions.Add(new(IconMoniker.Exit, TextKey.For("Exit city").Translation, viewModel.ExitStackCommand));
                string transferLabel = TextKey.For("Transfer all items").Translation;
                cityOptions.Add(new(IconMoniker.ChevronsRight, transferLabel + " → " + TextKey.For("City inventory").Translation,
                    viewModel.TransferAllCommand, InventoryTransferDirection.ToOther));
                cityOptions.Add(new(IconMoniker.ChevronsLeft, transferLabel + " → " + TextKey.For("Party inventory").Translation,
                    viewModel.TransferAllCommand, InventoryTransferDirection.FromOther));
            }
            else
            {
                cityOptions.Add(new(IconMoniker.Stack, TextKey.For("Hire leader").Translation, viewModel.LeaderBlankslate.HireCommand));
            }

            RadialMenu.Open(cityOptions);
            return;
        }

        UnitGridSlotReference? reference = hoveredUnitSlot ?? focusedUnitSlot;
        UnitGridSlotViewModel? slot = reference?.Grid.Slots.FirstOrDefault(item => item.Reference == reference);
        List<RadialOption> partyOptions = [];
        if (slot?.UnitId is { } unitId)
        {
            UnitGridSlotReference target = slot.Reference;
            partyOptions.Add(UnitOption(CityTabViewModel.UnitActionType.Heal, IconMoniker.Heal, "Heal unit"));
            partyOptions.Add(UnitOption(CityTabViewModel.UnitActionType.Resurrect, IconMoniker.Resurrect, "Resurrect unit"));
            partyOptions.Add(UnitOption(CityTabViewModel.UnitActionType.Dismiss, IconMoniker.Delete, "Dismiss unit"));
            partyOptions.Add(UnitOption(CityTabViewModel.UnitActionType.LockType, IconMoniker.Locked, "Lock unit type"));

            RadialOption UnitOption(CityTabViewModel.UnitActionType action, IconMoniker icon, string label) =>
                new(icon, TextKey.For(label).Translation, new AsyncRelayCommand(
                    async () =>
                    {
                        if (await viewModel.TryExecuteUnitMenuActionAsync(action, target, unitId) &&
                            action is CityTabViewModel.UnitActionType.Heal or CityTabViewModel.UnitActionType.Resurrect)
                        {
                            OnFocusSlotRequested(target);
                        }
                    },
                    () => viewModel.CanExecuteUnitMenuAction(action, target, unitId)));
        }

        if (partyOptions.Count == 0)
        {
            RadialMenu.IsVisible = false;
            return;
        }

        RadialMenu.Open(partyOptions, slot?.FaceKey, slot?.Details?.Name);
    }

    private void OnLeaderHireRequested(LeaderPurchaseViewModel purchase)
    {
        ShowPurchaseWheel(purchase, purchase.Options.Select(item => OfferOption(purchase, item.Name, item.Description, item.Status, item.PortraitKey, item.PurchaseCommand)).ToArray());
    }

    private void OnUnitPurchaseRequested(UnitPurchaseViewModel purchase)
    {
        ShowPurchaseWheel(purchase, purchase.Options.Select(item => OfferOption(purchase, item.Name, item.Description, item.Status, item.PortraitKey, item.PurchaseCommand)).ToArray());
    }

    private void ShowPurchaseWheel(AbstractGameScreenViewModel purchase, IReadOnlyList<RadialOption> menuOptions)
    {
        ReleasePendingPurchase();

        if (menuOptions.Count == 0)
        {
            purchase.Dispose();
            RadialMenu.IsVisible = false;
            return;
        }

        pendingPurchase = purchase;
        RadialMenu.Open(menuOptions);
    }

    private RadialOption OfferOption(
        AbstractGameScreenViewModel owner,
        string name,
        string description,
        OfferStatusViewModel status,
        AssetSpriteKey sprite,
        IAsyncRelayCommand purchase)
    {
        string? note = status.UnavailableReason;
        if (status.Price?.IsUnaffordable == true)
        {
            string funds = TextKey.For("Not enough resources").Translation;
            note = string.IsNullOrEmpty(note) ? funds : note + "\n" + funds;
        }

        AsyncRelayCommand command = new(
            async () =>
            {
                await purchase.ExecuteAsync(null);
                if (ReferenceEquals(pendingPurchase, owner))
                {
                    ReleasePendingPurchase();
                }
            },
            () => purchase.CanExecute(null));

        return new RadialOption(
            IconMoniker.Stack,
            name,
            command,
            Sprite: sprite,
            Description: description,
            Price: status.Price,
            Note: note);
    }

    private void ReleasePendingPurchase()
    {
        pendingPurchase?.Dispose();
        pendingPurchase = null;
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
