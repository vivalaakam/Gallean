using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Gallean.Client;

internal sealed partial class ManagementScreenView : UserControl
{
    private IDisposable? topLevelKeyDownSubscription;

    public ManagementScreenView()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        TopLevel? topLevel = TopLevel.GetTopLevel(this);

        if (topLevel is not null)
        {
            topLevelKeyDownSubscription = topLevel.AddDisposableHandler(KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
        }

        UpdateGamepadState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        topLevelKeyDownSubscription?.Dispose();
        topLevelKeyDownSubscription = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == GamepadScope.IsConnectedProperty)
        {
            UpdateGamepadState();
        }
    }

    private void UpdateGamepadState()
    {
        bool connected = GamepadScope.GetIsConnected(this);
        PreviousTabIcon.IsVisible = !connected;
        NextTabIcon.IsVisible = !connected;
        PreviousTabButton.Classes.Set("gamepad", connected);
        NextTabButton.Classes.Set("gamepad", connected);
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        if (e.Handled ||
            e.KeyDeviceType != KeyDeviceType.Gamepad ||
            DataContext is not ManagementScreenViewModel viewModel ||
            !ReferenceEquals(viewModel.Game.TopScreen, viewModel))
        {
            return;
        }

        if (e.Key == GamepadVirtualKeys.LeftShoulder && viewModel.SelectPreviousTabCommand.CanExecute(null))
        {
            viewModel.SelectPreviousTabCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == GamepadVirtualKeys.RightShoulder && viewModel.SelectNextTabCommand.CanExecute(null))
        {
            viewModel.SelectNextTabCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == GamepadVirtualKeys.Square &&
                 viewModel.SelectedTab is StackTabViewModel { HasStack: false, TargetedAction: null, LeaderBlankslate: { } blankslate } &&
                 blankslate.HireCommand.CanExecute(null))
        {
            blankslate.HireCommand.Execute(null);
            e.Handled = true;
        }
    }
}
