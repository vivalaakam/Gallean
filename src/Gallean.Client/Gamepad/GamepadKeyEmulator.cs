using Avalonia.Input;

namespace Gallean.Client;

/// <summary>
/// Converts consecutive gamepad snapshots into synthetic key events.
/// Pure decision logic; no SDL or Avalonia dependencies.
/// </summary>
internal sealed class GamepadKeyEmulator(TimeProvider timeProvider)
{
    private static readonly TimeSpan RepeatDelay = TimeSpan.FromMilliseconds(260);
    private static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(110);

    private GamepadSnapshot? previous;
    private DateTimeOffset nextRepeatAt;
    private bool heldEnter;
    private bool heldEscape;
    private bool heldStart;
    private bool heldSquare;
    private bool heldTriangle;
    private bool heldLeftShoulder;
    private bool heldRightShoulder;
    private bool heldSelect;
    private bool heldLeftTriggerA;
    private bool heldLeftTriggerB;
    private bool heldLeftTriggerX;
    private bool heldLeftTriggerY;
    private bool heldLeftTriggerLeft;
    private bool heldLeftTriggerRight;
    private bool heldRightTriggerA;
    private bool heldRightTriggerB;
    private bool heldRightTriggerX;
    private bool heldRightTriggerY;
    private GamepadDirection heldDirection;

    public IReadOnlyList<GamepadKeyEvent> ComputeKeyEvents(GamepadSnapshot? snapshot, bool suppressPointerControlledInputs = false)
    {
        List<GamepadKeyEvent>? events = null;

        if (snapshot is null)
        {
            ReleaseHeldKeys(ref events);
            previous = null;
            nextRepeatAt = DateTimeOffset.MinValue;

            return events ?? (IReadOnlyList<GamepadKeyEvent>)[];
        }

        GamepadSnapshot current = snapshot.Value;
        GamepadSnapshot? was = previous;

        bool leftTriggerChord = current.LeftTrigger;
        bool rightTriggerChord = !leftTriggerChord && current.RightTrigger;
        bool faceChordActive = leftTriggerChord || rightTriggerChord;

        if (suppressPointerControlledInputs || faceChordActive)
        {
            ReleaseButtonIfHeld(ref events, Key.Enter, ref heldEnter);
        }
        else
        {
            EmitButtonEvents(ref events, Key.Enter, current.A, was?.A ?? false, ref heldEnter);
        }

        if (faceChordActive)
        {
            ReleaseButtonIfHeld(ref events, Key.Escape, ref heldEscape);
        }
        else
        {
            EmitButtonEvents(ref events, Key.Escape, current.B, was?.B ?? false, ref heldEscape);
        }

        EmitButtonEvents(ref events, GamepadVirtualKeys.Start, current.Start, was?.Start ?? false, ref heldStart);

        if (leftTriggerChord)
        {
            ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.Square, ref heldSquare);
            ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.Triangle, ref heldTriangle);
            ReleaseRightTriggerChords(ref events);

            EmitChordButtonEvents(ref events, GamepadVirtualKeys.LeftTriggerA, current.A, was?.A ?? false, ref heldLeftTriggerA);
            EmitChordButtonEvents(ref events, GamepadVirtualKeys.LeftTriggerB, current.B, was?.B ?? false, ref heldLeftTriggerB);
            EmitChordButtonEvents(ref events, GamepadVirtualKeys.LeftTriggerX, current.X, was?.X ?? false, ref heldLeftTriggerX);
            EmitChordButtonEvents(ref events, GamepadVirtualKeys.LeftTriggerY, current.Y, was?.Y ?? false, ref heldLeftTriggerY);
        }
        else if (rightTriggerChord)
        {
            ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.Square, ref heldSquare);
            ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.Triangle, ref heldTriangle);
            ReleaseLeftTriggerChords(ref events);

            EmitChordButtonEvents(ref events, GamepadVirtualKeys.RightTriggerA, current.A, was?.A ?? false, ref heldRightTriggerA);
            EmitChordButtonEvents(ref events, GamepadVirtualKeys.RightTriggerB, current.B, was?.B ?? false, ref heldRightTriggerB);
            EmitChordButtonEvents(ref events, GamepadVirtualKeys.RightTriggerX, current.X, was?.X ?? false, ref heldRightTriggerX);
            EmitChordButtonEvents(ref events, GamepadVirtualKeys.RightTriggerY, current.Y, was?.Y ?? false, ref heldRightTriggerY);
        }
        else
        {
            ReleaseLeftTriggerChords(ref events);
            ReleaseRightTriggerChords(ref events);

            EmitButtonEvents(ref events, GamepadVirtualKeys.Square, current.X, was?.X ?? false, ref heldSquare);

            if (suppressPointerControlledInputs)
            {
                ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.Triangle, ref heldTriangle);
            }
            else
            {
                EmitButtonEvents(ref events, GamepadVirtualKeys.Triangle, current.Y, was?.Y ?? false, ref heldTriangle);
            }
        }

        EmitButtonEvents(ref events, GamepadVirtualKeys.LeftShoulder, current.LeftShoulder, was?.LeftShoulder ?? false, ref heldLeftShoulder);
        EmitButtonEvents(ref events, GamepadVirtualKeys.RightShoulder, current.RightShoulder, was?.RightShoulder ?? false, ref heldRightShoulder);
        EmitButtonEvents(ref events, GamepadVirtualKeys.Select, current.Select, was?.Select ?? false, ref heldSelect);

        GamepadDirection currentDirection = current.ResolveDirection();
        GamepadDirection previousDirection = was is null ? GamepadDirection.None : was.Value.ResolveDirection();

        if (leftTriggerChord && !suppressPointerControlledInputs)
        {
            if (heldDirection != GamepadDirection.None)
            {
                AddEvent(ref events, new GamepadKeyEvent(DirectionKey(heldDirection), IsUp: true));
                heldDirection = GamepadDirection.None;
                nextRepeatAt = DateTimeOffset.MinValue;
            }

            EmitChordButtonEvents(
                ref events,
                GamepadVirtualKeys.LeftTriggerLeft,
                currentDirection == GamepadDirection.Left,
                previousDirection == GamepadDirection.Left,
                ref heldLeftTriggerLeft);
            EmitChordButtonEvents(
                ref events,
                GamepadVirtualKeys.LeftTriggerRight,
                currentDirection == GamepadDirection.Right,
                previousDirection == GamepadDirection.Right,
                ref heldLeftTriggerRight);
        }
        else
        {
            ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.LeftTriggerLeft, ref heldLeftTriggerLeft);
            ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.LeftTriggerRight, ref heldLeftTriggerRight);

            if (suppressPointerControlledInputs)
            {
                if (heldDirection != GamepadDirection.None)
                {
                    AddEvent(ref events, new GamepadKeyEvent(DirectionKey(heldDirection), IsUp: true));
                    heldDirection = GamepadDirection.None;
                    nextRepeatAt = DateTimeOffset.MinValue;
                }
            }
            else if (currentDirection != previousDirection)
            {
                if (heldDirection != GamepadDirection.None)
                {
                    AddEvent(ref events, new GamepadKeyEvent(DirectionKey(heldDirection), IsUp: true));
                    heldDirection = GamepadDirection.None;
                }

                if (currentDirection != GamepadDirection.None)
                {
                    AddEvent(ref events, new GamepadKeyEvent(DirectionKey(currentDirection), IsUp: false));
                    heldDirection = currentDirection;
                    nextRepeatAt = timeProvider.GetUtcNow() + RepeatDelay;
                }
            }
            else if (heldDirection != GamepadDirection.None && timeProvider.GetUtcNow() >= nextRepeatAt)
            {
                AddEvent(ref events, new GamepadKeyEvent(DirectionKey(heldDirection), IsUp: false));
                nextRepeatAt = timeProvider.GetUtcNow() + RepeatInterval;
            }
        }

        previous = current;

        return events ?? (IReadOnlyList<GamepadKeyEvent>)[];
    }

    private void ReleaseLeftTriggerChords(ref List<GamepadKeyEvent>? events)
    {
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.LeftTriggerA, ref heldLeftTriggerA);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.LeftTriggerB, ref heldLeftTriggerB);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.LeftTriggerX, ref heldLeftTriggerX);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.LeftTriggerY, ref heldLeftTriggerY);
    }

    private void ReleaseRightTriggerChords(ref List<GamepadKeyEvent>? events)
    {
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.RightTriggerA, ref heldRightTriggerA);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.RightTriggerB, ref heldRightTriggerB);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.RightTriggerX, ref heldRightTriggerX);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.RightTriggerY, ref heldRightTriggerY);
    }

    private void ReleaseHeldKeys(ref List<GamepadKeyEvent>? events)
    {
        ReleaseButtonIfHeld(ref events, Key.Enter, ref heldEnter);
        ReleaseButtonIfHeld(ref events, Key.Escape, ref heldEscape);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.Start, ref heldStart);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.Square, ref heldSquare);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.Triangle, ref heldTriangle);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.LeftShoulder, ref heldLeftShoulder);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.RightShoulder, ref heldRightShoulder);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.Select, ref heldSelect);
        ReleaseLeftTriggerChords(ref events);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.LeftTriggerLeft, ref heldLeftTriggerLeft);
        ReleaseButtonIfHeld(ref events, GamepadVirtualKeys.LeftTriggerRight, ref heldLeftTriggerRight);
        ReleaseRightTriggerChords(ref events);

        if (heldDirection != GamepadDirection.None)
        {
            AddEvent(ref events, new GamepadKeyEvent(DirectionKey(heldDirection), IsUp: true));
            heldDirection = GamepadDirection.None;
        }
    }

    private static void ReleaseButtonIfHeld(ref List<GamepadKeyEvent>? events, Key key, ref bool isHeld)
    {
        if (isHeld)
        {
            AddEvent(ref events, new GamepadKeyEvent(key, IsUp: true));
            isHeld = false;
        }
    }

    private static void EmitChordButtonEvents(ref List<GamepadKeyEvent>? events, Key key, bool currentlyPressed, bool wasPressed, ref bool isHeld)
    {
        if (currentlyPressed && !wasPressed)
        {
            AddEvent(ref events, new GamepadKeyEvent(key, IsUp: false));
            isHeld = true;
        }
        else if (!currentlyPressed && isHeld)
        {
            AddEvent(ref events, new GamepadKeyEvent(key, IsUp: true));
            isHeld = false;
        }
    }

    private static void EmitButtonEvents(ref List<GamepadKeyEvent>? events, Key key, bool currentlyPressed, bool wasPressed, ref bool isHeld)
    {
        if (currentlyPressed && !wasPressed)
        {
            AddEvent(ref events, new GamepadKeyEvent(key, IsUp: false));
            isHeld = true;
        }
        else if (!currentlyPressed && isHeld)
        {
            AddEvent(ref events, new GamepadKeyEvent(key, IsUp: true));
            isHeld = false;
        }
    }

    private static void AddEvent(ref List<GamepadKeyEvent>? events, GamepadKeyEvent evt)
    {
        events ??= [];
        events.Add(evt);
    }

    private static Key DirectionKey(GamepadDirection direction)
    {
        return direction switch
        {
            GamepadDirection.Up => Key.Up,
            GamepadDirection.Down => Key.Down,
            GamepadDirection.Left => Key.Left,
            GamepadDirection.Right => Key.Right,
            _ => Key.None,
        };
    }
}
