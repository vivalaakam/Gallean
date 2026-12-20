namespace Gallean.Client;

internal sealed class HotseatTurnScreenViewModel : AbstractGameScreenViewModel
{
    public HotseatTurnScreenViewModel(
        GameModel gameModel,
        GameViewModel gameViewModel,
        WorldPlayerId playerId,
        string lordName,
        string raceName,
        AssetSpriteKey.LordFace portraitKey)
        : base(gameModel, gameViewModel)
    {
        PlayerId = playerId;
        LordName = lordName;
        RaceName = raceName;
        Title = TextSpans.FromText(lordName);
        RaceTitle = Tr("Lord of the {0}", raceName);
        PortraitKey = portraitKey;
    }

    public WorldPlayerId PlayerId { get; }
    public string LordName { get; }
    public string RaceName { get; }
    public TextSpans Title { get; }
    public string RaceTitle { get; }
    public AssetSpriteKey.LordFace PortraitKey { get; }

    public override AssetSoundKey OpenSound => new AssetSoundKey.InterfaceOpen { ModId = GameModel.ModId };
    public override bool CanContinue => true;

    protected override void OnSnapshotChanged(GameSnapshot current)
    {
    }

    protected override bool TryClose()
    {
        GameModel.SetViewPlayer(PlayerId);
        CloseSelf();

        return true;
    }
}
