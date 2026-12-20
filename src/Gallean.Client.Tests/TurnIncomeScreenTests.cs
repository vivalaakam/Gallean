using Gallean.Common;
using Gallean.Configuration;
using Gallean.Engine;
using Gallean.Engine.Tests;
using Gallean.Tests.Common;

namespace Gallean.Client.Tests;

public sealed class TurnIncomeScreenTests
{
    [Test]
    public async Task ShowsIncomeAtTurnStartTest()
    {
        WorldMap map = TestHelpers.SimpleMap(2, 1);
        WorldPlayer human = TestHelpers.SimplePlayer(new WorldPlayerId(1), WorldRace.Undead, map);

        (GameSession session, _) = new TestWorldEngineBuilder()
            .WithMap(map)
            .WithTurnInfo(new WorldTurnInfo(1, human.Id))
            .WithDefinition(TestHelpers.SimpleLord(human.LordId, human.Race, LordCategory.Warrior))
            .WithPlayer(human)
            .BuildSession();

        GameModel gameModel = new(session, TestGameTextProvider.Instance, NullLog.Instance, SynchronousTaskScheduler.Instance);
        GameViewModel gameViewModel = new TestGameViewModelBuilder().WithSettings(GameSettings.Default).Build();
        WorldScreenViewModel world = new(gameModel, gameViewModel, new RandomProvider(0));
        gameViewModel.ShowScreen(world);
        world.CompleteGameStart();

        WorldResourceSet before = gameModel.World.State.Players[human.Id].Resources;

        await gameModel.World.DispatchCommandAsync(new WorldEndTurnCommand());

        TurnIncomeScreenViewModel income = Assert.IsOfType<TurnIncomeScreenViewModel>(gameViewModel.TopScreen);
        WorldResourceSet gained = ResourceSetCalculator.Subtract(gameModel.World.State.Players[human.Id].Resources, before);

        Assert.That(income.TurnNumber, Is.EqualTo(gameModel.World.State.TurnInfo.TurnNumber));
        Assert.That(income.Income, Is.EqualTo(gained));
        Assert.That(income.Income.Gold, Is.GreaterThan(0));
        Assert.That(income.Text, Is.EqualTo("A new turn has begun. You receive:"));
        Assert.That(income.Resources!.Resources, Is.EqualTo(gained));

        income.Close();

        Assert.That(gameViewModel.TopScreen, Is.SameAs(world));
    }
}
