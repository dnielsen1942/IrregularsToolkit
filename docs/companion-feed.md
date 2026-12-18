# Companion feed (schema 1)

A read-only feed that lets a browser or tablet on the home network show what Irregulars Toolkit
knows. The PC app stays the only thing that reads Star Citizen telemetry, Game.log and the screen;
companions only watch. Nothing in the feed can change state, send a MAYDAY or touch the game.

Server code: `src/Irregulars.Core/Feed/`. Settings UI: **Settings › Companion feed**.

## Turning it on

Off by default. When switched on, the PC listens on **IPv4 port 29450** (changeable) on all
adapters. Windows asks once whether to allow the app on networks; allow **Private** only.

## Who may connect

1. **Home network only.** Requests from addresses other than this PC, `10.0.0.0/8`,
   `172.16.0.0/12`, `192.168.0.0/16` and `169.254.0.0/16` are refused with `403`, code or not.
2. **Access code.** 16 characters shown in Settings, e.g. `7KQ2-MX9D-4RTB-ZP3N`. Case, spaces and
   dashes don't matter. Send it as `Authorization: Bearer <code>`, or for a browser WebSocket
   (which can't set headers) as `?access_token=<code>`. "New code" in Settings drops every device.
3. **Same origin for browsers.** A request carrying an `Origin` header that isn't this server is
   refused, so a web page from another site can't read the feed through a browser on the network.
   The future browser view is served from `/` on this server, so it passes. Native apps send no
   `Origin`.
4. **Throttle.** 10 wrong codes within a minute from one address gets `429` for a minute.

Limits: 8 live streams, 32 connections.

## Endpoints

| Method & path | Code | Returns |
|---|---|---|
| `GET /` | no | Reserved for the browser view (a placeholder page for now). |
| `GET /api/v1/hello` | no | `{ app, version, schema, auth, endpoints }`, for pairing and version checks. No game data. |
| `GET /api/v1/snapshot` | yes | The current [snapshot](#snapshot). |
| `GET /api/v1/events?limit=50` | yes | Up to 200 recent [events](#event), oldest first. |
| `GET /api/v1/stream` | yes | WebSocket; see below. |

A wrong or missing code gets `401` with `{ "error": "…" }`.

## Stream

Text frames, each a JSON envelope `{ "kind": "...", "data": { ... } }`:

- `snapshot`: sent on connect, then whenever anything changes (checked 4× a second), and at
  least every 10 seconds. Each one is complete; replace, don't merge.
- `event`: the last 20 events on connect, then each new one as it happens.

The server pings every 15 s. Anything the client sends is ignored. If a client falls more than 64
messages behind, the oldest queued messages are dropped. Reconnect with backoff if the socket
closes (feed turned off, PC asleep, code changed).

## Snapshot

JSON is camelCase; enums are camelCase strings. **Null fields are left out**, so treat a missing
field as unknown. Percentages are 0–100.

```jsonc
{
  "schema": 1,
  "app": "Irregulars Toolkit",
  "version": "0.1.0",
  "time": "2026-12-18T20:15:02.511-06:00",
  "sources": { "telemetry": "live", "lastFrame": "…", "gameRunning": true },
  // telemetry: off | waiting | connected | live | unauthorized
  "session": { "handle": "…", "shard": "…", "start": "…", "kills": 0, "deaths": 0, "vehicleKills": 0 },
  "player": {
    "location": "Hurston › Lorville",          // short form
    "locationFull": "Stanton › Hurston › Lorville",
    "jurisdiction": "Hurston Dynamics",
    "armistice": false,
    "coordinates": [x, y, z],                  // from /showlocation, if copied
    "seat": "OnFoot",                          // OnFoot | Pilot | Copilot | Turret | Mining | Salvage | Passenger …
    "activity": "Flight",                      // 5.0 operator mode
    "crimeStat": 0,
    "balance": 1250000,
    "health": 100, "oxygen": 100, "hunger": 80, "thirst": 75, "bodyTempC": 37,
    "quantumTarget": "…"
  },
  "ship": {                                    // left out when not in a ship
    "name": "Hornet F7C Mk II", "maker": "Anvil", "className": "ANVL_Hornet_F7C_Mk2",
    "state": "nominal",                        // nominal | disabled | destroyed
    "hull": 82, "shields": 64,
    "shieldFaces": [ { "face": "Front", "pct": 70 }, … ],
    "hydrogen": 55, "quantumFuel": 90,
    "speed": 212.4, "altitude": 3021, "heading": 87.5, "landed": false,
    "gear": "Retracted", "masterMode": "Nav",
    "quantum": { "state": "Traveling", "spoolPct": 100, "destination": "…", "etaSeconds": 41, "remainingKm": 1200 },
    "warnings": [ { "name": "Fuel", "level": "minor" } ],   // minor | major
    "poweredOff": [ "Weapons" ]
  },
  "contract": { "title": "…", "giver": "…", "objective": "…", "done": 1, "total": 3, "endsAt": "…" },
  "mayday": { "enabled": true, "autoPrompt": true, "cooldownSeconds": 0, "lastSent": "…" },
  "modules": [ "personal", "flight", "mayday", … ]   // pages switched on in the PC app
}
```

Without live telemetry (game closed, telemetry off), ship has only `name`, `maker`, `className` and
`state`, and the player vitals are missing.

## Event

```json
{ "time": "…", "type": "QuantumArrived", "category": "Location",
  "summary": "Arrived at Aberdeen", "fields": { "…": "…" } }
```

The same events the Journal shows, without the raw log line. Replayed history and screen-reading
noise are left out.

## Changing the format

Adding fields is fine at any time; clients must ignore fields they don't know. Renaming or removing
a field means bumping `FeedSnapshot.CurrentSchema` and the `/api/v1` path, and updating this file.

## Not built yet

- The browser view (to be served from `/`).
- The Android tablet app, paired by scanning a code shown in Settings that carries the address and
  access code. Settings already has the space reserved for both.
