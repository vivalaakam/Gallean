using Avalonia.Input;
using NUnit.Framework;

namespace Gallean.Client.Tests;

public sealed class GamepadEmulatorTests
{
    [Test]
    public void DPad_Up_ResolvesUp()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: true, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: 0, LeftStickY: 0);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Up));
    }

    [Test]
    public void DPad_Down_ResolvesDown()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: true, DpadLeft: false, DpadRight: false, LeftStickX: 0, LeftStickY: 0);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Down));
    }

    [Test]
    public void DPad_Left_ResolvesLeft()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: true, DpadRight: false, LeftStickX: 0, LeftStickY: 0);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Left));
    }

    [Test]
    public void DPad_Right_ResolvesRight()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: false, DpadRight: true, LeftStickX: 0, LeftStickY: 0);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Right));
    }

    [Test]
    public void Stick_Left_ResolvesLeft()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: -10000, LeftStickY: 0);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Left));
    }

    [Test]
    public void Stick_Right_ResolvesRight()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: 10000, LeftStickY: 0);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Right));
    }

    [Test]
    public void Stick_Up_ResolvesUp()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: 0, LeftStickY: -10000);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Up));
    }

    [Test]
    public void Stick_Down_ResolvesDown()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: 0, LeftStickY: 10000);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Down));
    }

    [Test]
    public void Stick_WithinDeadZone_ResolvesNone()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: 100, LeftStickY: -100);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.None));
    }

    [Test]
    public void Stick_DominantAxisWins()
    {
        // Almost straight up, slightly right: dominant axis is vertical.
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: 1000, LeftStickY: -12000);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Up));
    }

    [Test]
    public void Stick_MinIntValue_DoesNotOverflow()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: int.MinValue, LeftStickY: 0);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Left));
    }

    [Test]
    public void DPad_WinsOverStick()
    {
        GamepadSnapshot snapshot = new(A: false, B: false, Y: false, Start: false, DpadUp: true, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: 0, LeftStickY: 10000);

        Assert.That(snapshot.ResolveDirection(), Is.EqualTo(GamepadDirection.Up));
    }

    [Test]
    public void SdlReader_InitializesReadsAndDisposesCleanly()
    {
        using SdlGamepadStateReader reader = new();

        Assert.That(reader.InitializationError, Is.Null);
        Assert.DoesNotThrow(() => reader.ReadSnapshot());
    }
}

public sealed class GamepadKeyEmulatorTests
{
    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset current = now;

        public void Advance(TimeSpan span)
        {
            current += span;
        }

        public override DateTimeOffset GetUtcNow() => current;
    }

    private static GamepadSnapshot Empty() =>
        new(A: false, B: false, Y: false, Start: false, DpadUp: false, DpadDown: false, DpadLeft: false, DpadRight: false, LeftStickX: 0, LeftStickY: 0);

    private static GamepadSnapshot Direction(GamepadDirection direction) => direction switch
    {
        GamepadDirection.Up => new GamepadSnapshot(false, false, false, false, true, false, false, false, 0, 0),
        GamepadDirection.Down => new GamepadSnapshot(false, false, false, false, false, true, false, false, 0, 0),
        GamepadDirection.Left => new GamepadSnapshot(false, false, false, false, false, false, true, false, 0, 0),
        GamepadDirection.Right => new GamepadSnapshot(false, false, false, false, false, false, false, true, 0, 0),
        _ => Empty(),
    };

    [Test]
    public void A_Press_EmitsEnterDown()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(
            new GamepadSnapshot(true, false, false, false, false, false, false, false, 0, 0));

        Assert.That(events, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Enter, IsUp: false) }));
    }

    [Test]
    public void A_Release_EmitsEnterUp()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));
        emulator.ComputeKeyEvents(new GamepadSnapshot(true, false, false, false, false, false, false, false, 0, 0));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(Empty());

        Assert.That(events, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Enter, IsUp: true) }));
    }

    [Test]
    public void B_Release_EmitsEscapeUp()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));
        emulator.ComputeKeyEvents(new GamepadSnapshot(false, true, false, false, false, false, false, false, 0, 0));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(Empty());

        Assert.That(events, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Escape, IsUp: true) }));
    }

    [Test]
    public void Start_Press_EmitsEscapeDown()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(
            new GamepadSnapshot(false, false, false, true, false, false, false, false, 0, 0));

        Assert.That(events, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Escape, IsUp: false) }));
    }

    [Test]
    public void BAndStart_PressedTogether_EmitsSingleEscapeDownAndUp()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));

        IReadOnlyList<GamepadKeyEvent> downEvents = emulator.ComputeKeyEvents(
            new GamepadSnapshot(false, true, false, true, false, false, false, false, 0, 0));
        Assert.That(downEvents, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Escape, IsUp: false) }));

        // Releasing B while Start stays held must not emit Escape up yet.
        IReadOnlyList<GamepadKeyEvent> stillHeldEvents = emulator.ComputeKeyEvents(
            new GamepadSnapshot(false, false, false, true, false, false, false, false, 0, 0));
        Assert.That(stillHeldEvents, Is.Empty);

        IReadOnlyList<GamepadKeyEvent> upEvents = emulator.ComputeKeyEvents(Empty());
        Assert.That(upEvents, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Escape, IsUp: true) }));
    }

    [Test]
    public void BAndStart_HeldOnDisconnect_EmitsSingleEscapeUp()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));
        emulator.ComputeKeyEvents(new GamepadSnapshot(false, true, false, true, false, false, false, false, 0, 0));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(null);

        Assert.That(events, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Escape, IsUp: true) }));
    }

    [Test]
    public void Y_Press_EmitsTriangleDown()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(
            new GamepadSnapshot(false, false, true, false, false, false, false, false, 0, 0));

        Assert.That(events, Is.EqualTo(new[] { new GamepadKeyEvent(GamepadVirtualKeys.Triangle, IsUp: false) }));
    }

    [Test]
    public void Y_Release_EmitsTriangleUp()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));
        emulator.ComputeKeyEvents(new GamepadSnapshot(false, false, true, false, false, false, false, false, 0, 0));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(Empty());

        Assert.That(events, Is.EqualTo(new[] { new GamepadKeyEvent(GamepadVirtualKeys.Triangle, IsUp: true) }));
    }

    [Test]
    public void DirectionChange_ReleasesPreviousAndPressesNew()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));
        emulator.ComputeKeyEvents(Direction(GamepadDirection.Down));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(Direction(GamepadDirection.Left));

        Assert.That(events, Is.EqualTo(new[]
        {
            new GamepadKeyEvent(Key.Down, IsUp: true),
            new GamepadKeyEvent(Key.Left, IsUp: false),
        }));
    }

    [Test]
    public void DirectionHeld_RepeatsAfterDelayAndInterval()
    {
        MutableTimeProvider timeProvider = new(DateTimeOffset.UtcNow);
        GamepadKeyEmulator emulator = new(timeProvider);

        emulator.ComputeKeyEvents(Direction(GamepadDirection.Down));

        timeProvider.Advance(TimeSpan.FromMilliseconds(260));
        IReadOnlyList<GamepadKeyEvent> firstRepeat = emulator.ComputeKeyEvents(Direction(GamepadDirection.Down));
        Assert.That(firstRepeat, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Down, IsUp: false) }));

        timeProvider.Advance(TimeSpan.FromMilliseconds(50));
        Assert.That(emulator.ComputeKeyEvents(Direction(GamepadDirection.Down)), Is.Empty);

        timeProvider.Advance(TimeSpan.FromMilliseconds(60));
        IReadOnlyList<GamepadKeyEvent> secondRepeat = emulator.ComputeKeyEvents(Direction(GamepadDirection.Down));
        Assert.That(secondRepeat, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Down, IsUp: false) }));
    }

    [Test]
    public void DirectionHeld_NoRepeatTooSoon()
    {
        MutableTimeProvider timeProvider = new(DateTimeOffset.UtcNow);
        GamepadKeyEmulator emulator = new(timeProvider);

        emulator.ComputeKeyEvents(Direction(GamepadDirection.Down));

        timeProvider.Advance(TimeSpan.FromMilliseconds(100));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(Direction(GamepadDirection.Down));

        Assert.That(events, Is.Empty);
    }

    [Test]
    public void DirectionRelease_EmitsKeyUp()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));
        emulator.ComputeKeyEvents(Direction(GamepadDirection.Left));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(Empty());

        Assert.That(events, Is.EqualTo(new[] { new GamepadKeyEvent(Key.Left, IsUp: true) }));
    }

    [Test]
    public void Disconnect_ReleasesHeldKeys()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));
        emulator.ComputeKeyEvents(new GamepadSnapshot(true, false, false, false, false, true, false, false, 0, 0));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(null);

        Assert.That(events, Is.EqualTo(new[]
        {
            new GamepadKeyEvent(Key.Enter, IsUp: true),
            new GamepadKeyEvent(Key.Down, IsUp: true),
        }));
    }

    [Test]
    public void NoController_EmitsNothing()
    {
        GamepadKeyEmulator emulator = new(new MutableTimeProvider(DateTimeOffset.UtcNow));

        IReadOnlyList<GamepadKeyEvent> events = emulator.ComputeKeyEvents(null);

        Assert.That(events, Is.Empty);
    }
}
