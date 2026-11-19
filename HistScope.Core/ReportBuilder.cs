using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static HistScope.Core.Util;

namespace HistScope.Core;

/// <summary>Builds the self-contained HTML report from the embedded template.</summary>
internal static class ReportBuilder
{
    private static string Template()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("HistScope.ReportTemplate.html")
                      ?? throw new InvalidOperationException("Report template resource missing.");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    private static string Table(string[] headers, IEnumerable<string[]> rows, string cls = "")
    {
        var sb = new StringBuilder($"<table class=\"{cls}\"><thead><tr>");
        foreach (var h in headers) sb.Append("<th>").Append(Esc(h)).Append("</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var row in rows)
        {
            sb.Append("<tr>");
            foreach (var c in row) sb.Append("<td>").Append(c).Append("</td>");
            sb.Append("</tr>");
        }
        return sb.Append("</tbody></table>").ToString();
    }

    private sealed class Agg { public int N, U; public DateTime First, Last; public double Dur; }

    public static string Build(CaseContext cx, CollectionOptions o, ReportMeta meta, List<Visit> visits,
                               List<Download> downloads, List<SourceInfo> sources, int excluded)
    {
        var counts = Browsers.InitOrder.ToDictionary(k => k, _ => 0);
        foreach (var v in visits) counts[v.Init] = counts.GetValueOrDefault(v.Init) + 1;
        var synced = visits.Count(v => v.Origin.StartsWith("Synced", StringComparison.Ordinal));
        var matched = visits.Count(v => v.Match.Count > 0);

        // Insertion-ordered aggregates (first-seen order breaks ties, as in the original).
        var domKeys = new List<string>();
        var domains = new Dictionary<string, Agg>();
        var days = new Dictionary<string, Agg>();
        foreach (var v in visits)
        {
            var key = v.Domain.Length > 0 ? v.Domain : "(none)";
            if (!domains.TryGetValue(key, out var d)) { domains[key] = d = new Agg { First = v.When }; domKeys.Add(key); }
            d.N++; d.U += v.Init == "User action" ? 1 : 0; d.Last = v.When; d.Dur += v.Duration;
            var dayKey = ToLocal(v.When).ToString("yyyy-MM-dd (ddd)", Inv);
            if (!days.TryGetValue(dayKey, out var dy)) days[dayKey] = dy = new Agg { First = v.When };
            dy.N++; dy.U += v.Init == "User action" ? 1 : 0; dy.Last = v.When;
        }

        var reviewPeriod = (meta.PeriodLabel.Length > 0 ? meta.PeriodLabel + ": " : "") +
                           (o.AllHistory ? "all records" : $"{LocalStr(meta.Start)} to {LocalStr(meta.End)} (end exclusive)");
        (string, string)[] caseRows =
        [
            ("Employee under review", o.Subject),
            ("Reference", meta.ReferenceAssigned ? $"{meta.Reference} (assigned automatically at collection)" : meta.Reference),
            ("Authorization", o.Authorization),
            ("Stated purpose", o.Purpose.Length > 0 ? o.Purpose : "(not specified)"),
            ("Examiner", o.Examiner),
            ("Target", meta.Target),
            ("Windows accounts examined", meta.Accounts.Count > 0 ? string.Join(", ", meta.Accounts) : "(none found)"),
            ("Review period (local)", reviewPeriod),
            ("Scope terms flagged", meta.Terms.Count > 0 ? string.Join(", ", meta.Terms) : "(none)"),
            ("Privacy exclusion rules", meta.Exclude.Count > 0 ? $"{string.Join(", ", meta.Exclude)} - {excluded} record(s) withheld" : "(none)"),
            ("Collected", $"{LocalStr(meta.Collected)} by {meta.Operator} on {meta.Workstation}"),
            ("Times shown in", $"Examiner workstation time zone ({LocalTzName()}); UTC also given"),
            ("Tool", $"HistScope {Engine.Version}, .NET {Environment.Version}"),
        ];
        var caseHtml = string.Concat(caseRows.Select(r => $"<tr><th>{Esc(r.Item1)}</th><td>{Esc(r.Item2)}</td></tr>"));

        (string, int)[] stat =
        [
            ("Visits in scope", visits.Count), ("Unique domains", domains.Count),
            ("Recorded as user action", counts["User action"]), ("Undetermined", counts["Undetermined"]),
            ("Redirect / automatic", counts["Redirect"] + counts["Automatic"]),
            ("Synced from other devices", synced), ("Downloads", downloads.Count), ("Matching scope terms", matched),
        ];
        var cards = string.Concat(stat.Select(s => $"<div class=\"card\"><div class=\"n\">{N0(s.Item2)}</div><div class=\"l\">{Esc(s.Item1)}</div></div>"));

        var srcTbl = sources.Count == 0 ? "<p>No browser profiles found.</p>" : Table(
            ["Account", "Browser", "Profile", "Signed-in account", "Visits", "Downloads", "Status"],
            sources.Select(s => new[] { Esc(s.Account), Esc(s.Browser), Esc(s.Profile), Esc(s.SignedIn.Length > 0 ? s.SignedIn : "-"),
                                        N0(s.Visits), N0(s.Downloads), Esc(s.Status) }));

        var dayTbl = Table(["Date (local)", "Visits", "User action", "First", "Last"],
            days.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => new[]
            {
                Esc(k.Key), N0(k.Value.N), N0(k.Value.U),
                Esc(ToLocal(k.Value.First).ToString("HH:mm:ss", Inv)), Esc(ToLocal(k.Value.Last).ToString("HH:mm:ss", Inv)),
            }), "num");

        var domTbl = Table(["Domain", "Visits", "User action", "First seen (local)", "Last seen (local)", "Recorded duration (s)"],
            domKeys.OrderByDescending(k => domains[k].N).Select(k =>
            {
                var d = domains[k];
                return new[] { Esc(k), N0(d.N), N0(d.U), Esc(LocalStr(d.First)), Esc(LocalStr(d.Last)), d.Dur.ToString("N0", Inv) };
            }), "num sortable");

        var dlTbl = downloads.Count == 0 ? "<p>No downloads recorded in the review period.</p>" : Table(
            ["Record", "Local time", "Account", "Browser / profile", "Saved as", "Download URL", "From page", "Size", "State", "Scope term"],
            downloads.Select(d => new[]
            {
                Esc(d.Id), Esc(LocalStr(d.When)), Esc(d.Ctx.Account), Esc($"{d.Ctx.Browser} / {d.Ctx.Profile}"), Esc(d.File),
                $"<span class=\"url\">{Esc(d.Url)}</span>", $"<span class=\"url\">{Esc(d.Page)}</span>",
                d.Size != 0 ? N0(d.Size) : "-", Esc(d.State), Esc(string.Join(", ", d.Match)),
            }));

        var manTbl = Table(["Source file", "Evidence copy", "Size", "Source modified (UTC)", "SHA-256", "Copy verified", "Source stable"],
            cx.Manifest.Select(m => new[]
            {
                Esc(m.Source), Esc(m.EvidenceCopy), N0(m.Size ?? 0), Esc(m.SourceModifiedUtc ?? ""),
                $"<code>{Esc(m.Sha256 ?? m.Error ?? "")}</code>",
                m.CopyVerified is { } cv ? Esc(cv) : "-",
                m.SourceUnchanged switch { true => "Yes", false => "No - changed (live)", null => "Unknown" },
            }));

        var errs = cx.Errors.Count == 0 ? "<li>None.</li>" : string.Concat(cx.Errors.Select(e => $"<li>{Esc(e)}</li>"));

        // Visit rows for the interactive table. The encoder escapes < > & ' " so nothing can close the <script>.
        var json = new MemoryStream();
        using (var w = new Utf8JsonWriter(json, new JsonWriterOptions { Encoder = Engine.JsonOpts.Encoder }))
        {
            w.WriteStartArray();
            foreach (var v in visits)
            {
                w.WriteStartObject();
                w.WriteString("id", v.Id); w.WriteString("t", LocalStr(v.When)); w.WriteString("u", Iso(v.When));
                w.WriteString("a", v.Ctx.Account); w.WriteString("b", $"{v.Ctx.Browser} / {v.Ctx.Profile}");
                w.WriteString("ti", v.Title); w.WriteString("url", v.Url); w.WriteString("d", v.Domain);
                w.WriteString("nav", v.Nav); w.WriteString("i", v.Init); w.WriteString("o", v.Origin);
                w.WriteNumber("du", v.Duration); w.WriteString("m", string.Join(", ", v.Match));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        var dataJson = Encoding.UTF8.GetString(json.ToArray());

        string Opts(IEnumerable<string> vals) => string.Concat(vals.Select(x => $"<option>{Esc(x)}</option>"));
        var values = new Dictionary<string, string>
        {
            ["TITLE"] = Esc($"Browser History Review - {o.Subject} - {meta.Reference}"),
            ["SUBJECT"] = Esc(o.Subject),
            ["CASE"] = Esc(meta.Reference),
            ["CASE_TABLE"] = caseHtml,
            ["CARDS"] = cards,
            ["SOURCES"] = srcTbl,
            ["DAYS"] = dayTbl,
            ["DOMAINS"] = domTbl,
            ["DOWNLOADS"] = dlTbl,
            ["MANIFEST"] = manTbl,
            ["ERRORS"] = errs,
            ["BROWSER_OPTS"] = Opts(visits.Select(v => $"{v.Ctx.Browser} / {v.Ctx.Profile}").Distinct().Order(StringComparer.Ordinal)),
            ["INIT_OPTS"] = Opts(Browsers.InitOrder),
            ["ORIGIN_OPTS"] = Opts(visits.Select(v => v.Origin).Distinct().Order(StringComparer.Ordinal)),
            ["EXAMINER"] = Esc(o.Examiner),
            ["GENERATED"] = Esc(LocalStr(DateTime.UtcNow)),
            ["VERSION"] = Engine.Version,
            ["DATA"] = dataJson,
        };
        // Single pass, so placeholder-like text inside collected data is never substituted.
        var html = Regex.Replace(Template(), @"\{\{([A-Z_]+)\}\}", m => values.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);

        var path = Path.Combine(cx.Dir, $"HistScope_Report_{SafeName(meta.Reference)}.html");
        File.WriteAllText(path, html, new UTF8Encoding(false));
        return path;
    }
}
