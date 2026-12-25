using Gallean.Client.Protocol;
using Google.Protobuf;
using NUnit.Framework;

namespace Gallean.Client.Tests;

public sealed class ProtobufProtocolTests
{
    [Test]
    public void SignedCommandEncodingMatchesRustAndPreservesFullNonceAndCommandZero()
    {
        ControlCommand command = new()
        {
            Tool = ToolKind.Act,
            Arguments = new ControlArguments { Nonce = ulong.MaxValue, Command = 0 },
        };

        // Shared conformance vector with the Rust protobuf tests.
        byte[] expected = Convert.FromHexString("0805120D20FFFFFFFFFFFFFFFFFF013000");
        Assert.That(command.ToByteArray(), Is.EqualTo(expected));
        ControlCommand decoded = ControlCommand.Parser.ParseFrom(expected);
        Assert.That(decoded.Arguments.Nonce, Is.EqualTo(ulong.MaxValue));
        Assert.That(decoded.Arguments.HasCommand, Is.True);
        Assert.That(decoded.Arguments.Command, Is.Zero);
        Assert.That(decoded.Arguments.HasIfNonce, Is.False);
        Assert.That(decoded.Tool, Is.EqualTo(ToolKind.Act));
    }

    [Test]
    public void CastSpellPreservesAbsentTargetAndCoordinatesAtZero()
    {
        Command targeted = ExternalActProtobuf.ToProtocol(
            new ExternalCommand.CastSpell("fog", "Туман", "Земля", "0 gold", 0, 0, "own stack"), 0);
        Command untargeted = ExternalActProtobuf.ToProtocol(
            new ExternalCommand.CastSpell("mist", "Mist", "", "0 gold", null, null, ""), 1);

        targeted = Command.Parser.ParseFrom(targeted.ToByteArray());
        untargeted = Command.Parser.ParseFrom(untargeted.ToByteArray());

        Assert.That(targeted.Kind, Is.EqualTo(CommandKind.CastSpell));
        Assert.That(targeted.ParametersCase, Is.EqualTo(Command.ParametersOneofCase.CastSpell));
        Assert.That(targeted.CastSpell.Title, Is.EqualTo("Туман"));
        Assert.That(targeted.CastSpell.HasX && targeted.CastSpell.HasY, Is.True);
        Assert.That(targeted.CastSpell.X, Is.Zero);
        Assert.That(targeted.CastSpell.Y, Is.Zero);
        Assert.That(untargeted.CastSpell.HasX || untargeted.CastSpell.HasY, Is.False);
    }

    [Test]
    public void TransferUnitPreservesBothGroupKindsAndFormation()
    {
        Command command = ExternalActProtobuf.ToProtocol(
            new ExternalCommand.TransferUnit("unit", "Unit", "city", "capital", "stack", "army", 1, 2), 7);
        Command decoded = Command.Parser.ParseFrom(command.ToByteArray());

        Assert.That(decoded.Index, Is.EqualTo(7));
        Assert.That(decoded.Kind, Is.EqualTo(CommandKind.TransferUnit));
        Assert.That(decoded.TransferUnit.Source, Is.EqualTo(new UnitGroup { Kind = UnitGroupKind.City, Id = "capital" }));
        Assert.That(decoded.TransferUnit.Target, Is.EqualTo(new UnitGroup { Kind = UnitGroupKind.Stack, Id = "army" }));
        Assert.That(decoded.TransferUnit.Line, Is.EqualTo(1));
        Assert.That(decoded.TransferUnit.Flank, Is.EqualTo(2));
    }
}
