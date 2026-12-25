<p align="center">
  <a href="https://gallean.org"><img src="https://gallean.org/logo.webp" alt="Gallean" width="160" /></a>
</p>

<p align="center">
  A cross-platform open source Disciples 2 remake.<br />
  <a href="https://gallean.org">Website</a> ·
  <a href="https://gallean.org/blog/remaking-disciples-2-gallean">Remaking Disciples 2</a> ·
  <a href="https://gallean.org/roadmap">Roadmap</a> ·
  <a href="https://github.com/GalleanDev/Gallean/releases/latest">Download</a>
</p>

Gallean is a full remake of Disciples II: Rise of the Elves and Gallean's Return, with every campaign and scenario, the original rules, hotseat multiplayer, and visuals rebuilt for 4K with dynamic lighting. Campaign dialogues are fully voiced, and the Dzieje Nevendaar and MNS mods are supported. It is localized into eight languages, which you can switch in the middle of a game.

<p align="center">
  <a href="https://gallean.org/media/brand/gallean-path-plan.webp"><img src="https://gallean.org/media/brand/gallean-path-plan-1920px.webp" alt="Overworld" width="49%" /></a>
  <a href="https://gallean.org/media/brand/gallean-battle-fog.webp"><img src="https://gallean.org/media/brand/gallean-battle-fog-1920px.webp" alt="Battle" width="49%" /></a>
  <br />
  <a href="https://gallean.org/media/brand/gallean-city.webp"><img src="https://gallean.org/media/brand/gallean-city-1920px.webp" alt="City" width="49%" /></a>
  <a href="https://gallean.org/media/brand/gallean-buildings.webp"><img src="https://gallean.org/media/brand/gallean-buildings-1920px.webp" alt="Buildings" width="49%" /></a>
</p>

## Localization

Gallean is fully localized into eight languages, which you can switch in the middle of a game. The game starts in your system language.

| | Language | Status |
| --- | --- | --- |
| 🇬🇧 | English | ✅ Supported |
| 🇨🇿 | Czech | ✅ Supported |
| 🇫🇷 | French | ✅ Supported |
| 🇩🇪 | German | ✅ Supported |
| 🇮🇹 | Italian | ✅ Supported |
| 🇵🇱 | Polish | ✅ Supported |
| 🇷🇺 | Russian | ✅ Supported |
| 🇪🇸 | Spanish | ✅ Supported |

Campaign dialogues are fully voiced.

## Mods

Gallean runs the Dzieje Nevendaar and MNS mods, with their new units, items, rules and campaigns. You can pick a mod when you start a new game.

> [!NOTE]
> Contact me if you would like to have your mod included in Gallean.

## System requirements

- **Operating system:** Windows 10 or newer (x64), Linux (x64), macOS (64-bit Apple Silicon or Intel)
- **Processor:** Any 64-bit dual-core
- **Memory:** 4 GB RAM
- **Graphics:** 1 GB, DirectX 10 or OpenGL 3.0. Integrated graphics work.

## Save games

| Platform | Location |
| --- | --- |
| Windows | `%LOCALAPPDATA%\Gallean\Saves` |
| Linux | `~/.local/share/Gallean/Saves` |
| macOS | `~/Library/Application Support/Gallean/Saves` |

## Building

You will need the .NET SDK 11. See [`global.json`](global.json).

```bash
dotnet build
```

Run the client for your platform:

```bash
dotnet run --project src/Gallean.Client.Windows
dotnet run --project src/Gallean.Client.Linux
dotnet run --project src/Gallean.Client.MacOS
```

## Tests

```bash
dotnet test
```

Screenshot tests are explicit and need the game assets:

```bash
dotnet test --filter TestCategory=Visual
```

## Publishing

Each client publishes as a Native AOT build for its own platform, so you need the [Native AOT prerequisites](https://learn.microsoft.com/dotnet/core/deploying/native-aot/#prerequisites) installed. On macOS, install Xcode or its Command Line Tools (`xcode-select --install`).

```bash
dotnet publish
```

The release will be in `dist/` at the root, for example `dist/Gallean-0.8.0-linux-x64.zip`.

## Assets

The game needs a `.galleanpack` with assets. [Packer](tools/Packer) can build one from your own copy of the original game and can enhance it with the 4K asset pipeline.

---

<sub>Gallean is an independent fan project, unaffiliated with Strategy First. Disciples is a trademark of its respective owners.</sub>

## Local game control

The desktop client serves gRPC over HTTP/2 at `http://127.0.0.1:7421`.
The shared [protobuf schema](protocol/gallean.proto) defines `GameControl` for
agents connecting to the game and `Agent` for direct decisions and event notifications.

- The agent uses Ed25519. Pass `--key HEX` or set `GALLEAN_AGENT_KEY` to use a
  32-byte seed. The agent generates and saves a key in `~/.gallean-agent/` by default.
- Call `GameControl.Challenge` with the first 16 bytes of SHA-256 of the
  public key in lowercase hex. For each `GameControl.Execute` call, sign the
  epoch, a newline, the increasing decimal sequence, another newline, and
  the generated protobuf encoding of `ControlCommand`. Both implementations
  encode fields in field-number order and omit default values. Put the typed
  command in `SignedCommand.command`, alongside the key ID, sequence and raw signature.
- Set `ControlCommand.tool` to `TOOL_KIND_CONNECT` with the hex public key
  in `arguments.public_key` to request approval.
  Compare the displayed pairing phrase before approving the agent. In hotseat,
  each player approves separately. Saves retain approved public keys and their
  player permissions. A new scenario needs its own approval.
- Use `TOOL_KIND_OBSERVE` to read the visible state and legal commands,
  `TOOL_KIND_INSPECT` for visible unit and item cards, and `TOOL_KIND_ACT`
  to submit a command index with the observation's `nonce`. Results use
  `ControlStatus`, a typed `Snapshot`, and `CommandKind` with a `oneof` of
  command parameters. Nonces and command indexes use integer fields.
- Use `GameControl.Watch` with a signed `Observe` command to stream `GameChange`
  events. Each event lists the client commands whose results changed: `Observe`
  for the snapshot and pending decision, `Inspect` with the affected
  `unit`/`item`/`stack`/`city`, and `Logs` for new game log lines. Use
  `TOOL_KIND_LOGS` with `arguments.log_after` to read `LogLine` entries
  (`source` is `LOG_SOURCE_WORLD` or `LOG_SOURCE_BATTLE`) and the latest
  `log_sequence`; log entries are keyed by `play_id`. After a battle ends the
  world log gains a `Battle loot: found ...` or `Battle loot: nothing found`
  summary line.
- Use `TOOL_KIND_TAKE_CONTROL` with `arguments.autoplay = true` for exclusive control. Include the
  returned `session` in `TOOL_KIND_OBSERVE` to receive the next pending decision.
  Submit the `session` and the observation's `decision` with the command index.
  Use `TOOL_KIND_RELEASE_CONTROL` with the session to return control. An exclusive
  decision that goes unanswered for two minutes also returns control.

Build the agent with `protoc` installed and Gallean checked out as a sibling
directory, or point `GALLEAN_PROTOCOL_DIR` to Gallean's `protocol` directory.

In the sibling `gallean-agent` directory, run `cargo run` for suggestions in the
log or `cargo run -- tui` to select and send individual commands with Enter.
The Situation panel lists resources, acquired buildings, visible cities with
your garrisons, unexplored ruins, and stacks with their units. The Commands list includes healing
and resurrecting units in your cities when a healing building is constructed,
constructing available buildings, and attacking visible enemy stacks and
unexplored ruins. The pairing code appears on the terminal error stream or at the top of the TUI.
You can switch between the game window and the TUI at any point. Run
`cargo run -- --autoplay` for automatic play or `cargo run -- tui --autoplay`
for exclusive control from the terminal UI. To start the TUI with an existing key,
run `cargo run -- tui --key HEX`. Run `cargo run -- --help`
or `cargo run -- tui --help` for the available options.
