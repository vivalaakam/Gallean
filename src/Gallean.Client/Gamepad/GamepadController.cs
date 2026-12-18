using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Gallean.Client;

/// <summary>
/// Listens to a gamepad and emits its actions as synthetic keyboard events on the
/// focused element (falling back to the window), letting the existing hotkey and
/// focus-navigation pipeline handle them.
/// </summary>
internal sealed class GamepadController : IDisposable
{
    private readonly TopLevel window;
    private readonly IGamepadStateReader reader;
    private readonly GamepadKeyEmulator emulator;
    private readonly ILog? log;

    private bool disposed;
    private bool wasConnected;
    private Visual? lastFallbackRoot;

    public GamepadController(TopLevel window, IGamepadStateReader reader, ILog? log = null, TimeProvider? timeProvider = null)
    {
        this.window = window;
        this.reader = reader;
        this.log = log;
        emulator = new GamepadKeyEmulator(timeProvider ?? TimeProvider.System);

        Subscribe();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;

        if (reader is IDisposable disposableReader)
        {
            disposableReader.Dispose();
        }
    }

    private void Subscribe()
    {
        window.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan frameTime)
    {
        if (disposed)
        {
            return;
        }

        try
        {
            GamepadSnapshot? snapshot = IsWindowActive() ? reader.ReadSnapshot() : null;
            bool isConnected = snapshot is not null;
            IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(snapshot);

            if (isConnected && (!wasConnected || events.Count > 0))
            {
                EnsureScreenFocus();
            }

            wasConnected = isConnected;

            foreach (GamepadKeyEvent evt in events)
            {
                Dispatch(evt);
            }
        }
        catch (Exception exception)
        {
            log?.Error("Gamepad polling failed.", exception);
        }

        if (!disposed)
        {
            Subscribe();
        }
    }

    private bool IsWindowActive()
    {
        return window is not Window desktopWindow || (desktopWindow.IsActive && desktopWindow.WindowState != WindowState.Minimized);
    }

    private void Dispatch(GamepadKeyEvent evt)
    {
        if (evt.Key == Key.None)
        {
            return;
        }

        Interactive? target = GetDispatchTarget();

        if (target is null)
        {
            return;
        }

        KeyEventArgs args = new()
        {
            RoutedEvent = evt.IsUp ? InputElement.KeyUpEvent : InputElement.KeyDownEvent,
            Source = target,
            Key = evt.Key,
            KeyModifiers = KeyModifiers.None,
            KeyDeviceType = KeyDeviceType.Gamepad,
        };

        target.RaiseEvent(args);
    }

    private void EnsureScreenFocus()
    {
        if (window is not GameView gameView)
        {
            return;
        }

        Visual? root = gameView.GetTopScreenRoot();

        if (root is null)
        {
            lastFallbackRoot = null;
            return;
        }

        if (!ReferenceEquals(lastFallbackRoot, root))
        {
            lastFallbackRoot = null;
        }

        Interactive? focused = window.FocusManager?.GetFocusedElement() as Interactive;

        if (IsFocusedWithin(focused, root))
        {
            return;
        }

        if (ReferenceEquals(focused, root) && ReferenceEquals(lastFallbackRoot, root))
        {
            return;
        }

        if (!GameView.FocusFirstFocusable(root))
        {
            lastFallbackRoot = root;
        }
    }

    private static bool IsFocusedWithin(Interactive? focused, Visual root)
    {
        if (focused is not Visual visual || ReferenceEquals(visual, root))
        {
            return false;
        }

        for (Visual? current = visual; current is not null; current = GetParent(current))
        {
            if (ReferenceEquals(current, root))
            {
                return true;
            }
        }

        return false;

        static Visual? GetParent(Visual current)
        {
            if (current is OverlayPopupHost)
            {
                return current.Parent as Visual;
            }

            return current.GetVisualParent();
        }
    }

    private Interactive? GetDispatchTarget()
    {
        IInputElement? focused = window.FocusManager?.GetFocusedElement();

        if (focused is Interactive interactive &&
            interactive is Visual visual &&
            visual.IsEffectivelyVisible &&
            window.IsVisualAncestorOf(visual))
        {
            return interactive;
        }

        return window.IsEffectivelyVisible ? window : null;
    }
}
