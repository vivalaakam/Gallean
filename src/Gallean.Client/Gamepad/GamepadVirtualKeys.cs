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
}
