using Avalonia;
using Avalonia.Controls;

namespace Gallean.Client;

internal sealed partial class GameView : Window
{
    public GameView()
    {
        InitializeComponent();
    }

    internal AbstractScreenViewModel? TopScreen => Screen.TopScreen;

    internal Visual? GetTopScreenRoot()
    {
        return Screen.GetTopScreenRoot();
    }
}
