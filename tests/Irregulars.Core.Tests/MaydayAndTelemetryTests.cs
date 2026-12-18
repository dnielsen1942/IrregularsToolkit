using Irregulars.Core.Mayday;
using Irregulars.Core.Settings;
using Irregulars.Core.Telemetry.Live;
using Sc.Game.Telemetry.V1;

namespace Irregulars.Core.Tests;

public class MaydayAndTelemetryTests
{
    private static VehicleState Ship(float hull = 0.42f, params float[] faces)
    {
        var v = new VehicleState
        {
            Name = "ANVL_Hornet_F7C_Mk2_000000000123",
            ClassName = "ANVL_Hornet_F7C_Mk2",
            Manufacturer = "Anvil",
            Health = hull,
            Shields = new VehicleShields { Level = faces.Length == 0 ? 0.5f : faces.Average() },
            Flight = new VehicleFlight
            {
                State = new VehicleFlightState { IsLanded = false },
                Instruments = new VehicleFlightInstruments { Speed = 210, HydrogenFuel = 0.06f, QuantumFuel = 0.5f, Heading = 90 }
            },
            QuantumTravel = new VehicleQuantumTravel
            {
                State = QuantumTravelState.Traveling,
                Destination = new LocationName { Id = "Stanton1b", DisplayName = "Aberdeen" },
                EtaSeconds = 42
            }
        };
        v.Shields.Faces.AddRange(faces);
        return v;
    }

    private static ActorFrame Actor() => new()
    {
        Vitals = new ActorVitals { Health = new Gauge { Current = 18, Max = 100 }, Oxygen = new Gauge { Current = 0.9f, Max = 1 } },
        State = new ActorState
        {
            Locomotion = ActorLocomotionState.Seated,
            CrewRole = ActorCrewRole.Pilot,
            OperatorMode = ActorOperatorMode.Combat,
            PlayerName = "Some-Pilot",
            CrimeStat = 2,
            UecBalance = 1_250_000,
            Location = new ActorLocation
            {
                Hierarchy =
                {
                    new LocationName { Id = "Stanton", DisplayName = "Stanton" },
                    new LocationName { Id = "Stanton1", DisplayName = "Hurston" },
                    new LocationName { Id = "Stanton1b", DisplayName = "Aberdeen" }
                },
                Jurisdiction = new LocationName { Id = "HurDyn", DisplayName = "Hurston Dynamics" },
                ArmisticeZone = false
            }
        }
    };

    [Fact]
    public void Maps_hull_and_named_shield_faces()
    {
        var s = GameTelemetryClient.MapShip(Ship(0.42f, 0.1f, 0.9f, 0f, 0.5f));
        Assert.Equal(42, s.HullPct!.Value, 1);
        Assert.Equal(new[] { "Front", "Back", "Left", "Right" }, s.ShieldFaces.Select(f => f.Face));
        Assert.Equal(0, s.ShieldFaces[2].Pct, 1);
        Assert.Equal(6, s.HydrogenPct!.Value, 1);
        Assert.Equal("Traveling", s.Quantum!.State);
        Assert.Equal("Aberdeen", s.Quantum.Destination);
    }

    [Fact]
    public void Missing_hull_is_null_not_zero()
    {
        var v = Ship();
        v.ClearHealth();
        Assert.Null(GameTelemetryClient.MapShip(v).HullPct);
    }

    [Fact]
    public void Maps_location_jurisdiction_and_crime()
    {
        var p = GameTelemetryClient.MapActor(Actor(), null);
        Assert.Equal("Some-Pilot", p.Handle);
        Assert.Equal(18, p.HealthPct!.Value, 1);
        Assert.Equal("Hurston › Aberdeen", p.Location!.Display);
        Assert.Equal("Stanton › Hurston › Aberdeen", p.Location.Full);
        Assert.Equal("Hurston Dynamics", p.Location.Jurisdiction);
        Assert.Equal(2, p.CrimeStat);
        Assert.Equal("Combat", p.OperatorMode);
    }

    [Fact]
    public void Monitor_reads_metrics_and_ignores_fuel_when_landed()
    {
        var ship = GameTelemetryClient.MapShip(Ship(0.42f, 0.1f, 0.9f, 0f, 0.5f));
        var snap = new LiveSnapshot(LiveStatus.Live, DateTimeOffset.Now, GameTelemetryClient.MapActor(Actor(), null), ship, null);
        Assert.Equal(0, MaydayMonitor.Read(MaydayMetric.ShieldFaceLowest, snap)!.Value, 1);
        Assert.Equal(6, MaydayMonitor.Read(MaydayMetric.HydrogenFuel, snap)!.Value, 1);

        var landed = snap with { Ship = ship with { IsLanded = true } };
        Assert.Null(MaydayMonitor.Read(MaydayMetric.HydrogenFuel, landed));
    }

    private static MaydayReport Report() => new()
    {
        Type = "combat",
        Handle = "Some-Pilot",
        Location = "Stanton › Hurston › Aberdeen",
        Ship = "Hornet F7C Mk2",
        Condition = "Hull 22% · Shields F0 B12 L4 R0",
        Message = "Under attack, requesting backup (Ship hull 22%)",
        Reason = "Ship hull 22%",
        Time = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000)
    };

    [Fact]
    public void Builds_scorg_command()
    {
        var cmd = Report().ScorgCommand();
        Assert.StartsWith("/mayday type:combat location:Stanton › Hurston › Aberdeen message:", cmd);
        Assert.Contains("Hornet F7C Mk2", cmd);
    }

    [Fact]
    public void Discord_payload_matches_scorg_beacon_style()
    {
        var payload = DiscordMaydaySender.BuildPayload(Report(), new MaydaySettings { PingMode = "none" });
        var embed = payload["embeds"]![0]!;
        Assert.Equal("🔥 MAYDAY — COMBAT", (string)embed["title"]!);
        Assert.Equal(15680580, (int)embed["color"]!);
        Assert.Contains(embed["fields"]!.AsArray(), f => (string)f!["value"]! == "<t:1800000000:R>");
        Assert.Empty(payload["allowed_mentions"]!["parse"]!.AsArray()); // "none" never pings

        var role = DiscordMaydaySender.BuildPayload(Report(), new MaydaySettings { PingMode = "role", PingRoleId = "123456789012345678" });
        Assert.StartsWith("<@&123456789012345678>", (string)role["content"]!);
    }

    [Theory]
    [InlineData("https://discord.com/api/webhooks/1/abc", true)]
    [InlineData("https://discordapp.com/api/webhooks/1/abc", true)]
    [InlineData("http://discord.com/api/webhooks/1/abc", false)]
    [InlineData("https://evil.example.com/api/webhooks/1/abc", false)]
    [InlineData("", false)]
    public void Validates_webhook_urls(string url, bool ok) => Assert.Equal(ok, DiscordMaydaySender.IsValidWebhook(url));
}
