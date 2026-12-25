using System.Text;
using Gallean.Engine;

namespace Gallean.Client;

internal static class ExternalMapCodec
{
    internal const byte Fog = 0;
    internal const byte OwnUnit = 1;
    internal const byte EnemyUnit = 2;

    private const string Hex = "0123456789ABCDEF";

    private static readonly Dictionary<WorldLandmarkDefinitionId, byte> LandmarkCodes;

    static ExternalMapCodec()
    {
        LandmarkCodes = CreateLandmarkCodes();
    }

    internal static byte Encode(WorldState state, WorldPlan plan, WorldPlayer player, WorldPosition position)
    {
        if (plan.GetStackAt(position) is { } stack)
        {
            if (stack.OwnerId == player.Id)
            {
                return OwnUnit;
            }

            if (!stack.Concealed && Explored(player, position))
            {
                return EnemyUnit;
            }
        }

        if (!Explored(player, position))
        {
            return Fog;
        }

        if (plan.GetTombsAt(position).Length > 0)
        {
            return 94;
        }

        if (plan.GetRodAt(position) is { } rod)
        {
            return Owned(state.Players[rod.OwnerId].Race, 7);
        }

        if (plan.GetBagAt(position) is not null)
        {
            return 93;
        }

        if (plan.GetResourceNodeAt(position) is { } node)
        {
            return Resource(node.ResourceType);
        }

        if (plan.GetSiteAt(position) is { } site)
        {
            return Site(site);
        }

        if (plan.GetFortificationAt(position) is { } fortification)
        {
            return Fortification(state, fortification);
        }

        if (plan.GetLandmarkAt(position) is { } landmark &&
            LandmarkCodes.TryGetValue(landmark.DefinitionId, out byte landmarkCode))
        {
            return landmarkCode;
        }

        return Land(state.Map.GetCellAt(position));
    }

    internal static void AppendHex(StringBuilder builder, byte code)
    {
        builder.Append(Hex[code >> 4]);
        builder.Append(Hex[code & 0x0F]);
    }

    private static bool Explored(WorldPlayer player, WorldPosition position)
    {
        return player.FogOfWar.Get(position.X, position.Y);
    }

    private static byte Land(WorldMapCell cell)
    {
        int owner = cell.Terrain switch
        {
            WorldMapTerrain.Human => 1,
            WorldMapTerrain.Undead => 2,
            WorldMapTerrain.Heretic => 3,
            WorldMapTerrain.Dwarf => 4,
            WorldMapTerrain.Neutral => 5,
            WorldMapTerrain.Elf => 6,
            WorldMapTerrain.Water => 7,
            _ => 0
        };
        int cover = (int)cell.Feature;

        if (owner == 0 || cover is < 0 or > 3)
        {
            return Fog;
        }

        return (byte)((owner << 2) | cover);
    }

    private static byte Owned(WorldRace race, int kind)
    {
        return (byte)(32 + ((int)race << 3) + kind);
    }

    private static byte Fortification(WorldState state, WorldFortification fortification)
    {
        return fortification switch
        {
            WorldCity city => Owned(state.Players[city.OwnerId].Race, Math.Clamp(city.DefinitionId.Level, 1, 5) - 1),
            WorldCapital capital => Owned(
                state.Players[capital.OwnerId].Race,
                capital.CapturedById is null ? 5 : 6),
            WorldRuin ruin => ruin.LooterId is null ? (byte)80 : (byte)81,
            _ => Fog
        };
    }

    private static byte Site(WorldSite site)
    {
        return site switch
        {
            WorldMerchantSite => 82,
            WorldMageSite => 83,
            WorldMercenarySite => 84,
            WorldTrainerSite => 85,
            WorldMarketSite => 86,
            _ => Fog
        };
    }

    private static byte Resource(WorldResourceType type)
    {
        return type switch
        {
            WorldResourceType.Gold => 87,
            WorldResourceType.DeathMana => 88,
            WorldResourceType.RuneMana => 89,
            WorldResourceType.LifeMana => 90,
            WorldResourceType.InfernalMana => 91,
            WorldResourceType.GroveMana => 92,
            _ => Fog
        };
    }

    private static Dictionary<WorldLandmarkDefinitionId, byte> CreateLandmarkCodes()
    {
        Dictionary<WorldLandmarkDefinitionId, byte> codes = new(LandmarkIds.Length);

        for (int index = 0; index < LandmarkIds.Length; index++)
        {
            codes.Add(new WorldLandmarkDefinitionId(LandmarkIds[index]), (byte)(95 + index));
        }

        return codes;
    }

    private static readonly string[] LandmarkIds =
    [
        "g000mg0001", "g000mg0002", "g000mg0003", "g000mg0004",
        "g000mg0005", "g000mg0006", "g000mg0007", "g000mg0008",
        "g000mg0009", "g000mg0010", "g000mg0011", "g000mg0012",
        "g000mg0013", "g000mg0014", "g000mg0015", "g000mg0016",
        "g000mg0017", "g000mg0018", "g000mg0019", "g000mg0020",
        "g000mg0021", "g000mg0022", "g000mg0023", "g000mg0024",
        "g000mg0025", "g000mg0026", "g000mg0027", "g000mg0028",
        "g000mg0029", "g000mg0030", "g000mg0031", "g000mg0032",
        "g000mg0033", "g000mg0034", "g000mg0035", "g000mg0036",
        "g000mg0037", "g000mg0038", "g000mg0039", "g000mg0040",
        "g000mg0041", "g000mg0042", "g000mg0043", "g000mg0044",
        "g000mg0045", "g000mg0046", "g000mg0047", "g000mg0048",
        "g000mg0049", "g000mg0050", "g000mg0052", "g000mg0053",
        "g000mg0054", "g000mg0055", "g000mg0056", "g000mg0057",
        "g000mg0058", "g000mg0059", "g000mg0060", "g000mg0061",
        "g000mg0062", "g000mg0063", "g000mg0064", "g000mg0065",
        "g000mg0070", "g000mg0073", "g000mg0077", "g000mg0078",
        "g000mg0079", "g000mg0080", "g000mg0081", "g000mg0082",
        "g000mg0083", "g000mg0084", "g000mg0085", "g000mg0086",
        "g000mg0087", "g000mg0088", "g000mg0089", "g000mg0090",
        "g000mg0091", "g000mg0092", "g000mg0093", "g000mg0094",
        "g000mg0095", "g000mg0096", "g000mg0097", "g000mg0098",
        "g000mg0099", "g000mg0100", "g000mg0101", "g000mg0102",
        "g000mg0103", "g000mg0104", "g000mg0105", "g000mg0106",
        "g000mg0107", "g000mg0108", "g000mg0109", "g000mg0110",
        "g000mg0111", "g000mg0112", "g000mg0113", "g000mg0114",
        "g000mg0115", "g000mg0116", "g000mg0117", "g000mg0118",
        "g000mg0119", "g000mg0120", "g000mg0121", "g000mg0122",
        "g000mg0123", "g000mg0124", "g000mg0125", "g000mg0126",
        "g000mg0127", "g000mg0128", "g000mg0129", "g000mg0130",
        "g000mg0131", "g000mg0132", "g000mg0133", "g000mg0134",
        "g000mg0135", "g000mg0136", "g000mg0137", "g000mg0138",
        "g000mg0139", "g000mg0140", "g000mg0141", "g000mg0142",
        "g000mg0143", "g000mg0144", "g000mg0145", "g000mg0146",
        "g000mg0147", "g000mg0148", "g000mg0149", "g000mg0150",
        "g000mg0151", "g000mg8001", "g000mg8002", "g000mg8003",
        "g000mg8004", "g000mg8005", "g000mg8006", "g000mg8007",
        "g000mg8008", "g000mg8009", "g000mg8010", "g000mg8011",
        "g000mg8012", "g000mg8013", "g000mg8014", "g000mg8015",
    ];
}
