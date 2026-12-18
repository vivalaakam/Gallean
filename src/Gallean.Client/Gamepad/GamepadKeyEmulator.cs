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
    private bool heldTriangle;
    private bool heldRightShoulder;
    private bool heldSelect;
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

        if (suppressPointerControlledInputs)
        {
            if (heldEnter)
            {
                AddEvent(ref events, new GamepadKeyEvent(Key.Enter, IsUp: true));
                heldEnter = false;
            }
        }
        else
        {
            EmitButtonEvents(ref events, Key.Enter, current.A, was?.A ?? false, ref heldEnter);
        }

        EmitButtonEvents(ref events, Key.Escape, current.B || current.Start, (was?.B ?? false) || (was?.Start ?? false), ref heldEscape);
        EmitButtonEvents(ref events, GamepadVirtualKeys.Triangle, current.Y, was?.Y ?? false, ref heldTriangle);
        EmitButtonEvents(ref events, GamepadVirtualKeys.RightShoulder, current.RightShoulder, was?.RightShoulder ?? false, ref heldRightShoulder);
        EmitButtonEvents(ref events, GamepadVirtualKeys.Select, current.Select, was?.Select ?? false, ref heldSelect);

        if (suppressPointerControlledInputs)
        {
            if (heldDirection != GamepadDirection.None)
            {
                AddEvent(ref events, new GamepadKeyEvent(DirectionKey(heldDirection), IsUp: true));
                heldDirection = GamepadDirection.None;
                nextRepeatAt = DateTimeOffset.MinValue;
            }
        }
        else
        {
            GamepadDirection currentDirection = current.ResolveDirection();
            GamepadDirection previousDirection = was is null ? GamepadDirection.None : was.Value.ResolveDirection();

            if (currentDirection != previousDirection)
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

    private void ReleaseHeldKeys(ref List<GamepadKeyEvent>? events)
    {
        if (heldEnter)
        {
            AddEvent(ref events, new GamepadKeyEvent(Key.Enter, IsUp: true));
            heldEnter = false;
        }

        if (heldEscape)
        {
            AddEvent(ref events, new GamepadKeyEvent(Key.Escape, IsUp: true));
            heldEscape = false;
        }

        if (heldTriangle)
        {
            AddEvent(ref events, new GamepadKeyEvent(GamepadVirtualKeys.Triangle, IsUp: true));
            heldTriangle = false;
        }

        if (heldRightShoulder)
        {
            AddEvent(ref events, new GamepadKeyEvent(GamepadVirtualKeys.RightShoulder, IsUp: true));
            heldRightShoulder = false;
        }

        if (heldSelect)
        {
            AddEvent(ref events, new GamepadKeyEvent(GamepadVirtualKeys.Select, IsUp: true));
            heldSelect = false;
        }

        if (heldDirection != GamepadDirection.None)
        {
            AddEvent(ref events, new GamepadKeyEvent(DirectionKey(heldDirection), IsUp: true));
            heldDirection = GamepadDirection.None;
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
