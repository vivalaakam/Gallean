namespace Gallean.Client;

internal sealed class TurnIncomeScreenViewModel : AbstractGameScreenViewModel
{
    public TurnIncomeScreenViewModel(
        GameModel gameModel,
        GameViewModel gameViewModel,
        int turnNumber,
        WorldResourceSet resources)
        : base(gameModel, gameViewModel)
    {
        Title = TrSpans("Turn {0}", turnNumber);
        TurnNumber = turnNumber;
        Income = resources;

        if (resources == WorldResourceSet.Empty)
        {
            Text = Tr("A new turn has begun.");
            Resources = null;
        }
        else
        {
            Text = Tr("A new turn has begun. You receive:");
            Resources = new ResourceSetViewModel(resources, ResourceSetProjection.All);
        }
    }

    public TextSpans Title { get; }
    public int TurnNumber { get; }
    public WorldResourceSet Income { get; }
    public string Text { get; }
    public ResourceSetViewModel? Resources { get; }

    internal ExternalTurnIncome FormatAgentIncome()
    {
        return new ExternalTurnIncome(
            TurnNumber,
            Income.Gold,
            Income.DeathMana,
            Income.RuneMana,
            Income.LifeMana,
            Income.InfernalMana,
            Income.GroveMana);
    }

    internal Task ExecuteExternalCommandAsync(ExternalCommand command)
    {
        if (command is ExternalCommand.Confirm && IsOpen)
        {
            Close();
        }

        return Task.CompletedTask;
    }

    public override bool CanContinue => true;

    protected override void OnSnapshotChanged(GameSnapshot current)
    {
    }

    protected override bool TryClose()
    {
        CloseSelf();

        return true;
    }
}
