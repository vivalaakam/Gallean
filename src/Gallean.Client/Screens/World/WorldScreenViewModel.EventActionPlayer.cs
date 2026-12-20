using System.ComponentModel;
using Gallean.Common;

namespace Gallean.Client;

internal sealed partial class WorldScreenViewModel
{
    private sealed class EventActionPlayer(WorldScreenViewModel parent) : IWorldEventActionVisitor<Empty>
    {
        private readonly HashSet<LootScreenViewModel> lootPrompts = [];
        private readonly HashSet<ScenarioEventPopupViewModel> dialogPrompts = [];
        private readonly HashSet<TurnIncomeScreenViewModel> incomePrompts = [];

        public WorldAnimationState? ActiveAnimation { get; private set; }
        public AbstractScreenViewModel? ActiveScreen { get; private set; }

        public void Stop()
        {
            ActiveAnimation = null;
            ActiveScreen = null;
        }

        Empty IWorldEventActionVisitor<Empty>.Visit(WorldEventAction.OneShot action)
        {
            return Empty.Value;
        }

        Empty IWorldEventActionVisitor<Empty>.Visit(WorldEventAction.AutoSave action)
        {
            parent.OnActionAutoSave(action);

            return Empty.Value;
        }

        Empty IWorldEventActionVisitor<Empty>.Visit(WorldEventAction.TurnStart action)
        {
            parent.OnActionTurnStart(action);

            return Empty.Value;
        }

        Empty IWorldEventActionVisitor<Empty>.Visit(WorldEventAction.FortificationExit action)
        {
            parent.OnActionFortificationExit(action);

            return Empty.Value;
        }

        Empty IWorldEventActionVisitor<Empty>.Visit(WorldEventAction.SiteEnter action)
        {
            parent.OnActionSiteEnter(action);

            return Empty.Value;
        }

        Empty IWorldEventActionVisitor<Empty>.Visit(WorldEventAction.Animation action)
        {
            ActiveAnimation = action.State;

            return Empty.Value;
        }

        Empty IWorldEventActionVisitor<Empty>.Visit(WorldEventAction.Battle action)
        {
            ActiveAnimation = new WorldAnimationState.StackBattle(action.Position);
            PlayBattleAsync(action.Position).FileAndForget();

            return Empty.Value;
        }

        public void PromptOpenLoot()
        {
            if (ActiveScreen is LootScreenViewModel loot && loot.IsOpen)
            {
                PromptLoot(loot);
            }
        }

        public void PromptOpenDialog()
        {
            if (ActiveScreen is ScenarioEventPopupViewModel dialog && dialog.IsOpen)
            {
                PromptDialog(dialog);
            }
        }

        public void PromptOpenIncome()
        {
            if (ActiveScreen is TurnIncomeScreenViewModel income && income.IsOpen)
            {
                PromptIncome(income);
            }
        }

        Empty IWorldEventActionVisitor<Empty>.Visit(WorldEventAction.Screen action)
        {
            AbstractScreenViewModel screen = CreateScreen(action);

            ActiveScreen = screen;
            parent.Game.OpenScreen(screen);

            if (screen is LootScreenViewModel loot)
            {
                PromptLoot(loot);
            }
            else if (screen is ScenarioEventPopupViewModel dialog)
            {
                PromptDialog(dialog);
            }
            else if (screen is TurnIncomeScreenViewModel income)
            {
                PromptIncome(income);
            }
            else if (screen is LeaderUpgradeViewModel upgrade && parent.GameModel.IsExternal(parent.Snapshot.ViewPlayerId))
            {
                parent.ResolveExternalLeaderUpgradeAsync(upgrade).FileAndForget();
            }
            else if (screen is HotseatTurnScreenViewModel hotseat && parent.GameModel.IsExternal(hotseat.PlayerId))
            {
                hotseat.Close();
            }
            else if (screen is ManagementScreenViewModel && parent.GameModel.IsExternal(parent.Snapshot.ViewPlayerId))
            {
                parent.Game.CloseScreen(screen);
            }

            return Empty.Value;
        }

        private void PromptLoot(LootScreenViewModel loot)
        {
            if (!parent.GameModel.IsExternal(parent.Snapshot.ViewPlayerId) || !lootPrompts.Add(loot))
            {
                return;
            }

            PromptLootAsync(loot).FileAndForget();
        }

        private void PromptIncome(TurnIncomeScreenViewModel income)
        {
            if (!parent.GameModel.IsExternal(parent.Snapshot.ViewPlayerId) || !incomePrompts.Add(income))
            {
                return;
            }

            PromptIncomeAsync(income).FileAndForget();
        }

        private async Task PromptIncomeAsync(TurnIncomeScreenViewModel income)
        {
            WorldPlayerId playerId = parent.Snapshot.ViewPlayerId;

            try
            {
                if (await parent.GameModel.ConfirmExternalIncomeAsync(playerId, income.FormatAgentIncome()) &&
                    income.IsOpen)
                {
                    income.Close();
                }
            }
            catch (ExternalPlayerException ex)
            {
                parent.GameModel.ReleaseExternal(playerId);
                parent.GameModel.Log.Error("External AI failed to confirm the turn income.", ex);
                parent.Game.ShowError(Tr("The external AI did not answer.\n{0}", ex.Message));
            }
        }

        private void PromptDialog(ScenarioEventPopupViewModel dialog)
        {
            if (!parent.GameModel.IsExternal(parent.Snapshot.ViewPlayerId) || !dialogPrompts.Add(dialog))
            {
                return;
            }

            PromptDialogAsync(dialog).FileAndForget();
        }

        private async Task PromptDialogAsync(ScenarioEventPopupViewModel dialog)
        {
            WorldPlayerId playerId = parent.Snapshot.ViewPlayerId;

            try
            {
                while (dialog.IsOpen && parent.GameModel.IsExternal(playerId))
                {
                    bool confirmed = await parent.GameModel.ConfirmExternalDialogAsync(playerId, dialog.FormatAgentDialog());

                    if (!confirmed)
                    {
                        break;
                    }

                    dialog.Close();
                }
            }
            catch (ExternalPlayerException ex)
            {
                parent.GameModel.ReleaseExternal(playerId);
                parent.GameModel.Log.Error("External AI failed to confirm the dialog.", ex);
                parent.Game.ShowError(Tr("The external AI did not answer.\n{0}", ex.Message));
            }
        }

        private async Task PromptLootAsync(LootScreenViewModel loot)
        {
            WorldPlayerId playerId = parent.Snapshot.ViewPlayerId;

            try
            {
                bool confirmed = await parent.GameModel.ConfirmExternalLootAsync(playerId, loot.FormatAgentReport());

                if (confirmed && loot.IsOpen)
                {
                    loot.Close();
                }
            }
            catch (ExternalPlayerException ex)
            {
                parent.GameModel.ReleaseExternal(playerId);
                parent.GameModel.Log.Error("External AI failed to confirm the treasure.", ex);
                parent.Game.ShowError(Tr("The external AI did not answer.\n{0}", ex.Message));
            }
        }

        private async Task PlayBattleAsync(WorldPosition position)
        {
            BattleScreenViewModel? screen = await parent.ShowBattleAsync();

            if (screen is not null)
            {
                ActiveAnimation = new WorldAnimationState.BattleStart(position);
                parent.RefreshRenderRequest();

                await WaitTransitionOutAsync();

                ActiveAnimation = new WorldAnimationState.BattleEnd(position);
                parent.RefreshRenderRequest();
            }

            async Task WaitTransitionOutAsync()
            {
                TaskCompletionSource completionSource = new();

                screen.PropertyChanged += OnTransitionChanged;
                try
                {
                    await completionSource.Task;
                }
                finally
                {
                    screen.PropertyChanged -= OnTransitionChanged;
                }

                return;

                void OnTransitionChanged(object? sender, PropertyChangedEventArgs e)
                {
                    if (screen.TransitionState is { Type: BattleTransitionType.Out })
                    {
                        completionSource.TrySetResult();
                    }
                }
            }
        }

        private AbstractScreenViewModel CreateScreen(WorldEventAction.Screen action)
        {
            return action switch
            {
                WorldEventAction.Loading => new LoadingScreenViewModel(Tr("Loading world…"), TimeSpan.Zero, TimeSpan.Zero),
                WorldEventAction.HotseatTurn hotseatTurn => new HotseatTurnScreenViewModel(
                    parent.GameModel,
                    parent.Game,
                    hotseatTurn.PlayerId,
                    hotseatTurn.LordName,
                    hotseatTurn.RaceName,
                    hotseatTurn.PortraitKey),
                WorldEventAction.ScenarioPopup popup => new ScenarioEventPopupViewModel(parent.GameModel, parent.Game, popup.Messages, parent.GameModel.ModId, parent.Game.Settings.VoiceOver),
                WorldEventAction.ObjectiveChange change => new ObjectiveChangeScreenViewModel(change.Objective, parent.GameModel.ModId),
                WorldEventAction.RuinLoot loot => LootScreenViewModel.CreateForRuin(parent.GameModel, parent.Game, loot.Resources, loot.Item),
                WorldEventAction.ItemsReceive items => LootScreenViewModel.CreateForItems(parent.GameModel, parent.Game, items.Items),
                WorldEventAction.SpellsReceive spells => LootScreenViewModel.CreateForSpells(parent.GameModel, parent.Game, spells.Spells),
                WorldEventAction.ResourcesCapture capture => LootScreenViewModel.CreateForCapturedResources(parent.GameModel, parent.Game, capture.Resources),
                WorldEventAction.TurnIncome income => new TurnIncomeScreenViewModel(parent.GameModel, parent.Game, income.TurnNumber, income.Resources),
                WorldEventAction.LeaderUpgrade upgrade => new LeaderUpgradeViewModel(parent.GameModel, parent.Game, upgrade.StackId),
                WorldEventAction.DiplomacyProposal diplomacy => new DiplomacyProposalViewModel(parent.GameModel, parent.Game, diplomacy.Proposal),
                WorldEventAction.ThiefAction thief => new ThiefActionScreenViewModel(parent.GameModel, parent.Game, thief.StackId, thief.TargetPosition),
                WorldEventAction.ThiefActionMineResult mine => ThiefActionResultScreenViewModel.CreateMineResult(mine.Type, mine.ActionName, mine.IsSuccess, parent.GameModel.ModId),
                WorldEventAction.ThiefActionTheirResult their => ThiefActionResultScreenViewModel.CreateTheirResult(their.Type, their.ActionName, their.Target, their.IsSuccess, their.TheirLordName, parent.GameModel.ModId),
                WorldEventAction.SpyDiscoveryMine mine => ThiefActionResultScreenViewModel.CreateMineSpyDiscovery(mine.ActionName, mine.TheirLordName, mine.TheirRaceName, parent.GameModel.ModId),
                WorldEventAction.SpyDiscoveryTheir their => ThiefActionResultScreenViewModel.CreateTheirSpyDiscovery(their.ActionName, their.TheirLordName, their.TheirRaceName, parent.GameModel.ModId)
            };
        }
    }
}
