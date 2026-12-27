using System.Collections.Immutable;
using Gallean.Client.Protocol;
using Gallean.Engine;

namespace Gallean.Client;

/// <summary>
/// Buffers engine event text with its source so connected agents can read it
/// through the Logs command. World-level summaries report battle loot.
/// </summary>
internal sealed class GameEventLog : IDisposable
{
    private const int MaxEntries = 2000;
    private const int MaxText = 2000;

    private readonly object gate = new();
    private readonly List<Entry> entries = [];
    private readonly EventSubscription<EngineStep<WorldState, WorldEvent>> worldSubscription;
    private readonly IGameDefinitionProvider definitions;
    private readonly IGameTextProvider texts;
    private EventSubscription<EngineStep<BattleState, BattleEvent>>? battleSubscription;
    private List<string>? battleLoot;
    private ulong sequence;

    public GameEventLog(
        WorldModel world,
        IGameDefinitionProvider definitions,
        IGameTextProvider texts)
    {
        this.definitions = definitions;
        this.texts = texts;
        worldSubscription = new EventSubscription<EngineStep<WorldState, WorldEvent>>(world.Events, OnWorld);
    }

    public ulong LatestSequence
    {
        get
        {
            lock (gate)
            {
                return sequence;
            }
        }
    }

    public void WatchBattle(BattleModel battle)
    {
        lock (gate)
        {
            battleSubscription?.Dispose();
            battleSubscription = new EventSubscription<EngineStep<BattleState, BattleEvent>>(battle.Events, OnBattle);
        }
    }

    public void Dispose()
    {
        worldSubscription.Dispose();
        lock (gate)
        {
            battleSubscription?.Dispose();
            battleSubscription = null;
        }
    }

    public (List<LogLine> Lines, ulong Sequence) Since(ulong after)
    {
        lock (gate)
        {
            List<LogLine> lines = [];
            foreach (Entry entry in entries)
            {
                if (entry.Sequence > after)
                {
                    lines.Add(new LogLine
                    {
                        Sequence = entry.Sequence,
                        Text = entry.Text,
                        Source = entry.Source,
                    });
                }
            }

            return (lines, sequence);
        }
    }

    private void OnWorld(EngineStep<WorldState, WorldEvent> step)
    {
        Append(step.Event, LogSource.World);
        HandleWorldStep(step);
    }

    private void OnBattle(EngineStep<BattleState, BattleEvent> step)
    {
        Append(step.Event, LogSource.Battle);
    }

    private void HandleWorldStep(EngineStep<WorldState, WorldEvent> step)
    {
        string? summary = null;
        lock (gate)
        {
            switch (step.Event)
            {
                case WorldFortificationBattleEndingEvent or WorldStackBattleEndingEvent:
                    battleLoot = [];
                    break;
                case WorldRuinLootedEvent ev:
                    if (battleLoot is not null)
                    {
                        battleLoot.AddRange(LootParts(ev.Resources, ev.Item, []));
                    }
                    break;
                case WorldStackDestroyedEvent ev when ev.DestroyerPlayerId is not null:
                    if (battleLoot is not null &&
                        step.OldState.Stacks.TryGetValue(ev.StackId, out WorldStack? destroyed))
                    {
                        ImmutableArray<WorldItem> items =
                            [.. destroyed.Inventory.Items, .. destroyed.Equipment.Items.Values];
                        battleLoot.AddRange(LootParts(WorldResourceSet.Empty, null, items));
                    }
                    break;
                case WorldFortificationBattleEndedEvent or WorldStackBattleEndedEvent:
                    if (battleLoot is not null)
                    {
                        summary = battleLoot.Count == 0
                            ? "Battle loot: nothing found"
                            : $"Battle loot: found {string.Join(", ", battleLoot)}";
                        battleLoot = null;
                    }
                    break;
            }
        }

        if (summary is not null)
        {
            Append(summary, LogSource.World);
        }
    }

    private List<string> LootParts(
        WorldResourceSet resources,
        WorldItem? item,
        ImmutableArray<WorldItem> items)
    {
        List<string> parts = [];

        if (resources != WorldResourceSet.Empty)
        {
            foreach (ResourceSetItemViewModel resource in new ResourceSetViewModel(resources, ResourceSetProjection.All).Items)
            {
                if (resource.Value > 0)
                {
                    parts.Add($"{resource.Name} {resource.Value}");
                }
            }
        }

        if (item is not null)
        {
            parts.Add(ItemFormatter.FormatName(definitions, texts, item.DefinitionId, item.Charges));
        }

        foreach (ItemGroup group in ItemGroup.Build(items))
        {
            string name = ItemFormatter.FormatName(definitions, texts, group.DefinitionId, group.Charges);
            parts.Add(group.Items.Length > 1 ? $"{group.Items.Length} × {name}" : name);
        }

        return parts;
    }

    private void Append(object ev, LogSource source)
    {
        string? text = ev.ToString();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        Append(text, source);
    }

    private void Append(string text, LogSource source)
    {
        if (text.Length > MaxText)
        {
            text = text[..MaxText];
        }

        lock (gate)
        {
            ++sequence;
            entries.Add(new Entry(sequence, source, text));
            if (entries.Count > MaxEntries)
            {
                entries.RemoveRange(0, entries.Count - MaxEntries);
            }
        }
    }

    private sealed record Entry(ulong Sequence, LogSource Source, string Text);
}
