# Star Citizen telemetry schema

`sc/game/telemetry/v1/api.proto` and `types.proto` are **unmodified** copies of the official schema
from Cloud Imperium's Star Citizen SDK:

- Source: https://github.com/cig-oss/starcitizen-sdk (tag `sc-5.0.4`, path `crates/sc-telemetry-proto/proto/`)
- Docs: https://developers.robertsspaceindustries.com/sc/sdk/5.0.0/telemetry/
- Licence: `LICENSE-StarCitizen-SDK.txt` (Star Citizen Developer Terms and Licence)

Irregulars Toolkit is an **unofficial** community tool, not endorsed by Cloud Imperium or RSI.
Under that licence it must stay free (no fees, ads or paywalls), keep telemetry on the player's
device except where the player deliberately shares it (e.g. sending a MAYDAY), and never trigger
game actions automatically. The app only reads the TelemetryStream; it never calls TriggerGameAction.

To update for a new game patch: replace both .proto files with the ones from the matching
`sc-x.y.z` tag, rebuild, and fix any compile errors in `GameTelemetryClient.cs`.
