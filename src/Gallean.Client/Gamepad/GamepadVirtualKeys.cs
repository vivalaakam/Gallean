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
}
