using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;

namespace Gallean.Client;

/// <summary>
/// Drives a software-rendered virtual cursor and synthetic Avalonia mouse events from
/// the gamepad's left stick and A button while the world map is active.
/// </summary>
internal sealed class GamepadPointerController : IDisposable
{
    internal const double BaseCursorSpeed = 900.0;
    private const double ReferenceHeight = 768.0;
    private const double MaxStepSeconds = 0.05;

    private static int dispatchingDepth;

    private readonly TopLevel window;
    private readonly MouseDevice mouseDevice = new();
    private readonly IDisposable pointerMovedSubscription;
    private readonly IDisposable pointerPressedSubscription;

    private Point? cursorPosition;
    private Point? lastRealPointerPosition;
    private bool leftButtonPressed;
    private bool disposed;

    public GamepadPointerController(TopLevel window)
    {
        this.window = window;
        pointerMovedSubscription = window.AddDisposableHandler(
            InputElement.PointerMovedEvent,
            OnRealPointerInput,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
        pointerPressedSubscription = window.AddDisposableHandler(
            InputElement.PointerPressedEvent,
            OnRealPointerInput,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
    }

    internal static bool IsDispatching => dispatchingDepth > 0;

    internal Point? VirtualPosition => cursorPosition;

    public void Update(GamepadSnapshot snapshot, bool wasAPressed, TimeSpan delta, ulong timestamp, bool panActive)
    {
        if (disposed)
        {
            return;
        }

        Vector cursorVector = snapshot.ResolveCursorVector();
        bool movingCursor = cursorVector is not { X: 0, Y: 0 };
        bool aPressedNow = snapshot.A && !wasAPressed;
        bool aReleasedNow = !snapshot.A && leftButtonPressed;

        if (movingCursor || aPressedNow)
        {
            EnsureCursorPosition();
        }

        bool dispatchedMove = false;

        if (movingCursor && cursorPosition is { } currentPosition)
        {
            double speedScale = window.ClientSize.Height > 0
                ? Math.Clamp(window.ClientSize.Height / ReferenceHeight, 0.75, 2.0)
                : 1.0;
            double seconds = Math.Clamp(delta.TotalSeconds, 0.0, MaxStepSeconds);
            Point nextPosition = ClampToClient(currentPosition + cursorVector * (BaseCursorSpeed * speedScale * seconds));

            cursorPosition = nextPosition;
            CursorScope.SetVirtualPosition(window, nextPosition);
            DispatchRawPointer(RawPointerEventType.Move, nextPosition, CurrentModifiers(), timestamp);
            dispatchedMove = true;
        }
        else if (cursorPosition is { } activePosition && panActive)
        {
            Point clamped = ClampToClient(activePosition);
            cursorPosition = clamped;
            CursorScope.SetVirtualPosition(window, clamped);
            DispatchRawPointer(RawPointerEventType.Move, clamped, CurrentModifiers(), timestamp);
            dispatchedMove = true;
        }

        if (aPressedNow && cursorPosition is { } clickPosition)
        {
            clickPosition = ClampToClient(clickPosition);
            cursorPosition = clickPosition;
            CursorScope.SetVirtualPosition(window, clickPosition);

            if (!dispatchedMove)
            {
                DispatchRawPointer(RawPointerEventType.Move, clickPosition, RawInputModifiers.None, timestamp);
            }

            leftButtonPressed = true;
            DispatchRawPointer(RawPointerEventType.LeftButtonDown, clickPosition, RawInputModifiers.LeftMouseButton, timestamp);
        }
        else if (aReleasedNow)
        {
            Point releasePosition = ClampToClient(cursorPosition ?? GetInitialPosition());
            leftButtonPressed = false;
            DispatchRawPointer(RawPointerEventType.LeftButtonUp, releasePosition, RawInputModifiers.None, timestamp);
        }
    }

    public void Deactivate(ulong timestamp)
    {
        ReleaseAndHide(timestamp);
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        ReleaseAndHide(timestamp: 0);
        pointerMovedSubscription.Dispose();
        pointerPressedSubscription.Dispose();
        mouseDevice.Dispose();
    }

    private void OnRealPointerInput(object? sender, PointerEventArgs e)
    {
        if (IsDispatching || disposed)
        {
            return;
        }

        lastRealPointerPosition = e.GetPosition(window);

        if (cursorPosition is not null || leftButtonPressed)
        {
            ReleaseAndHide(timestamp: e.Timestamp);
        }
    }

    private void ReleaseAndHide(ulong timestamp)
    {
        if (leftButtonPressed)
        {
            Point releasePosition = ClampToClient(cursorPosition ?? GetInitialPosition());
            leftButtonPressed = false;
            DispatchRawPointer(RawPointerEventType.LeftButtonUp, releasePosition, RawInputModifiers.None, timestamp);
        }

        if (cursorPosition is not null)
        {
            cursorPosition = null;
            CursorScope.SetVirtualPosition(window, null);
        }
    }

    private void EnsureCursorPosition()
    {
        cursorPosition ??= ClampToClient(GetInitialPosition());
    }

    private Point GetInitialPosition()
    {
        Size clientSize = window.ClientSize;

        if (lastRealPointerPosition is { } real &&
            real.X >= 0 && real.X <= clientSize.Width &&
            real.Y >= 0 && real.Y <= clientSize.Height)
        {
            return real;
        }

        return new Point(clientSize.Width / 2.0, clientSize.Height / 2.0);
    }

    private Point ClampToClient(Point position)
    {
        Size size = window.ClientSize;

        if (size.Width <= 0 || size.Height <= 0)
        {
            return default;
        }

        double maxX = Math.Max(0.0, size.Width - 1.0);
        double maxY = Math.Max(0.0, size.Height - 1.0);

        return new Point(
            Math.Clamp(position.X, 0.0, maxX),
            Math.Clamp(position.Y, 0.0, maxY));
    }

    private RawInputModifiers CurrentModifiers()
    {
        return leftButtonPressed ? RawInputModifiers.LeftMouseButton : RawInputModifiers.None;
    }

    private void DispatchRawPointer(RawPointerEventType type, Point position, RawInputModifiers modifiers, ulong timestamp)
    {
        IInputRoot? inputRoot = window.TryGetInputRoot();
        Action<RawInputEventArgs>? inputHandler = window.PlatformImpl?.Input;

        if (inputRoot is null || inputHandler is null)
        {
            return;
        }

        RawPointerEventArgs args = new(mouseDevice, timestamp, inputRoot, type, position, modifiers);

        dispatchingDepth++;

        try
        {
            inputHandler(args);
        }
        finally
        {
            dispatchingDepth--;
        }
    }
}
