using Gallean.Client.Protocol;
using Grpc.Core;
using Grpc.Net.Client;

namespace Gallean.Client;

internal sealed class ExternalPlayerException(string message, Exception? inner = null) : Exception(message, inner);

internal sealed record ExternalSeat(Func<ExternalAct, string?, Task<int>> Decide);

internal sealed record ExternalUnit(
    string Id,
    string Definition,
    int Hp,
    int MaxHp,
    int Level,
    int? Line = null,
    int? Flank = null);

internal sealed record ExternalStack(
    string Id,
    int Owner,
    int X,
    int Y,
    int Movement,
    bool Own,
    IReadOnlyList<ExternalUnit> Units);

internal sealed record ExternalCity(
    string Id,
    string Name,
    int Owner,
    int X,
    int Y,
    int EntranceX,
    int EntranceY,
    bool Own,
    IReadOnlyList<ExternalUnit> Units);

internal sealed record ExternalBuilding(string Id, string Name, string Cost, bool Acquired);

internal sealed record ExternalRuin(string Id, string Name, int X, int Y);

internal sealed record ExternalLeaderUpgrade(
    string Stack,
    string Leader,
    int Level,
    int Pending,
    IReadOnlyList<ExternalLeaderUpgradeOption> Options);

internal sealed record ExternalLeaderUpgradeOption(
    string Upgrade,
    string Name,
    string Description,
    bool Recommended,
    bool Available,
    string Error);

internal sealed record ExternalHotseatTurn(int PlayerId, string LordName, string RaceName);

internal sealed record ExternalDialog(string Speaker, string Text);

internal sealed record ExternalTurnIncome(
    int Turn,
    int Gold,
    int DeathMana,
    int RuneMana,
    int LifeMana,
    int InfernalMana,
    int GroveMana);

internal sealed record ExternalMap(int Width, int Height, IReadOnlyList<string> Rows);

internal sealed record ExternalMapObject(
    string Id,
    string Kind,
    string Name,
    bool Own,
    int X,
    int Y,
    int EntranceX,
    int EntranceY);

internal sealed record ExternalBattleUnit(
    int Id,
    string Side,
    bool Own,
    int Line,
    int Flank,
    int Hp,
    int MaxHp,
    int Level,
    string Definition,
    string Attack);

internal abstract record ExternalCommand
{
    internal sealed record EndTurn : ExternalCommand;
    internal sealed record QuickSave : ExternalCommand;
    internal sealed record QuickLoad : ExternalCommand;

    internal sealed record MoveStack(string Stack, int X, int Y) : ExternalCommand;

    internal sealed record ExitStack(string Stack) : ExternalCommand;

    internal sealed record Defend(int Unit) : ExternalCommand;

    internal sealed record Wait(int Unit) : ExternalCommand;

    internal sealed record Skip(int Unit) : ExternalCommand;

    internal sealed record Retreat(int Unit) : ExternalCommand;

    internal sealed record AttackUnit(int Attacker, int Target) : ExternalCommand;

    internal sealed record AttackTile(int Attacker, string Side, int Line, int Flank) : ExternalCommand;

    internal sealed record Confirm : ExternalCommand;

    internal sealed record HealUnit(string Unit, string Group, string GroupId) : ExternalCommand;

    internal sealed record ResurrectUnit(string Unit, string Group, string GroupId) : ExternalCommand;

    internal sealed record Build(string Building, string Title, string Cost) : ExternalCommand;

    internal sealed record AttackStack(string Stack, string Target) : ExternalCommand;

    internal sealed record AttackRuin(string Stack, string Target) : ExternalCommand;

    internal sealed record LearnLeaderUpgrade(string Stack, string Upgrade, string Title) : ExternalCommand;

    internal sealed record PostponeLeaderUpgrade(string Stack) : ExternalCommand;

    internal sealed record OpenLeaderUpgrade(string Stack) : ExternalCommand;

    internal sealed record ContinueHotseatTurn : ExternalCommand;

    internal sealed record PickUpBag(string Stack, string Bag, int X, int Y) : ExternalCommand;

    internal sealed record VisitSite(string Stack, string Site, string Title, int X, int Y) : ExternalCommand;

    internal sealed record ResearchSpell(string Spell, string Title, string Description, string Cost) : ExternalCommand;

    internal sealed record CastSpell(
        string Spell,
        string Title,
        string Description,
        string Cost,
        int? X,
        int? Y,
        string Affects) : ExternalCommand;

    internal sealed record HireUnit(
        string City,
        string Unit,
        string Title,
        string Cost,
        int Line,
        int Flank) : ExternalCommand;

    internal sealed record SwapUnit(
        string Unit,
        string Title,
        string Group,
        string GroupId,
        int Line,
        int Flank) : ExternalCommand;

    internal sealed record TransferUnit(
        string Unit,
        string Title,
        string Source,
        string SourceId,
        string Target,
        string TargetId,
        int Line,
        int Flank) : ExternalCommand;

    internal sealed record HireMercenary(
        string Stack,
        string Site,
        string SiteTitle,
        string Unit,
        string Title,
        int Level,
        string Cost,
        int Line,
        int Flank) : ExternalCommand;

    internal sealed record HireLeader(
        string City,
        string Leader,
        string Title,
        string Description,
        string Cost) : ExternalCommand;

    internal sealed record UpgradeCity(
        string City,
        string Title,
        int Level,
        string Cost) : ExternalCommand;

    internal sealed record PlantRod(
        string Stack,
        int X,
        int Y,
        string Cost) : ExternalCommand;

    internal sealed record RemoveRod(
        string Stack,
        int X,
        int Y) : ExternalCommand;

    internal sealed record TransferItem(
        string Item,
        string Title,
        string Source,
        string SourceId,
        string Target,
        string TargetId) : ExternalCommand;

    internal sealed record TransferInventory(
        string Source,
        string SourceId,
        string Target,
        string TargetId) : ExternalCommand;
}

internal sealed record ExternalJournalEntry(int Turn, string Speaker, string Emote, string Text);

internal sealed record ExternalMapGoal(
    string Kind,
    string Id,
    string Name,
    int X,
    int Y,
    int Width,
    int Height);

internal sealed record ExternalAct(
    string Phase,
    int PlayerId,
    int Turn,
    int Gold,
    int DeathMana,
    int RuneMana,
    int LifeMana,
    int InfernalMana,
    int GroveMana,
    int? BattleUnit,
    IReadOnlyList<ExternalStack> Stacks,
    IReadOnlyList<ExternalCity> Cities,
    IReadOnlyList<ExternalBuilding> Buildings,
    IReadOnlyList<ExternalRuin> Ruins,
    ExternalMap? Map,
    IReadOnlyList<ExternalMapObject> Objects,
    ExternalLeaderUpgrade? LeaderUpgrade,
    ExternalHotseatTurn? HotseatTurn,
    string? Reward,
    ExternalDialog? Dialog,
    ExternalTurnIncome? Income,
    IReadOnlyList<ExternalBattleUnit> BattleUnits,
    IReadOnlyList<ExternalCommand> Commands,
    string? Objective = null,
    string JournalTitle = "",
    string JournalBriefing = "",
    IReadOnlyList<ExternalJournalEntry>? Journal = null,
    IReadOnlyList<ExternalMapGoal>? Goals = null);

internal static class ExternalActCodec
{
    internal const ushort Version = 17;

    public static ActRequest ToRequest(ExternalAct act) => new()
    {
        Snapshot = ExternalActProtobuf.ToProtocol(act),
    };

    public static int ReadDecision(ActResponse response)
    {
        if (response.Version != Version || !response.HasCommand || response.Command > ushort.MaxValue)
        {
            throw new ExternalPlayerException("The external AI returned an unreadable decision.");
        }

        return (int)response.Command;
    }

}

internal static class ExternalPlayerClient
{
    public static async Task<int> DecideAsync(Uri endpoint, ExternalAct act)
    {
        try
        {
            using GrpcChannel channel = GrpcChannel.ForAddress(endpoint);
            Agent.AgentClient client = new(channel);
            ActResponse response = await client.DecideAsync(ExternalActCodec.ToRequest(act),
                deadline: DateTime.UtcNow.AddMinutes(5));
            return ExternalActCodec.ReadDecision(response);
        }
        catch (RpcException ex)
        {
            throw new ExternalPlayerException($"The external AI did not answer: {ex.Status.Detail}", ex);
        }
    }
}
