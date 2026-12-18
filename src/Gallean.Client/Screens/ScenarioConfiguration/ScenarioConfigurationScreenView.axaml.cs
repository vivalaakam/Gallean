using System.Collections;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Gallean.Common;

namespace Gallean.Client;

internal sealed partial class ScenarioConfigurationScreenView : UserControl
{
    public ScenarioConfigurationScreenView()
    {
        AvaloniaXamlLoader.Load(this);
        AddHandler(InputElement.KeyDownEvent, OnKeyDownTunnel, RoutingStrategies.Tunnel);
    }

    private void OnKeyDownTunnel(object? sender, KeyEventArgs e)
    {
        // Gamepad-only mapping; real keyboard and mouse input keeps the default behavior.
        if (e.Handled || e.KeyDeviceType != KeyDeviceType.Gamepad || DataContext is not ScenarioConfigurationScreenViewModel viewModel)
        {
            return;
        }

        // The triangle button opens the leader import window, mirroring the Import leader button.
        if (e.Key == GamepadVirtualKeys.Triangle)
        {
            if (viewModel.ImportLeaderCommand.CanExecute(null))
            {
                viewModel.ImportLeaderCommand.Execute(null);
                e.Handled = true;
            }

            return;
        }

        // Left and right cycle the focused selector (portrait, lord, starting hero, difficulty),
        // wrapping around at the ends. Up and down keep the default focus navigation behavior.
        if ((e.Key is Key.Left or Key.Right) && TryCycleSelector(e.Source, viewModel, e.Key == Key.Right ? 1 : -1))
        {
            e.Handled = true;
            return;
        }

        // The gamepad A button is the universal confirm action: it starts the game for the last
        // player and advances to the next player's configuration otherwise. The portrait button
        // acts as a selector rather than an action button, so A confirms the screen from it too;
        // A on other buttons (Back, pager chevrons, Import) is left to activate them.
        if (e.Key == Key.Enter)
        {
            bool isPortraitSelector = e.Source is Button sourceButton && sourceButton.Classes.Contains("portrait");

            if (e.Source is not Button || isPortraitSelector)
            {
                if (viewModel.IsLastPlayer)
                {
                    GameConfiguration configuration = viewModel.GameConfiguration;

                    if (viewModel.Game.StartGameCommand.CanExecute(configuration))
                    {
                        viewModel.Game.StartGameCommand.Execute(configuration);
                        e.Handled = true;
                    }
                }
                else if (viewModel.NextCommand.CanExecute(null))
                {
                    viewModel.NextCommand.Execute(null);
                    e.Handled = true;
                }
            }
        }
    }

    private static bool TryCycleSelector(object? source, ScenarioConfigurationScreenViewModel viewModel, int step)
    {
        switch (source)
        {
            case ComboBox combo:
                return TryCycleComboBox(combo, step);

            case Button { Command: not null } button
                when button.Command == viewModel.NextLordFaceCommand || button.Command == viewModel.PreviousLordFaceCommand:
                // The portrait button and its pager chevrons form a single selector: left and
                // right turn the portrait instead of moving the focus.
                (step > 0 ? viewModel.NextLordFaceCommand : viewModel.PreviousLordFaceCommand).Execute(null);
                return true;

            default:
                return false;
        }
    }

    private static bool TryCycleComboBox(ComboBox combo, int step)
    {
        IEnumerable? source = combo.ItemsSource;

        if (source is null)
        {
            return false;
        }

        object?[] items = source.Cast<object?>().ToArray();

        if (items.Length == 0)
        {
            return false;
        }

        int index = Array.FindIndex(items, item => Equals(item, combo.SelectedItem));
        int next = index < 0
            ? (step > 0 ? 0 : items.Length - 1)
            : (index + step).Mod(items.Length);

        combo.SelectedItem = items[next];

        return true;
    }
}
