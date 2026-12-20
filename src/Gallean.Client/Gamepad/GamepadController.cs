using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Gallean.Client;

internal sealed class GamepadController : IDisposable
{
    private readonly TopLevel window;
    private readonly IGamepadStateReader reader;
    private readonly GamepadKeyEmulator emulator;
    private readonly GamepadPointerController pointerController;
    private readonly AnimationClock frameClock = new();
    private readonly ILog? log;

    private bool disposed;
    private bool loggedInactiveGate;
    private bool wasConnected;
    private bool wasAPressed;
    private bool wasYPressed;
    private Visual? lastFallbackRoot;
    private WorldVisual? lastActiveWorld;

    public GamepadController(TopLevel window, IGamepadStateReader reader, ILog? log = null, TimeProvider? timeProvider = null)
    {
        this.window = window;
        this.reader = reader;
        this.log = log;
        emulator = new GamepadKeyEmulator(timeProvider ?? TimeProvider.System);
        pointerController = new GamepadPointerController(window);

        Subscribe();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        lastActiveWorld?.SetGamepadPanDirection(default);
        lastActiveWorld?.SetGamepadZoomDirection(0);
        lastActiveWorld = null;
        pointerController.Dispose();
        GamepadScope.SetIsConnected(window, false);
        GamepadScope.SetIsLeftTriggerHeld(window, false);
        GamepadScope.SetIsRightTriggerHeld(window, false);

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
            TimeSpan delta = frameClock.Tick();
            ulong timestamp = (ulong)Math.Max(0.0, frameClock.Now.TotalMilliseconds);

            GamepadSnapshot? snapshot = IsWindowActive() ? reader.ReadSnapshot() : null;

            if (snapshot is { } rawSnapshot && SettingsScope.GetSettings(window).NintendoGamepadLayout)
            {
                snapshot = rawSnapshot.ApplyNintendoLayout();
            }

            bool isConnected = snapshot is not null;
            GamepadScope.SetIsConnected(window, isConnected);

            if (window is GameView gameView)
            {
                gameView.SetGamepadHints(isConnected);
            }

            if (snapshot is { } currentSnapshot)
            {
                GamepadScope.SetGlyphStyle(window, currentSnapshot.GlyphStyle);
                GamepadScope.SetIsLeftTriggerHeld(window, currentSnapshot.LeftTrigger);
                GamepadScope.SetIsRightTriggerHeld(window, currentSnapshot.RightTrigger);
            }
            else
            {
                GamepadScope.SetIsLeftTriggerHeld(window, false);
                GamepadScope.SetIsRightTriggerHeld(window, false);
            }

            WorldVisual? activeWorld = GetActiveWorldVisual();

            if (!ReferenceEquals(lastActiveWorld, activeWorld))
            {
                lastActiveWorld?.SetGamepadPanDirection(default);
                lastActiveWorld?.SetGamepadZoomDirection(0);
                lastActiveWorld = activeWorld;
            }

            bool worldMode = isConnected && activeWorld is not null;
            IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(snapshot, suppressPointerControlledInputs: worldMode);

            if (worldMode)
            {
                int zoomDirection = snapshot!.Value.LeftTrigger
                    ? (snapshot.Value.DpadUp ? 1 : snapshot.Value.DpadDown ? -1 : 0)
                    : 0;
                Vector panVector = snapshot.Value.ResolvePanVector(includeDpad: zoomDirection == 0);
                bool suppressPointerClick = snapshot.Value.LeftTrigger || snapshot.Value.RightTrigger;
                activeWorld!.SetGamepadZoomDirection(zoomDirection);
                activeWorld!.SetGamepadPanDirection(panVector);
                pointerController.Update(
                    snapshot.Value,
                    wasAPressed,
                    wasYPressed,
                    delta,
                    timestamp,
                    panActive: panVector is not { X: 0, Y: 0 },
                    suppressClick: suppressPointerClick);
            }
            else
            {
                activeWorld?.SetGamepadPanDirection(default);
                activeWorld?.SetGamepadZoomDirection(0);
                pointerController.Deactivate(timestamp);
                if (snapshot is { } preview && (preview.RightStickX != 0 || preview.RightStickY != 0) &&
                    window is GameView { TopScreen: SettingsScreenViewModel } settingsWindow &&
                    settingsWindow.GetTopScreenRoot() is SettingsScreenView settingsView)
                {
                    var stick = preview with { LeftStickX = preview.RightStickX, LeftStickY = preview.RightStickY };
                    settingsView.MovePreview(pointerController.CursorDelta(stick.ResolveCursorVector(), delta));
                }

                if (isConnected && (!wasConnected || events.Count > 0))
                {
                    EnsureScreenFocus();
                }
            }

            wasConnected = isConnected;
            wasAPressed = snapshot?.A ?? false;
            wasYPressed = snapshot?.Y ?? false;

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

    private WorldVisual? GetActiveWorldVisual()
    {
        if (window is not GameView { TopScreen: WorldScreenViewModel } gameView)
        {
            return null;
        }

        return gameView.GetTopScreenRoot() is WorldScreenView worldView
            ? worldView.World
            : null;
    }

    private bool IsWindowActive()
    {
        if (window is not Window desktopWindow)
        {
            return true;
        }

        if (desktopWindow.WindowState == WindowState.Minimized)
        {
            NoteInactiveGate("minimized");
            return false;
        }

        // Gamescope keeps the fullscreen window as _NET_ACTIVE_WINDOW but often never
        // delivers FocusIn, so Avalonia leaves IsActive false and the pad is never read.
        if (desktopWindow.WindowState == WindowState.FullScreen || desktopWindow.IsActive)
        {
            return true;
        }

        NoteInactiveGate($"state={desktopWindow.WindowState} active={desktopWindow.IsActive}");
        return false;
    }

    private void NoteInactiveGate(string reason)
    {
        if (loggedInactiveGate)
        {
            return;
        }

        loggedInactiveGate = true;
        log?.Write($"Gamepad polling skipped: {reason}.");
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
