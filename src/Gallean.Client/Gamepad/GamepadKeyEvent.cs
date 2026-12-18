using Avalonia.Input;

namespace Gallean.Client;

/// <summary>
/// A synthetic key event the gamepad service should raise.
/// </summary>
internal readonly record struct GamepadKeyEvent(Key Key, bool IsUp);
