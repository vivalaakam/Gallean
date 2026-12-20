namespace Gallean.Configuration;

public sealed record SavedAgentKey(string Id, string PublicKey, int[] Players)
{
    public override string ToString() => nameof(SavedAgentKey);
}
