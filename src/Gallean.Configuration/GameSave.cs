using System.Text.Json.Serialization;
using Gallean.Engine.Contracts;

namespace Gallean.Configuration;

public sealed record GameSave(
    [property: JsonPropertyOrder(-1)] int FormatVersion,
    GameSaveMetadata Metadata,
    WorldState WorldState,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] SavedAgentKey[]? AgentKeys = null)
{
    public const int CurrentFormatVersion = 45;

    public static GameSave Create(GameSaveMetadata metadata, WorldState worldState, SavedAgentKey[]? agentKeys = null)
    {
        return new GameSave(CurrentFormatVersion, metadata, worldState, agentKeys);
    }
}
