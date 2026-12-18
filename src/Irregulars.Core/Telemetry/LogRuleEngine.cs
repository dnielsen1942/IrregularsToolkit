using System.Globalization;
using System.Text.RegularExpressions;
using Irregulars.Core.Events;

namespace Irregulars.Core.Telemetry;

public sealed class LogRuleSet
{
    public int Version { get; set; } = 1;

    /// <summary>Regex with a named group "ts" for the line timestamp.</summary>
    public string TimestampPattern { get; set; } = @"^<(?<ts>\d{4}-\d{2}-\d{2}T[^>]+)>";

    public List<LogRule> Rules { get; set; } = new();
}

public sealed class LogRule
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public EventCategory Category { get; set; } = EventCategory.Other;

    /// <summary>Cheap substring pre-check before running the regex.</summary>
    public string? Contains { get; set; }

    /// <summary>Regex; named groups become event fields.</summary>
    public string Pattern { get; set; } = "";

    /// <summary>Template like "{victim} killed by {killer}".</summary>
    public string? Summary { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>False = pattern is a best guess that hasn't been confirmed against a real log.</summary>
    public bool Verified { get; set; } = true;

    /// <summary>If true, keep evaluating later rules after this one matches.</summary>
    public bool Continue { get; set; }

    public string? Notes { get; set; }
}

/// <summary>
/// Turns raw Game.log lines into <see cref="TelemetryEvent"/>s using rules from log_rules.json.
/// Rules are evaluated in file order; the first match wins unless it sets "continue".
/// </summary>
public sealed class LogRuleEngine
{
    private static readonly Regex SummaryToken = new(@"\{(\w+)\}", RegexOptions.Compiled);
    private Compiled[] _rules = Array.Empty<Compiled>();
    private Regex _timestamp = new(@"^<(?<ts>[^>]+)>", RegexOptions.Compiled);

    public int RuleCount => _rules.Length;

    public void Load(LogRuleSet set)
    {
        _timestamp = new Regex(set.TimestampPattern, RegexOptions.Compiled);
        var list = new List<Compiled>();
        foreach (var r in set.Rules.Where(r => r.Enabled && !string.IsNullOrWhiteSpace(r.Pattern)))
        {
            try
            {
                list.Add(new Compiled(r, new Regex(r.Pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant)));
            }
            catch (ArgumentException ex)
            {
                Infrastructure.Log.Warn($"Log rule '{r.Id}' has an invalid regex and was skipped: {ex.Message}");
            }
        }
        _rules = list.ToArray();
    }

    public IEnumerable<TelemetryEvent> Parse(string line, bool isReplay)
    {
        if (string.IsNullOrWhiteSpace(line)) yield break;

        DateTimeOffset? ts = null;
        foreach (var rule in _rules)
        {
            if (rule.Rule.Contains is { Length: > 0 } c && !line.Contains(c, StringComparison.Ordinal)) continue;
            var m = rule.Regex.Match(line);
            if (!m.Success) continue;

            ts ??= ParseTimestamp(line);
            var fields = new Dictionary<string, string>();
            foreach (var name in rule.Regex.GetGroupNames())
            {
                if (char.IsDigit(name[0])) continue;
                var g = m.Groups[name];
                if (g.Success) fields[name] = g.Value.Trim();
            }
            fields["ruleId"] = rule.Rule.Id;

            yield return new TelemetryEvent(rule.Rule.Type, rule.Rule.Category, ts.Value, fields, "Game.log")
            {
                Raw = line,
                IsReplay = isReplay,
                Summary = Render(rule.Rule.Summary, fields)
            };

            if (!rule.Rule.Continue) yield break;
        }
    }

    private DateTimeOffset ParseTimestamp(string line)
    {
        var m = _timestamp.Match(line);
        if (m.Success && DateTimeOffset.TryParse(m.Groups["ts"].Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var ts))
            return ts.ToLocalTime();
        return DateTimeOffset.Now;
    }

    private static string Render(string? template, Dictionary<string, string> fields)
    {
        if (string.IsNullOrEmpty(template)) return "";
        return SummaryToken.Replace(template, m =>
            fields.TryGetValue(m.Groups[1].Value, out var v) ? Pretty(v) : "?");
    }

    /// <summary>"971041.000000" → "971,041"; names get the usual cleanup.</summary>
    private static string Pretty(string v) =>
        v.Length > 0 && char.IsDigit(v[0]) &&
        decimal.TryParse(v, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var d)
            ? d.ToString(d == decimal.Truncate(d) ? "N0" : "#,0.##", System.Globalization.CultureInfo.InvariantCulture)
            : Names.Clean(v);

    private sealed record Compiled(LogRule Rule, Regex Regex);
}
