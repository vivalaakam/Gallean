using Android.Util;
using Android.Views;

namespace Gallean.Client.Android;

internal static class AndroidGamepad
{
    private const float TriggerThreshold = 0.3f;
    private const float HatThreshold = 0.5f;

    private static readonly Lock Gate = new();
    private static bool loggedDevices;
    private static bool seenPad;
    private static bool buttonA;
    private static bool buttonB;
    private static bool buttonX;
    private static bool buttonY;
    private static bool buttonStart;
    private static bool buttonSelect;
    private static bool buttonL1;
    private static bool buttonR1;
    private static bool buttonL2;
    private static bool buttonR2;
    private static bool dpadCenter;
    private static bool keyUp;
    private static bool keyDown;
    private static bool keyLeft;
    private static bool keyRight;
    private static bool hatUp;
    private static bool hatDown;
    private static bool hatLeft;
    private static bool hatRight;
    private static int leftX;
    private static int leftY;
    private static int rightX;
    private static int rightY;
    private static bool leftTrigger;
    private static bool rightTrigger;

    public static GamepadSnapshot? Read(ILog log)
    {
        LogDevices(log);

        lock (Gate)
        {
            if (!seenPad && !HasController())
            {
                return null;
            }

            return new GamepadSnapshot(
                A: buttonA || dpadCenter,
                B: buttonB,
                Y: buttonY,
                Start: buttonStart,
                DpadUp: keyUp || hatUp,
                DpadDown: keyDown || hatDown,
                DpadLeft: keyLeft || hatLeft,
                DpadRight: keyRight || hatRight,
                LeftStickX: leftX,
                LeftStickY: leftY,
                RightShoulder: buttonR1,
                RightStickX: rightX,
                RightStickY: rightY,
                Select: buttonSelect,
                LeftShoulder: buttonL1,
                X: buttonX,
                LeftTrigger: buttonL2 || leftTrigger,
                GlyphStyle: GamepadGlyphStyle.Xbox,
                RightTrigger: buttonR2 || rightTrigger);
        }
    }

    public static bool HandleKey(KeyEvent e)
    {
        if (!IsPadKey(e.KeyCode))
        {
            return false;
        }

        bool pressed = e.Action != KeyEventActions.Up;

        lock (Gate)
        {
            seenPad = true;

            switch (e.KeyCode)
            {
                case Keycode.ButtonA:
                    buttonA = pressed;
                    break;
                case Keycode.ButtonB:
                    buttonB = pressed;
                    break;
                case Keycode.ButtonX:
                    buttonX = pressed;
                    break;
                case Keycode.ButtonY:
                    buttonY = pressed;
                    break;
                case Keycode.ButtonStart:
                    buttonStart = pressed;
                    break;
                case Keycode.ButtonSelect:
                    buttonSelect = pressed;
                    break;
                case Keycode.ButtonL1:
                    buttonL1 = pressed;
                    break;
                case Keycode.ButtonR1:
                    buttonR1 = pressed;
                    break;
                case Keycode.ButtonL2:
                    buttonL2 = pressed;
                    break;
                case Keycode.ButtonR2:
                    buttonR2 = pressed;
                    break;
                case Keycode.DpadCenter:
                    dpadCenter = pressed;
                    break;
                case Keycode.DpadUp:
                    keyUp = pressed;
                    break;
                case Keycode.DpadDown:
                    keyDown = pressed;
                    break;
                case Keycode.DpadLeft:
                    keyLeft = pressed;
                    break;
                case Keycode.DpadRight:
                    keyRight = pressed;
                    break;
            }
        }

        return true;
    }

    public static bool HandleMotion(MotionEvent e)
    {
        InputSourceType sources = e.Source;

        if (!sources.HasFlag(InputSourceType.ClassJoystick)
            && !sources.HasFlag(InputSourceType.Gamepad)
            && !sources.HasFlag(InputSourceType.Joystick))
        {
            return false;
        }

        InputDevice? device = e.Device;
        float rawRightX = device?.GetMotionRange(Axis.Z) is not null ? e.GetAxisValue(Axis.Z) : e.GetAxisValue(Axis.Rx);
        float rawRightY = device?.GetMotionRange(Axis.Rz) is not null ? e.GetAxisValue(Axis.Rz) : e.GetAxisValue(Axis.Ry);
        float hatX = e.GetAxisValue(Axis.HatX);
        float hatY = e.GetAxisValue(Axis.HatY);

        lock (Gate)
        {
            seenPad = true;
            leftX = AxisToStick(e.GetAxisValue(Axis.X));
            leftY = AxisToStick(e.GetAxisValue(Axis.Y));
            rightX = AxisToStick(rawRightX);
            rightY = AxisToStick(rawRightY);
            leftTrigger = e.GetAxisValue(Axis.Ltrigger) >= TriggerThreshold || e.GetAxisValue(Axis.Brake) >= TriggerThreshold;
            rightTrigger = e.GetAxisValue(Axis.Rtrigger) >= TriggerThreshold || e.GetAxisValue(Axis.Gas) >= TriggerThreshold;
            hatLeft = hatX <= -HatThreshold;
            hatRight = hatX >= HatThreshold;
            hatUp = hatY <= -HatThreshold;
            hatDown = hatY >= HatThreshold;
        }

        return true;
    }

    private static void LogDevices(ILog log)
    {
        if (loggedDevices)
        {
            return;
        }

        loggedDevices = true;
        int[]? ids = InputDevice.GetDeviceIds();

        if (ids is null)
        {
            return;
        }

        foreach (int id in ids)
        {
            InputDevice? device = InputDevice.GetDevice(id);

            if (device is null)
            {
                continue;
            }

            string message = $"Input device id={device.Id} name={device.Name} sources={device.Sources} virtual={device.IsVirtual} controller={IsController(device)}";
            Log.Info("Gallean", message);
            log.Write(message);
        }
    }

    private static bool HasController()
    {
        int[]? ids = InputDevice.GetDeviceIds();

        if (ids is null)
        {
            return false;
        }

        foreach (int id in ids)
        {
            InputDevice? device = InputDevice.GetDevice(id);

            if (device is not null && IsController(device))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsController(InputDevice device)
    {
        if (device.IsVirtual)
        {
            return false;
        }

        if (device.SupportsSource(InputSourceType.Gamepad)
            || device.SupportsSource(InputSourceType.Joystick)
            || device.SupportsSource(InputSourceType.Dpad))
        {
            return true;
        }

        bool[]? keys = device.HasKeys(
        [
            (int)Keycode.ButtonA,
            (int)Keycode.ButtonB,
            (int)Keycode.ButtonStart,
            (int)Keycode.DpadUp
        ]);

        return keys is not null && (keys[0] || keys[1] || keys[2] || keys[3]);
    }

    private static bool IsPadKey(Keycode keyCode)
    {
        return keyCode is Keycode.ButtonA or Keycode.ButtonB or Keycode.ButtonX or Keycode.ButtonY
            or Keycode.ButtonL1 or Keycode.ButtonR1 or Keycode.ButtonL2 or Keycode.ButtonR2
            or Keycode.ButtonStart or Keycode.ButtonSelect
            or Keycode.DpadUp or Keycode.DpadDown or Keycode.DpadLeft or Keycode.DpadRight or Keycode.DpadCenter;
    }

    private static int AxisToStick(float value)
    {
        float clamped = Math.Clamp(value, -1f, 1f);

        return (int)MathF.Round(clamped * 32767f);
    }
}

internal sealed class AndroidGamepadReader(ILog log) : IGamepadStateReader
{
    public GamepadSnapshot? ReadSnapshot()
    {
        return AndroidGamepad.Read(log);
    }
}
