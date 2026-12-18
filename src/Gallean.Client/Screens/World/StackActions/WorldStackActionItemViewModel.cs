namespace Gallean.Client;

internal sealed record WorldStackActionItemViewModel(
    string Label,
    IconMoniker Icon,
    string Hotkey,
    bool IsAvailable,
    bool IsHighlighted,
    WorldStackAction Action,
    GamepadButton GamepadChord = GamepadButton.None,
    GamepadButton GamepadButton = GamepadButton.None);
