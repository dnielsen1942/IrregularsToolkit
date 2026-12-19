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
| UEX API (official, v2.0) | Commodity prices, terminals, ships (cargo, roles) | Read endpoints of `api.uexcorp.space/2.0`, no scraping. An optional UEX token goes in Settings. Updated at launch; saved on disk and used offline. |
| Star Citizen Wiki API | Ship performance and defence figures; mining laser heads, modules and gadgets | Best effort for ships, fetched per ship when shown. Mining equipment is updated at launch; the game version it reflects is shown on the Mining › Loadout tab. |
| RSI website | Organization and enlisted date for your handle | Optional (Settings). |

Without live telemetry (game closed, telemetry off, or before 5.0), shield/hull, speed, fuel and
health only come from OCR of the HUD. The telemetry schema files and CIG's licence are in
`src/Irregulars.Core/Telemetry/Live/proto/`. Irregulars Toolkit is an unofficial fan tool, not
affiliated with Cloud Imperium Games, and must stay free to use under that licence.

### Updating outside data

UEX and wiki data are fetched fresh every time the app starts (turn that off in **Settings › Data
sources** to reuse recent saved copies instead). **Update data** in the status bar fetches
everything again; **Settings › Data sources** shows each source's last update, any problem, and an
Update button per source. Without a connection the last saved copy is used and marked as offline.

**Swapping a source.** Each kind of outside data is an `IExternalDataSource`
(`src/Irregulars.Core/External/ExternalData.cs`), registered in `App.xaml.cs`. To take, say, ship
specs from a different site: write a class that fetches and reads that site's format, wrap it in an
`IExternalDataSource`, and register it in place of `WikiShipSpecsSource`. The refresher, the Data
sources tab and the Update buttons pick it up without other changes. Check the new site's terms of
use first.

**Where Trading gets prices:** UEX (all terminals, refreshed every 15 minutes) *and* prices you read
off an in-game commodity terminal (Trading › Capture, or its keybind, using the `trading.terminal`
screen region). You check the captured prices before saving; saved ones replace UEX's for that
terminal for 3 hours and feed the trade finder. Game.log buy/sell lines go in the Journal but don't
change prices, and 5.0 telemetry has no price data.

## Mining loadouts and break calculator

**Mining › Loadout** builds named loadouts: ship (sets how many lasers and their size), a laser head
per hardpoint, modules in the head's slots (active modules count only when ticked *Engaged*), and a
gadget. Heads, modules and gadgets come from the Star Citizen Wiki; ships, hardpoints and any
per-item correction are in `mining_equipment.json`.

With 5.0 telemetry, sitting in a mining seat reads the fitted laser heads (the telemetry lists the
seat's weapons by name). A saved loadout with the same ship and lasers is selected automatically;
otherwise the page offers to save it as a new loadout or put the lasers into the one in use.
Modules and gadgets aren't in the telemetry, so add those by hand. Not yet confirmed in the live game.

**Mining › Scan & break** fills the rock's mass, resistance and instability from each scan (or type
them) and says whether the active loadout can break it, using the community model from mort13's
Breakability Chart (MIT): *power needed = mass × 0.2 ÷ (1 − effective resistance)*, where every
head, module and the gadget multiply resistance, and laser power adds up. When it can't, it says
whether your active modules or a gadget would do it.

Two things to check once 5.0 is live:

* **Laser power figure.** The wiki's game data and the item description disagree (e.g. Helix I
  3,900 vs 3,150 MW). Game data is used; set `"powerSource": "description"` in
  `mining_equipment.json` to switch, or correct one item under `overrides`.
* **The 0.2 constant** (`massCoefficient`) comes from community testing on earlier patches.

## Hauling contracts

Contracts come from Game.log. The game doesn't always log a contract's objective text (e.g. a second
contract accepted straight after the first), but it does log a marker for every pick-up and drop-off,
so every accepted hauling contract appears on the page, and one with no cargo details says so. Ways
to fill it in:

* **Track it in the mobiGlas** (5.0 telemetry): the tracked contract's current objective is read
  like a logged one.
* **Rescan contracts** reads Game.log and the last two days of log backups again. Contracts are
  matched by mission id, so nothing is doubled and removed or finished ones stay that way.
* **Add cargo** on the contract's row, or **Add contract by hand** for one the log never had.

All active contracts are planned as one route; when one completes, the page says so and names the
next stop. Objective ids keep identical-looking drop-offs ("32 SCU to Pyro System" twice) separate.

## Refinery

**Refinery** tracks refinery jobs. Telemetry doesn't include them, so *Read work order* reads a
`refinery.jobs` screen region drawn around the work order on the refinery terminal (ores and SCU,
method, cost, time left), and you check it before tracking it. Jobs can also be typed in. Each
job stores its finish time, so countdowns are right after closing the app. When one finishes the
app plays a sound, flashes its taskbar button and writes it to the Journal (once per job).

## OCR keybinds

**Settings › OCR keybinds** gives each screen-reading feature a key that reads all of its regions,
even while the game has focus. Features that already have a trigger (a region with its own hotkey
or an auto-read interval) don't need one, so they show that instead. Clashes between keys are
reported in the Status column.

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
  Mining/                Signature classifier, scan parser, equipment catalog, break calculator
  Refinery/              Refinery jobs (saved with finish times) and work-order OCR parser
  External/              UEX client, ship catalog, terminal directory, HTTP cache, data sources + refresher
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
* **See what a whole session's log produces** (events, then the contracts the Hauling page would
  show): point the smoke test at any log from
  `StarCitizen\LIVE\logbackups` to see a count of every recognised event type:
  ```powershell
  $env:IRREGULARS_SAMPLE_LOG = "C:\Program Files\Roberts Space Industries\StarCitizen\LIVE\logbackups\<file>.log"
  dotnet test tests/Irregulars.Core.Tests --filter RealLogSmokeTest --logger "console;verbosity=detailed"
  ```
* **Rock signatures changed**: edit `mining_signatures.json`.
* **Mining equipment looks wrong**: check what the planner gets from the wiki:
  ```powershell
  $env:IRREGULARS_LIVE_MINING = "1"
  dotnet test tests/Irregulars.Core.Tests --filter LiveMiningDataSmokeTest --logger "console;verbosity=detailed"
  ```
  Then correct items under `overrides` in `mining_equipment.json`.
* **A ship's cargo grid is wrong or missing**: edit `cargo_grids.json`.

Edited data files live in `%APPDATA%\IrregularsToolkit\data` and override the bundled ones.

## Your data

Settings (including mining loadouts and OCR keybinds), refinery jobs (`refinery_jobs.json`), the
journal database, cached downloads and logs are in `%APPDATA%\IrregularsToolkit`.
