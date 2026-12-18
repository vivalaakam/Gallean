using System.Runtime.InteropServices;

namespace Gallean.Client;

/// <summary>
/// Reads gamepad state through SDL2 via direct native function pointers (NativeAOT-safe).
/// </summary>
internal sealed unsafe class SdlGamepadStateReader : IGamepadStateReader, IDisposable
{
    private const uint SdlInitGameController = 0x00002000u;
    private const int SdlTrue = 1;

    private const int ButtonA = 0;
    private const int ButtonB = 1;
    private const int ButtonX = 2;
    private const int ButtonY = 3;
    private const int ButtonBack = 4;
    private const int ButtonStart = 6;
    private const int ButtonLeftShoulder = 9;
    private const int ButtonRightShoulder = 10;
    private const int ButtonDpadUp = 11;
    private const int ButtonDpadDown = 12;
    private const int ButtonDpadLeft = 13;
    private const int ButtonDpadRight = 14;
    private const int ButtonTouchpad = 20;

    private const int AxisLeftX = 0;
    private const int AxisLeftY = 1;
    private const int AxisRightX = 2;
    private const int AxisRightY = 3;
    private const int AxisTriggerLeft = 4;
    private const int AxisTriggerRight = 5;
    private const int TriggerDeadZone = 8000;

    private const int ControllerTypePs3 = 3;
    private const int ControllerTypePs4 = 4;
    private const int ControllerTypePs5 = 7;

    private nint libraryHandle;
    private bool subSystemInitialized;
    private readonly Exception? initializationError;

    private delegate* unmanaged[Cdecl]<uint, int> initSubSystem;
    private delegate* unmanaged[Cdecl]<uint, void> quitSubSystem;
    private delegate* unmanaged[Cdecl]<void> gameControllerUpdate;
    private delegate* unmanaged[Cdecl]<int> numJoysticks;
    private delegate* unmanaged[Cdecl]<int, int> isGameController;
    private delegate* unmanaged[Cdecl]<int, nint> gameControllerOpen;
    private delegate* unmanaged[Cdecl]<nint, void> gameControllerClose;
    private delegate* unmanaged[Cdecl]<nint, int> gameControllerGetAttached;
    private delegate* unmanaged[Cdecl]<nint, int, byte> gameControllerGetButton;
    private delegate* unmanaged[Cdecl]<nint, int, short> gameControllerGetAxis;
    private delegate* unmanaged[Cdecl]<nint, int> gameControllerGetType;

    private nint controller;
    private bool attached;
    private bool disposed;

    internal SdlGamepadStateReader()
    {
        try
        {
            libraryHandle = LoadSdlLibrary();

            initSubSystem = (delegate* unmanaged[Cdecl]<uint, int>)NativeLibrary.GetExport(libraryHandle, "SDL_InitSubSystem");
            quitSubSystem = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(libraryHandle, "SDL_QuitSubSystem");
            gameControllerUpdate = (delegate* unmanaged[Cdecl]<void>)NativeLibrary.GetExport(libraryHandle, "SDL_GameControllerUpdate");
            numJoysticks = (delegate* unmanaged[Cdecl]<int>)NativeLibrary.GetExport(libraryHandle, "SDL_NumJoysticks");
            isGameController = (delegate* unmanaged[Cdecl]<int, int>)NativeLibrary.GetExport(libraryHandle, "SDL_IsGameController");
            gameControllerOpen = (delegate* unmanaged[Cdecl]<int, nint>)NativeLibrary.GetExport(libraryHandle, "SDL_GameControllerOpen");
            gameControllerClose = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(libraryHandle, "SDL_GameControllerClose");
            gameControllerGetAttached = (delegate* unmanaged[Cdecl]<nint, int>)NativeLibrary.GetExport(libraryHandle, "SDL_GameControllerGetAttached");
            gameControllerGetButton = (delegate* unmanaged[Cdecl]<nint, int, byte>)NativeLibrary.GetExport(libraryHandle, "SDL_GameControllerGetButton");
            gameControllerGetAxis = (delegate* unmanaged[Cdecl]<nint, int, short>)NativeLibrary.GetExport(libraryHandle, "SDL_GameControllerGetAxis");

            if (NativeLibrary.TryGetExport(libraryHandle, "SDL_GameControllerGetType", out nint getTypeExport))
            {
                gameControllerGetType = (delegate* unmanaged[Cdecl]<nint, int>)getTypeExport;
            }

            int initResult = initSubSystem(SdlInitGameController);

            if (initResult != 0)
            {
                throw new InvalidOperationException($"SDL_InitSubSystem(SDL_INIT_GAMECONTROLLER) failed with code {initResult}.");
            }

            subSystemInitialized = true;
        }
        catch (Exception exception)
        {
            if (libraryHandle != 0)
            {
                NativeLibrary.Free(libraryHandle);
                libraryHandle = 0;
            }

            initializationError = exception;
        }
    }

    internal Exception? InitializationError => initializationError;

    public GamepadSnapshot? ReadSnapshot()
    {
        if (!subSystemInitialized || disposed)
        {
            return null;
        }

        try
        {
            // Pump joystick/controller driver state before enumerating so hot-plugged and
            // reconnected controllers are discovered by SDL_NumJoysticks.
            gameControllerUpdate();

            bool openedNow = EnsureControllerOpened();

            if (controller == 0 || !attached)
            {
                return null;
            }

            if (openedNow)
            {
                gameControllerUpdate();
            }

            if (gameControllerGetAttached(controller) != SdlTrue)
            {
                CloseController();
                return null;
            }

            return new GamepadSnapshot(
                A: gameControllerGetButton(controller, ButtonA) == 1,
                B: gameControllerGetButton(controller, ButtonB) == 1,
                Y: gameControllerGetButton(controller, ButtonY) == 1,
                Start: gameControllerGetButton(controller, ButtonStart) == 1,
                DpadUp: gameControllerGetButton(controller, ButtonDpadUp) == 1,
                DpadDown: gameControllerGetButton(controller, ButtonDpadDown) == 1,
                DpadLeft: gameControllerGetButton(controller, ButtonDpadLeft) == 1,
                DpadRight: gameControllerGetButton(controller, ButtonDpadRight) == 1,
                LeftStickX: gameControllerGetAxis(controller, AxisLeftX),
                LeftStickY: gameControllerGetAxis(controller, AxisLeftY),
                RightShoulder: gameControllerGetButton(controller, ButtonRightShoulder) == 1,
                RightStickX: gameControllerGetAxis(controller, AxisRightX),
                RightStickY: gameControllerGetAxis(controller, AxisRightY),
                Select: gameControllerGetButton(controller, ButtonBack) == 1 || gameControllerGetButton(controller, ButtonTouchpad) == 1,
                LeftShoulder: gameControllerGetButton(controller, ButtonLeftShoulder) == 1,
                X: gameControllerGetButton(controller, ButtonX) == 1,
                LeftTrigger: gameControllerGetAxis(controller, AxisTriggerLeft) > TriggerDeadZone,
                GlyphStyle: ResolveGlyphStyle(),
                RightTrigger: gameControllerGetAxis(controller, AxisTriggerRight) > TriggerDeadZone);
        }
        catch
        {
            return null;
        }
    }

    private GamepadGlyphStyle ResolveGlyphStyle()
    {
        if (gameControllerGetType == null || controller == 0)
        {
            return GamepadGlyphStyle.Xbox;
        }

        return gameControllerGetType(controller) is ControllerTypePs3 or ControllerTypePs4 or ControllerTypePs5
            ? GamepadGlyphStyle.PlayStation
            : GamepadGlyphStyle.Xbox;
    }

    private bool EnsureControllerOpened()
    {
        if (controller != 0)
        {
            return false;
        }

        int count = numJoysticks();

        for (int index = 0; index < count; index++)
        {
            if (isGameController(index) != SdlTrue)
            {
                continue;
            }

            try
            {
                nint handle = gameControllerOpen(index);

                if (handle != 0 && gameControllerGetAttached(handle) == SdlTrue)
                {
                    controller = handle;
                    attached = true;
                    return true;
                }

                if (handle != 0)
                {
                    gameControllerClose(handle);
                }
            }
            catch
            {
                // Try the next joystick index.
            }
        }

        return false;
    }

    private void CloseController()
    {
        if (controller != 0)
        {
            try
            {
                if (gameControllerClose != null)
                {
                    gameControllerClose(controller);
                }
            }
            catch
            {
                // Ignore errors during close.
            }

            controller = 0;
        }

        attached = false;
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        CloseController();

        if (subSystemInitialized)
        {
            subSystemInitialized = false;

            try
            {
                if (quitSubSystem != null)
                {
                    quitSubSystem(SdlInitGameController);
                }
            }
            catch
            {
                // Ignore errors during shutdown.
            }
        }

        if (libraryHandle != 0)
        {
            NativeLibrary.Free(libraryHandle);
            libraryHandle = 0;
        }
    }

    private static nint LoadSdlLibrary()
    {
        string[] candidates = GetNativeLibraryNames();

        foreach (string name in candidates)
        {
            if (NativeLibrary.TryLoad(name, typeof(SdlGamepadStateReader).Assembly, searchPath: null, out nint handle))
            {
                return handle;
            }
        }

        throw new DllNotFoundException($"Unable to load SDL2 native library (tried: {string.Join(", ", candidates)}).");
    }

    private static string[] GetNativeLibraryNames()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            return ["SDL2.dll"];
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return ["libSDL2-2.0.so", "libSDL2-2.0.so.0"];
        }

        return ["libSDL2-2.0.dylib", "libSDL2.dylib"];
    }
}
