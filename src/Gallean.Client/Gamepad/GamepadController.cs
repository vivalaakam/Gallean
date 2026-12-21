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
    private readonly IDisposable pointerMovedSubscription;
    private readonly IDisposable pointerPressedSubscription;
    private readonly IDisposable keyboardInputSubscription;

    private bool disposed;
    private bool loggedInactiveGate;
    private bool wasConnected;
    private bool wasAPressed;
    private bool wasBPressed;
    private bool wasYPressed;
    private Visual? lastFallbackRoot;
    private WorldScreenView? lastActiveWorld;
    private RadialMenu? lastCityWheel;
    private bool wasLeftTriggerHeld;
    private bool wasRightTriggerHeld;

    public GamepadController(TopLevel window, IGamepadStateReader reader, ILog? log = null, TimeProvider? timeProvider = null)
    {
        this.window = window;
        this.reader = reader;
        this.log = log;
        emulator = new GamepadKeyEmulator(timeProvider ?? TimeProvider.System);
        pointerController = new GamepadPointerController(window);

        pointerMovedSubscription = window.AddDisposableHandler(
            InputElement.PointerMovedEvent, OnPointerInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        pointerPressedSubscription = window.AddDisposableHandler(
            InputElement.PointerPressedEvent, OnPointerInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        keyboardInputSubscription = window.AddDisposableHandler(
            InputElement.KeyDownEvent, OnKeyboardInput, RoutingStrategies.Tunnel, handledEventsToo: true);
        Subscribe();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        lastActiveWorld?.World.SetGamepadPanDirection(default);
        lastActiveWorld?.CancelRadialMenu();
        lastActiveWorld = null;
        DismissCityWheel();
        pointerMovedSubscription.Dispose();
        pointerPressedSubscription.Dispose();
        keyboardInputSubscription.Dispose();
        pointerController.Dispose();
        GamepadScope.SetIsGamepadInput(window, false);
        GamepadScope.SetIsConnected(window, false);
        GamepadScope.SetIsLeftTriggerHeld(window, false);
        GamepadScope.SetIsRightTriggerHeld(window, false);

        if (reader is IDisposable disposableReader)
        {
            disposableReader.Dispose();
        }
    }

    private void OnPointerInput(object? sender, PointerEventArgs e)
    {
        if (!GamepadPointerController.IsDispatching)
        {
            GamepadScope.SetIsGamepadInput(window, false);
        }
    }

    private void OnKeyboardInput(object? sender, KeyEventArgs e)
    {
        if (e.KeyDeviceType != KeyDeviceType.Gamepad)
        {
            GamepadScope.SetIsGamepadInput(window, false);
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

            WorldScreenView? activeWorld = GetActiveWorldView();
            CityTabView? activeCity = isConnected ? GetActiveCityView() : null;
            StackTabView? activeStack = activeCity is null && isConnected ? GetActiveStackView() : null;
            RadialMenu? cityWheel = activeCity?.ActionWheel ?? activeStack?.ActionWheel;
            if (!ReferenceEquals(lastCityWheel, cityWheel))
            {
                DismissCityWheel();
                lastCityWheel = cityWheel;
            }

            if (!ReferenceEquals(lastActiveWorld, activeWorld))
            {
                lastActiveWorld?.World.SetGamepadPanDirection(default);
                lastActiveWorld = activeWorld;
            }

            bool leftTriggerHeld = snapshot?.LeftTrigger ?? false;
            bool worldMode = isConnected && activeWorld is not null;
            bool rightTriggerHeld = snapshot?.RightTrigger ?? false;
            bool openMapMenu = leftTriggerHeld && !wasLeftTriggerHeld;
            bool openHeroMenu = rightTriggerHeld && !wasRightTriggerHeld;
            bool openRadialMenu = openMapMenu || openHeroMenu;
            RadialMenu? actionWheel = isConnected ? activeWorld?.ActionWheel ?? cityWheel : null;
            bool radialInput = actionWheel is not null && (openRadialMenu || actionWheel.IsVisible);
            IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(snapshot, worldMode, radialInput);

            if (snapshot is not { } input)
            {
                GamepadScope.SetIsGamepadInput(window, false);
            }
            else if (events.Count > 0 || input.LeftTrigger || input.RightTrigger || input.A || input.Y ||
                     input.ResolveCursorVector() != default || input.ResolvePanVector() != default)
            {
                GamepadScope.SetIsGamepadInput(window, true);
            }

            if (radialInput)
            {
                activeWorld?.World.SetGamepadPanDirection(default);
                pointerController.Deactivate(timestamp);

                GamepadSnapshot radialSnapshot = snapshot!.Value;
                if (radialSnapshot.B && !wasBPressed)
                {
                    actionWheel!.IsVisible = false;
                }
                else if (openRadialMenu && window.DataContext is GameViewModel game)
                {
                    if (activeWorld is not null)
                    {
                        activeWorld.OpenRadialMenu(forHero: !openMapMenu, game);
                    }
                    else if (activeCity is not null)
                    {
                        activeCity.OpenRadialMenu(forParty: !openMapMenu);
                    }
                    else if (activeStack is not null && openHeroMenu)
                    {
                        activeStack.OpenRadialMenu();
                    }
                }
                else
                {
                    if (activeWorld is not null)
                    {
                        activeWorld.UpdateRadialMenu(radialSnapshot);
                    }
                    else
                    {
                        actionWheel!.UpdateSelection(radialSnapshot);
                    }

                    if (radialSnapshot.A && !wasAPressed)
                    {
                        actionWheel!.Confirm();
                    }
                }
            }
            else if (worldMode)
            {
                Vector panVector = snapshot!.Value.ResolvePanVector();
                activeWorld!.World.SetGamepadPanDirection(panVector);
                pointerController.Update(
                    snapshot.Value,
                    wasAPressed,
                    wasYPressed,
                    delta,
                    timestamp,
                    panActive: panVector is not { X: 0, Y: 0 },
                    suppressClick: snapshot.Value.RightTrigger);
            }
            else
            {
                activeWorld?.World.SetGamepadPanDirection(default);
                activeWorld?.CancelRadialMenu();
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

            wasLeftTriggerHeld = leftTriggerHeld;
            wasRightTriggerHeld = rightTriggerHeld;
            wasConnected = isConnected;
            wasAPressed = snapshot?.A ?? false;
            wasBPressed = snapshot?.B ?? false;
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

    private WorldScreenView? GetActiveWorldView()
    {
        if (window is not GameView { TopScreen: WorldScreenViewModel { IsActive: true } } gameView)
        {
            return null;
        }

        return gameView.GetTopScreenRoot() as WorldScreenView;
    }

    private CityTabView? GetActiveCityView()
    {
        if (window is not GameView { TopScreen: ManagementScreenViewModel { SelectedTab: CityTabViewModel } } gameView)
        {
            return null;
        }

        return gameView.GetTopScreenRoot()?.GetVisualDescendants()
            .OfType<CityTabView>().FirstOrDefault(view => view.IsEffectivelyVisible);
    }

    private StackTabView? GetActiveStackView()
    {
        if (window is not GameView { TopScreen: ManagementScreenViewModel { SelectedTab: StackTabViewModel } } gameView)
        {
            return null;
        }

        return gameView.GetTopScreenRoot()?.GetVisualDescendants()
            .OfType<StackTabView>().FirstOrDefault(view => view.IsEffectivelyVisible);
    }

    private void DismissCityWheel()
    {
        if (lastCityWheel is not null)
        {
            lastCityWheel.IsVisible = false;
            lastCityWheel = null;
        }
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
