using System.Globalization;
using System.Text;
using Irregulars.Core.State;
using Irregulars.Core.Telemetry.Live;

namespace Irregulars.Core.Mayday;

/// <summary>SCORG's beacon types, with the same labels, emoji and embed colours as the SCORG bot.</summary>
public sealed record BeaconType(string Id, string Label, string Emoji, string Description, int Color)
{
    public static readonly IReadOnlyList<BeaconType> All = new[]
    {
        new BeaconType("combat", "COMBAT", "🔥", "Under attack, requesting backup", 15680580),
        new BeaconType("stranded", "STRANDED", "🛟", "Out of fuel/quantum, need pickup", 3900150),
        new BeaconType("medical", "MEDICAL", "⚕️", "Need rescue / med revive", 16020150),
        new BeaconType("cargo", "CARGO", "📦", "Hauling cargo, need escort", 16096779),
        new BeaconType("general", "GENERAL SOS", "📡", "General emergency assistance", 14427686)
    };

    public static BeaconType Get(string? id) =>
        All.FirstOrDefault(b => b.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) ?? All[^1];

    public string Display => $"{Emoji} {Label}";

    public override string ToString() => Display;
}

/// <summary>
/// Everything a responder needs, filled from live telemetry (5.0) with Game.log as fallback.
/// Every field is editable in the prompt before sending.
/// </summary>
public sealed class MaydayReport
{
    public string Type { get; set; } = "general";
    public string Handle { get; set; } = "";
    public string Location { get; set; } = "";
    public string? Jurisdiction { get; set; }
    public bool ArmisticeZone { get; set; }
    public string? Ship { get; set; }
    public string? Seat { get; set; }

    /// <summary>One-line condition summary, e.g. "Hull 22% · Shields F0 B12 L4 R0 · H₂ 40% · Health 64%".</summary>
    public string Condition { get; set; } = "";

    public string? Activity { get; set; }
    public string? Contract { get; set; }
    public int CrimeStat { get; set; }
    public string? Shard { get; set; }

    /// <summary>What tripped the prompt, or "Manual".</summary>
    public string Reason { get; set; } = "Manual";

    public string Message { get; set; } = "";
    public DateTimeOffset Time { get; set; } = DateTimeOffset.Now;

    public BeaconType Beacon => BeaconType.Get(Type);

    public static MaydayReport Build(GameState state, LiveSnapshot live, string type, string reason)
    {
        var r = new MaydayReport { Type = type, Reason = reason, Time = DateTimeOffset.Now };
        var p = live.IsLive ? live.Player : null;
        var s = live.IsLive ? live.Ship : null;

        r.Handle = p?.Handle ?? state.Handle ?? "";

        // Location: telemetry hierarchy (5.0) beats Game.log's last inventory location.
        if (p?.Location is { Hierarchy.Count: > 0 } loc)
        {
            r.Location = loc.Full;
            r.Jurisdiction = loc.Jurisdiction;
            r.ArmisticeZone = loc.ArmisticeZone;
        }
        else
        {
            // Not live: whichever location is newest (the last live one, or a later Game.log one).
            r.Location = state.LiveLocation is { } last ? last.Full
                : state.LocationCode is null ? "" : state.LocationDisplay;
        }
        if (s?.Quantum is { State: "Traveling" or "Aligning", Destination: { } dest })
            r.Location += (r.Location.Length > 0 ? " " : "") + $"(in quantum to {dest})";
        if (state.Coordinates is { } c && state.CoordinatesTime > DateTimeOffset.Now.AddMinutes(-10))
            r.Location += string.Create(CultureInfo.InvariantCulture, $" [x {c.X / 1000:0.0} y {c.Y / 1000:0.0} z {c.Z / 1000:0.0} km]");

        r.Ship = s is not null ? Telemetry.Names.ShipDisplayName(s.ClassName.Length > 0 ? s.ClassName : s.Name)
            : state.Vehicle?.DisplayName;
        r.Seat = p?.CrewRole is { Length: > 0 } role ? role : state.Vehicle is null ? null : state.Seat.ToString();
        r.Activity = p?.OperatorMode is { } mode and not "Inactive" ? mode
            : p?.Locomotion switch { "Eva" => "EVA", "OnFoot" => "On foot", _ => null };
        r.CrimeStat = p?.CrimeStat ?? 0;
        r.Shard = live.Game?.ShardName ?? live.Game?.ShardId ?? state.Shard;

        if (p?.TrackedContract is { } k)
            r.Contract = k.Title + (k.CurrentObjective is { } o ? $" — {o}" : "");

        r.Condition = DescribeCondition(p, s, state);
        r.Message = DefaultMessage(r.Beacon, reason);
        return r;
    }

    public static string DescribeCondition(PlayerVitals? p, ShipStatus? s, GameState state)
    {
        var parts = new List<string>();
        if (s is not null)
        {
            if (s.HullPct is { } hull) parts.Add($"Hull {hull:0}%");
            else if (state.Vehicle is { DestroyLevel: >= 1 } v) parts.Add(v.DestroyLevel >= 2 ? "Ship destroyed" : "Ship disabled");
            if (s.ShieldFaces.Count > 1)
                parts.Add("Shields " + string.Join(" ", s.ShieldFaces.Select(f => $"{f.Face[0]}{f.Pct:0}")));
            else if (s.ShieldPct is { } sh) parts.Add($"Shields {sh:0}%");
            if (s.HydrogenPct is { } h2) parts.Add($"H₂ {h2:0}%");
            if (s.QuantumFuelPct is { } qf) parts.Add($"QT fuel {qf:0}%");
            var alarms = s.Annunciators.Where(a => a.Value == Warning.Major).Select(a => a.Key).ToList();
            if (alarms.Count > 0) parts.Add("Alarms: " + string.Join(", ", alarms));
        }
        else if (state.Vehicle is { DestroyLevel: >= 1 } v)
        {
            parts.Add(v.DestroyLevel >= 2 ? $"{v.DisplayName} destroyed" : $"{v.DisplayName} disabled");
        }

        if (p is not null)
        {
            if (p.HealthPct is { } hp) parts.Add($"Health {hp:0}%");
            if (p.OxygenPct is { } o2 && o2 < 99) parts.Add($"O₂ {o2:0}%");
        }
        return string.Join(" · ", parts);
    }

    private static string DefaultMessage(BeaconType b, string reason) => reason == "Manual"
        ? b.Description
        : $"{b.Description} ({reason})";

    /// <summary>Location text for SCORG's location field: the local place first, kept short.</summary>
    public string ShortLocation
    {
        get
        {
            var l = Location;
            var bracket = l.IndexOf(" [", StringComparison.Ordinal);
            if (bracket > 0) l = l[..bracket];
            return l.Length > 100 ? l[..100] : l;
        }
    }

    /// <summary>Ready-to-paste SCORG bot command: /mayday type:… location:… message:…</summary>
    public string ScorgCommand()
    {
        var msg = new StringBuilder(Message);
        if (Ship is not null) msg.Append($" | {Ship}");
        if (Condition.Length > 0) msg.Append($" | {Condition}");
        var m = msg.ToString().Replace('\n', ' ');
        if (m.Length > 300) m = m[..300];
        return $"/mayday type:{Beacon.Id} location:{ShortLocation} message:{m}";
    }

    /// <summary>Plain-text version for clipboard/chat.</summary>
    public string PlainText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{Beacon.Display} MAYDAY from {Handle}");
        if (Location.Length > 0) sb.AppendLine($"📍 {Location}");
        if (Ship is not null) sb.AppendLine($"Ship: {Ship}" + (Seat is null ? "" : $" ({Seat})"));
        if (Condition.Length > 0) sb.AppendLine($"Status: {Condition}");
        if (Message.Length > 0) sb.AppendLine(Message);
        return sb.ToString().TrimEnd();
    }
}
