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

    public IReadOnlyList<GamepadKeyEvent> ComputeKeyEvents(GamepadSnapshot? snapshot)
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

        EmitButtonEvents(ref events, Key.Enter, current.A, was?.A ?? false);
        EmitButtonEvents(ref events, Key.Escape, current.B || current.Start, (was?.B ?? false) || (was?.Start ?? false));
        EmitButtonEvents(ref events, GamepadVirtualKeys.Triangle, current.Y, was?.Y ?? false);

        GamepadDirection currentDirection = current.ResolveDirection();
        GamepadDirection previousDirection = was is null ? GamepadDirection.None : was.Value.ResolveDirection();

        if (currentDirection != previousDirection)
        {
            if (previousDirection != GamepadDirection.None)
            {
                AddEvent(ref events, new GamepadKeyEvent(DirectionKey(previousDirection), IsUp: true));
            }

            if (currentDirection != GamepadDirection.None)
            {
                AddEvent(ref events, new GamepadKeyEvent(DirectionKey(currentDirection), IsUp: false));
                nextRepeatAt = timeProvider.GetUtcNow() + RepeatDelay;
            }
        }
        else if (currentDirection != GamepadDirection.None && timeProvider.GetUtcNow() >= nextRepeatAt)
        {
            AddEvent(ref events, new GamepadKeyEvent(DirectionKey(currentDirection), IsUp: false));
            nextRepeatAt = timeProvider.GetUtcNow() + RepeatInterval;
        }

        previous = current;

        return events ?? (IReadOnlyList<GamepadKeyEvent>)[];
    }

    private void ReleaseHeldKeys(ref List<GamepadKeyEvent>? events)
    {
        if (previous is null)
        {
            return;
        }

        GamepadSnapshot held = previous.Value;

        if (held.A)
        {
            AddEvent(ref events, new GamepadKeyEvent(Key.Enter, IsUp: true));
        }

        if (held.B || held.Start)
        {
            AddEvent(ref events, new GamepadKeyEvent(Key.Escape, IsUp: true));
        }

        if (held.Y)
        {
            AddEvent(ref events, new GamepadKeyEvent(GamepadVirtualKeys.Triangle, IsUp: true));
        }

        GamepadDirection direction = held.ResolveDirection();

        if (direction != GamepadDirection.None)
        {
            AddEvent(ref events, new GamepadKeyEvent(DirectionKey(direction), IsUp: true));
        }
    }

    private static void EmitButtonEvents(ref List<GamepadKeyEvent>? events, Key key, bool currentlyPressed, bool wasPressed)
    {
        if (currentlyPressed && !wasPressed)
        {
            AddEvent(ref events, new GamepadKeyEvent(key, IsUp: false));
        }
        else if (!currentlyPressed && wasPressed)
        {
            AddEvent(ref events, new GamepadKeyEvent(key, IsUp: true));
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
