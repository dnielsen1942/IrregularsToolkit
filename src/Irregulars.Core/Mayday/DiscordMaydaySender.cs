using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Irregulars.Core.Settings;

namespace Irregulars.Core.Mayday;

/// <summary>
/// Posts a MAYDAY to the org's Discord channel through a channel webhook, laid out like the
/// SCORG bot's beacon embed (same type labels, emoji and colours, dynamic timestamps).
/// Only called after the player presses Send; nothing here runs on its own.
/// </summary>
public sealed class DiscordMaydaySender(HttpClient http)
{
    public static bool IsValidWebhook(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) &&
        u.Scheme == Uri.UriSchemeHttps &&
        (u.Host is "discord.com" or "discordapp.com" or "ptb.discord.com" or "canary.discord.com") &&
        u.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.Ordinal);

    public async Task<(bool Ok, string Message)> SendAsync(MaydayReport r, MaydaySettings settings, CancellationToken ct = default)
    {
        if (!IsValidWebhook(settings.WebhookUrl))
            return (false, "No valid Discord webhook set. Add the MAYDAY channel's webhook in MAYDAY > Delivery.");

        var payload = BuildPayload(r, settings);
        try
        {
            using var res = await http.PostAsJsonAsync(settings.WebhookUrl.Trim() + "?wait=true", payload, ct);
            if (res.IsSuccessStatusCode) return (true, "MAYDAY posted to Discord.");
            var body = await res.Content.ReadAsStringAsync(ct);
            return (false, $"Discord refused it ({(int)res.StatusCode}). {Trim(body, 200)}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (false, $"Could not reach Discord: {ex.Message}");
        }
    }

    internal static JsonObject BuildPayload(MaydayReport r, MaydaySettings s)
    {
        var b = r.Beacon;
        var unix = r.Time.ToUnixTimeSeconds();

        var fields = new JsonArray();
        void Field(string name, string? value, bool inline = true)
        {
            if (!string.IsNullOrWhiteSpace(value))
                fields.Add(new JsonObject { ["name"] = name, ["value"] = Trim(value, 1024), ["inline"] = inline });
        }

        Field("Caller", r.Handle);
        Field("Type", b.Display);
        Field("Fired", $"<t:{unix}:R>");
        Field("📍 Location", r.Location.Length > 0 ? r.Location : "Unknown", inline: false);
        if (r.Jurisdiction is not null || r.ArmisticeZone)
            Field("Jurisdiction", (r.Jurisdiction ?? "—") + (r.ArmisticeZone ? " · Armistice zone" : ""));
        Field("Ship", r.Ship is null ? null : r.Ship + (r.Seat is null ? "" : $" ({r.Seat})"));
        Field("Activity", r.Activity);
        Field("Status", r.Condition, inline: false);
        Field("Tracked contract", r.Contract, inline: false);
        if (r.CrimeStat > 0) Field("CrimeStat", r.CrimeStat.ToString());
        Field("Shard", r.Shard);

        var embed = new JsonObject
        {
            ["title"] = Trim($"{b.Emoji} MAYDAY — {b.Label}", 256),
            ["description"] = Trim((r.Message.Length > 0 ? r.Message : b.Description), 2000),
            ["color"] = b.Color,
            ["fields"] = fields,
            ["footer"] = new JsonObject { ["text"] = $"Sent from Irregulars Toolkit · trigger: {r.Reason}" },
            ["timestamp"] = r.Time.UtcDateTime.ToString("o")
        };

        var (content, allowed) = s.PingMode switch
        {
            "role" when ulong.TryParse(s.PingRoleId, out var role) =>
                ($"<@&{role}> MAYDAY from **{r.Handle}**", new JsonObject { ["roles"] = new JsonArray(role.ToString()) }),
            "none" => ($"MAYDAY from **{r.Handle}**", new JsonObject { ["parse"] = new JsonArray() }),
            _ => ($"@everyone MAYDAY from **{r.Handle}**", new JsonObject { ["parse"] = new JsonArray("everyone") })
        };

        return new JsonObject
        {
            ["username"] = Trim($"MAYDAY · {r.Handle}", 80),
            ["content"] = content,
            ["embeds"] = new JsonArray(embed),
            ["allowed_mentions"] = allowed
        };
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
