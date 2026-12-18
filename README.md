# Irregulars Toolkit

A native Windows companion app for Star Citizen. It reads what the game tells it (Game.log,
screen text via OCR, `/showlocation` coordinates) and combines that with community data (UEX,
Star Citizen Wiki) for personal, flight, combat, mining, salvage, hauling, trading and journal tools.

## Running it

Requires the .NET 10 SDK (Windows).

```powershell
dotnet run --project src/Irregulars.App
```

Run the tests:

```powershell
dotnet test
```

Build a standalone folder to share (no .NET install needed on the other PC):

```powershell
dotnet publish src/Irregulars.App -c Release -r win-x64 --self-contained -o publish
```

## Where the data comes from

| Source | What it gives | Notes |
|---|---|---|
| **Game telemetry (5.0)** | Hull, shield faces, fuel, speed, altitude, quantum travel, master mode, warnings, power; your health, oxygen, location, jurisdiction, armistice, seat, activity, CrimeStat, wallet, tracked contract | CIG's official local stream (`127.0.0.1:2942`). Turn on in game: *Options › Comms, FOIP, VR & Head Tracking › Game Telemetry = Yes*, and paste the passphrase into **Settings › Live telemetry**. Read-only: the app never triggers game actions. Where it covers a value it wins over Game.log and OCR. |
| `Game.log` (LIVE folder) | Login, shard, location, ship entered/left, deaths & kills, vehicle damage, contracts & objectives, some purchases | Parsed by rules in `data/log_rules.json`. Rules marked `"verified": false` still need checking against a current log. |
| OCR (Windows built-in engine) | Anything on screen: mining scan panel, radar signal, salvage scan, terminal prices, HUD shield/hull/speed | You draw the boxes in **Settings → Screen reading** and give each a *purpose*. Run the game Borderless/Windowed. |
| Clipboard | Exact coordinates from `/showlocation` | Automatic. |
| UEX API | Commodity prices, terminals, ships (cargo, roles) | Cached on disk; works offline from the cache. |
| Star Citizen Wiki API | Ship performance and defence figures | Best effort; shown when available. |
| RSI website | Organization and enlisted date for your handle | Optional (Settings). |

Without live telemetry (game closed, telemetry off, or before 5.0), shield/hull, speed, fuel and
health only come from OCR of the HUD. The telemetry schema files and CIG's licence are in
`src/Irregulars.Core/Telemetry/Live/proto/`. Irregulars Toolkit is an unofficial fan tool, not
affiliated with Cloud Imperium Games, and must stay free to use under that licence.

## MAYDAY

The MAYDAY page watches your health, hull, shields and fuel (rules and thresholds are editable)
and pops a prompt over the game when one trips, filled in from telemetry: type, location,
jurisdiction, ship, seat, condition, activity, tracked contract, shard. **Nothing is sent until you
press Send.** There's also a manual MAYDAY button.

Delivery is a Discord webhook into the Irregulars MAYDAY channel, posting an embed in the same
layout as the SCORG bot's beacon (type, colour, caller, location, relative timestamp). A Discord
admin creates the webhook (*Channel settings › Integrations › Webhooks*) and you paste the URL
on the MAYDAY page. Optionally the matching SCORG command (`/mayday type:… location:… message:…`)
is copied to your clipboard, so pasting it in Discord also fires a real SCORG beacon.

Why not post straight to SCORG? SCORG has no public API or webhook for beacons, and Discord
doesn't let webhooks or other bots run slash commands. If SCORG's developer adds a token-based
beacon endpoint, `DiscordMaydaySender` is the one place to add it.

## Companion feed

**Settings › Companion feed** (off by default) shares the app's live data with a browser or
tablet on your home network. The PC keeps doing all the reading; devices only watch, need the
access code shown there, and are refused from outside the home network. The browser view and
Android app aren't built yet. The protocol they'll use is in [docs/companion-feed.md](docs/companion-feed.md).

The feed uses ASP.NET Core's built-in web server, so a published build needs the **ASP.NET Core
Runtime** (alongside the .NET Desktop Runtime), or a self-contained publish.

## Project layout

```
src/Irregulars.Core      Logic only, no UI. Unit-tested.
  Events/                TelemetryEvent + EventBus (everything flows through this)
  Telemetry/             Game.log locator, tailer, rule engine
  State/                 GameState (live picture of the player), ActiveShip, location names
  Missions/              Contract tracking, route planner
  Cargo/                 Cargo grids + loading planner
  Trading/               Price book, trade finder, terminal OCR parser
  Mining/                Signature classifier, scan parser
  External/              UEX client, ship catalog, terminal directory, HTTP cache
  Storage/               SQLite journal, ledger, observed prices
src/Irregulars.App       WPF desktop app
  Theme/                 Palette presets + all control styles (customisable)
  Modules/               Feature module framework
  Services/              OCR, screen capture, hotkeys, clipboard, region picker
  Features/<Name>/       One folder per feature page
  data/                  Editable JSON data files shipped with the app
tests/Irregulars.Core.Tests
```

## Adding a feature

1. Create `src/Irregulars.App/Features/MyThing/`.
2. Add a view model (subclass `FeatureViewModel`; ask for any service in its constructor).
3. Add a view (`MyThingView.xaml` UserControl).
4. Add the module class:

```csharp
public sealed class MyThingModule : FeatureModule<MyThingView, MyThingViewModel>
{
    public override string Id => "mything";          // never change once released
    public override string Title => "My Thing";
    public override string Code => "MT";             // nav badge
    public override string Description => "What it does.";
    public override int Order => 75;                 // nav position
}
```

That's it: it appears in the menu and gets an on/off switch in **Settings → Features**.

To react to telemetry, listen on the bus inside the view model:

```csharp
Listen(bus, e => e.Type == EventTypes.ActorDeath, e => { /* runs on UI thread */ });
```

To read a new HUD value, pick a purpose name (e.g. `mything.value`), draw a region with that
purpose in Settings, and listen for `EventTypes.OcrRead` where `e.Get("purpose") == "mything.value"`.

## Fixing things after a game patch

* **A log event stopped working**: copy a line from Game.log into **Settings → Game log → Log rule
  tester**, then edit the rule via **Settings → Data files → log_rules.json**. It reloads as you save.
  Add the line to `tests/Irregulars.Core.Tests/LogRuleTests.cs` so it stays fixed.
* **See what a whole session's log produces**: point the smoke test at any log from
  `StarCitizen\LIVE\logbackups` to see a count of every recognised event type:
  ```powershell
  $env:IRREGULARS_SAMPLE_LOG = "C:\Program Files\Roberts Space Industries\StarCitizen\LIVE\logbackups\<file>.log"
  dotnet test tests/Irregulars.Core.Tests --filter RealLogSmokeTest --logger "console;verbosity=detailed"
  ```
* **Rock signatures changed**: edit `mining_signatures.json`.
* **A ship's cargo grid is wrong or missing**: edit `cargo_grids.json`.

Edited data files live in `%APPDATA%\IrregularsToolkit\data` and override the bundled ones.

## Your data

Settings, the journal database, cached downloads and logs are in `%APPDATA%\IrregularsToolkit`.
