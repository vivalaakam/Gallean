using System.Collections.Immutable;

namespace Gallean.Client;

internal closed partial record WorldEventAction
{
    public sealed record TurnIncome(
        ImmutableArray<AssetSoundKey> Sounds,
        WorldPosition? FocusPosition,
        int TurnNumber,
        WorldResourceSet Resources) : Screen(Sounds, FocusPosition);
}
