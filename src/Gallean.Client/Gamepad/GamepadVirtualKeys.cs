using Avalonia.Input;

namespace Gallean.Client;

/// <summary>
/// Synthetic keys emitted for gamepad buttons that have no natural keyboard equivalent.
/// Screens match on these to implement their own shortcuts.
/// </summary>
internal static class GamepadVirtualKeys
{
    /// <summary>
    /// The triangle (Y) button. F13 is not used by any key binding or screen in the app,
    /// so the synthetic press cannot collide with real input.
    /// </summary>
    internal const Key Triangle = Key.F13;

    /// <summary>
    /// The right shoulder (R1 / RB) button. F14 is not used by any key binding or screen in the app.
    /// </summary>
    internal const Key RightShoulder = Key.F14;

    /// <summary>
    /// The Select / View / PlayStation touchpad button. F15 is not used by any key binding or screen in the app.
    /// </summary>
    internal const Key Select = Key.F15;

    /// <summary>
    /// The left shoulder (L1 / LB) button. F16 is not used by any key binding or screen in the app.
    /// </summary>
    internal const Key LeftShoulder = Key.F16;

    /// <summary>
    /// The square (X) button. F17 is not used by any key binding or screen in the app.
    /// </summary>
    internal const Key Square = Key.F17;

    /// <summary>
    /// Chorded face buttons pressed while L2 (left trigger) is held.
    /// </summary>
    internal const Key LeftTriggerA = Key.F18;
    internal const Key LeftTriggerB = Key.F19;
    internal const Key LeftTriggerX = Key.F20;
    internal const Key LeftTriggerY = Key.F21;

    /// <summary>
    /// Chorded directional inputs pressed while L2 (left trigger) is held.
    /// </summary>
    internal const Key LeftTriggerLeft = Key.F22;
    internal const Key LeftTriggerRight = Key.F23;

    /// <summary>
    /// Chorded face buttons pressed while R2 (right trigger) is held.
    /// </summary>
    internal const Key RightTriggerA = Key.F24;
    internal const Key RightTriggerB = Key.MediaRed;
    internal const Key RightTriggerX = Key.MediaBlue;
    internal const Key RightTriggerY = Key.MediaYellow;

    /// <summary>
    /// The Start / Menu / Options button (opens/closes the pause and settings menu).
    /// </summary>
    internal const Key Start = Key.MediaGreen;
}
