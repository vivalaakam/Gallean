using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Gallean.Client.Protocol;
using Google.Protobuf;
using Grpc.Core;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace Gallean.Client.Tests;

internal sealed class TestAgentSigning
{
    private readonly Ed25519PrivateKeyParameters key = new(new SecureRandom());
    private string epoch = string.Empty;
    private ulong sequence;

    public string PublicKey => Convert.ToHexStringLower(key.GeneratePublicKey().GetEncoded());

    private string KeyId => Convert.ToHexStringLower(SHA256.HashData(Convert.FromHexString(PublicKey)).AsSpan(0, 16));

    public async Task ChallengeAsync(GameControl.GameControlClient client)
    {
        var result = await client.ChallengeAsync(new ChallengeRequest { KeyId = KeyId }, deadline: Deadline);
        epoch = result.Epoch;
        sequence = result.Sequence;
    }

    public async Task<JsonDocument> ToolAsync(GameControl.GameControlClient client, string tool, object arguments,
        bool signed = true, bool replay = false, bool tamper = false)
    {
        using JsonDocument json = JsonDocument.Parse(JsonSerializer.Serialize(arguments));
        JsonElement fields = json.RootElement;
        ControlArguments args = new();
        if (fields.TryGetProperty("public_key", out var publicKey)) args.PublicKey = publicKey.GetString();
        if (fields.TryGetProperty("session", out var session)) args.Session = session.GetString();
        if (fields.TryGetProperty("decision", out var decision)) args.Decision = decision.GetString();
        if (fields.TryGetProperty("nonce", out var nonce) && nonce.ValueKind != JsonValueKind.Null)
            args.Nonce = ulong.Parse(nonce.GetString()!, CultureInfo.InvariantCulture);
        if (fields.TryGetProperty("if_nonce", out var ifNonce))
            args.IfNonce = ulong.Parse(ifNonce.GetString()!, CultureInfo.InvariantCulture);
        if (fields.TryGetProperty("command", out var index)) args.Command = index.GetUInt32();
        if (fields.TryGetProperty("autoplay", out var autoplay)) args.Autoplay = autoplay.GetBoolean();
        if (fields.TryGetProperty("quick_actions", out var quickActions)) args.QuickActions = quickActions.GetBoolean();
        if (fields.TryGetProperty("unit", out var unit)) args.Unit = unit.GetString();
        if (fields.TryGetProperty("item", out var item)) args.Item = item.GetString();
        if (fields.TryGetProperty("stack", out var stack)) args.Stack = stack.GetString();
        if (fields.TryGetProperty("city", out var city)) args.City = city.GetString();
        if (fields.TryGetProperty("log_after", out var logAfter)) args.LogAfter = logAfter.GetUInt64();
        ControlCommand command = new()
        {
            Tool = tool switch
            {
                "connect" => ToolKind.Connect,
                "observe" => ToolKind.Observe,
                "inspect" => ToolKind.Inspect,
                "take_control" => ToolKind.TakeControl,
                "act" => ToolKind.Act,
                "release_control" => ToolKind.ReleaseControl,
                "logs" => ToolKind.Logs,
                _ => throw new ArgumentException("Unknown tool", nameof(tool)),
            },
            Arguments = args,
        };
        SignedCommand request = Sign(command, signed, replay, tamper);

        try
        {
            var result = await client.ExecuteAsync(request, deadline: Deadline);
            JsonFormatter formatter = new(new JsonFormatter.Settings(formatDefaultValues: true)
                .WithPreserveProtoFieldNames(true));
            JsonObject node = JsonNode.Parse(formatter.Format(result))!.AsObject();
            node["status"] = result.Status.ToString().ToLowerInvariant() switch
            {
                "connectionrequired" => "connection_required",
                "playerapprovalrequired" => "player_approval_required",
                var value => value,
            };
            if (node["snapshot"]?["commands"] is JsonArray commands)
            {
                foreach (JsonNode? entry in commands)
                {
                    string kind = entry!["kind"]!.GetValue<string>();
                    entry["name"] = kind["COMMAND_KIND_".Length..].ToLowerInvariant();
                }
            }
            return JsonDocument.Parse(new JsonObject { ["result"] = node }.ToJsonString());
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.InvalidArgument)
        {
            return JsonDocument.Parse(JsonSerializer.Serialize(new { error = new { message = ex.Status.Detail } }));
        }
    }

    public AsyncServerStreamingCall<GameChange> Watch(GameControl.GameControlClient client) =>
        client.Watch(Sign(new ControlCommand { Tool = ToolKind.Observe }), deadline: DateTime.UtcNow.AddSeconds(15));

    private SignedCommand Sign(ControlCommand command, bool signed = true, bool replay = false, bool tamper = false)
    {
        SignedCommand request = new() { Command = command };
        if (signed)
        {
            request.KeyId = KeyId;
            request.Sequence = replay ? sequence : ++sequence;
            string number = request.Sequence.ToString(CultureInfo.InvariantCulture);
            byte[] message = [.. Encoding.UTF8.GetBytes($"{epoch}\n{number}\n"), .. command.ToByteArray()];
            Ed25519Signer signer = new();
            signer.Init(true, key);
            signer.BlockUpdate(message, 0, message.Length);
            byte[] signature = signer.GenerateSignature();
            if (tamper)
            {
                signature[0] ^= 1;
            }
            request.Signature = ByteString.CopyFrom(signature);
        }

        return request;
    }

    private static DateTime Deadline => DateTime.UtcNow.AddSeconds(5);
}
