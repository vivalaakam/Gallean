namespace Gallean.Client;

/// <summary>
/// Reads the physical gamepad state. Returns null when no controller is attached.
/// </summary>
internal interface IGamepadStateReader
{
    GamepadSnapshot? ReadSnapshot();
}
