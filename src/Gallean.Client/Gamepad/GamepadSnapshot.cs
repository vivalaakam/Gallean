namespace Gallean.Client;

/// <summary>
/// A single poll of a gamepad: the currently pressed buttons and the left stick state.
/// </summary>
internal readonly record struct GamepadSnapshot(
    bool A,
    bool B,
    bool Y,
    bool Start,
    bool DpadUp,
    bool DpadDown,
    bool DpadLeft,
    bool DpadRight,
    int LeftStickX,
    int LeftStickY)
{
    public GamepadDirection ResolveDirection(int deadZone = 8000)
    {
        if (DpadUp)
        {
            return GamepadDirection.Up;
        }

        if (DpadDown)
        {
            return GamepadDirection.Down;
        }

        if (DpadLeft)
        {
            return GamepadDirection.Left;
        }

        if (DpadRight)
        {
            return GamepadDirection.Right;
        }

        long absX = Math.Abs((long)LeftStickX);
        long absY = Math.Abs((long)LeftStickY);

        if (absX > deadZone && absX > absY)
        {
            return LeftStickX < 0 ? GamepadDirection.Left : GamepadDirection.Right;
        }

        if (absY > deadZone)
        {
            // SDL reports the left stick as a signed axis, centered near zero;
            // "up" reads negative.
            return LeftStickY < 0 ? GamepadDirection.Up : GamepadDirection.Down;
        }

        return GamepadDirection.None;
    }
}
