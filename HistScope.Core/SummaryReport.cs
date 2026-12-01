using System.Text;
using static HistScope.Core.Util;

namespace HistScope.Core;

public sealed class SummaryOutput
{
    public required string HtmlPath { get; init; }
    public string? PdfPath { get; init; }
    public string? PdfError { get; init; }
    public required AnalysisResult Analysis { get; init; }
}

/// <summary>Builds the management summary report (print-ready HTML, then PDF) from a reopened collection,
/// its analysis, and the examiner's observations. Every figure is computed; the only narrative written by
/// a person is the examiner's own summary and observations, and they are labelled as such.</summary>
public static class SummaryReport
{
    private static readonly string[] Weekdays = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];

    // Section numbers, referenced from the executive summary.
    private const int SecRead = 2, SecScope = 3, SecActivity = 4, SecCategories = 5, SecSites = 6, SecSearches = 7, SecVia = 8,
                      SecAuto = 9, SecCoverage = 10, SecNetwork = 11, SecMedia = 12, SecNotable = 13, SecObs = 14, SecRec = 15, SecConc = 16, SecSig = 17;

    public static SummaryOutput Generate(LoadedCase c, AnalysisSettings s, bool pdf = true, Action<string>? log = null)
    {
        void Log(string m) { c.Audit(m); log?.Invoke(m); }
        var a = AnalysisResult.Compute(c, s);
        Log($"SUMMARY started: {a.Visits} visits analyzed; working hours {s.DescribeHours()}; session gap {s.SessionGapMinutes} min; " +
            $"categories v{a.Categorizer.ListVersion} + {s.CompanyDomains.Count} company, {s.HrDomains.Count} HR, {s.CustomCategories.Count} custom rule(s); " +
            $"{c.Notes.Observations.Count} observation(s); {a.Redacted} redacted record(s); {c.Notes.NetworkLogs.Count} network log(s)");

        var dir = Path.Combine(c.Folder, "analysis");
        Directory.CreateDirectory(dir);
        WriteCsvs(dir, c, a);

        var name = $"HistScope_Summary_{SafeName(c.Info.Reference)}";
        var htmlPath = Path.Combine(c.Folder, name + ".html");
        File.WriteAllText(htmlPath, BuildHtml(c, a), new UTF8Encoding(false));

        string? pdfPath = null, pdfError = null;
        if (pdf)
        {
            try
            {
                PdfRenderer.Render(htmlPath, Path.Combine(c.Folder, name + ".pdf"));
                pdfPath = Path.Combine(c.Folder, name + ".pdf");
            }
            catch (HistScopeException e) { pdfError = e.Message; Log($"WARNING PDF not created: {e.Message}"); }
        }

        var files = new List<string> { htmlPath };
        if (pdfPath is not null) files.Add(pdfPath);
        if (File.Exists(c.NotesPath)) files.Add(c.NotesPath);
        files.AddRange(Directory.GetFiles(dir, "*.csv").Order(StringComparer.Ordinal));
        var sb = new StringBuilder();
        foreach (var f in files)
        {
            var h = Sha256File(f);
            var rel = Path.GetRelativePath(c.Folder, f);
            sb.Append($"{h}  {rel}\n");
            Log($"OUTPUT {rel} sha256={h}");
        }
        File.WriteAllText(Path.Combine(c.Folder, "summary_hashes.txt"), sb.ToString(), new UTF8Encoding(false));
        Log("SUMMARY complete");
        return new SummaryOutput { HtmlPath = htmlPath, PdfPath = pdfPath, PdfError = pdfError, Analysis = a };
    }

    // ------------------------------------------------------------------ CSV exports
    private static string Row(params object?[] f) => string.Join(",", f.Select(x =>
    {
        var s = Convert.ToString(x, Inv) ?? "";
        return s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    })) + "\r\n";

    private static void WriteCsvs(string dir, LoadedCase c, AnalysisResult a)
    {
        var bom = new UTF8Encoding(true);
        var byId = a.Presented.ToDictionary(v => v.Id);

        var sb = new StringBuilder(Row("Record", "Local time", "Engine", "Query", "Repeats within 5 min", "Initiation", "How entered", "Evidence strength", "Browser / profile"));
        foreach (var q in a.Searches)
            sb.Append(Row(q.FirstId, LocalStr(q.Utc), q.Engine, q.Query, q.Repeats, q.Init, byId.TryGetValue(q.FirstId, out var v0) ? v0.ArrivedVia : "",
                          byId.TryGetValue(q.FirstId, out var v1) ? v1.Strength : "", q.Browser));
        File.WriteAllText(Path.Combine(dir, "searches.csv"), sb.ToString(), bom);

        sb = new StringBuilder(Row("Session", "Start (local)", "End (local)", "Minutes", "Visits", "User actions", "Strong evidence", "Top domains", "First record", "Last record"));
        foreach (var x in a.Sessions)
            sb.Append(Row(x.Number, LocalStr(x.StartUtc), LocalStr(x.EndUtc), Math.Round(x.Length.TotalMinutes, 1), x.Visits, x.UserActions, x.Strong,
                          string.Join("; ", x.TopDomains.Select(t => $"{t.Domain} ({t.Visits})")), x.FirstId, x.LastId));
        File.WriteAllText(Path.Combine(dir, "sessions.csv"), sb.ToString(), bom);

        sb = new StringBuilder(Row("Domain", "Category", "Visits", "Percent of visits", "User actions", "Strong evidence", "Site engagement score", "First seen (local)", "Last seen (local)"));
        foreach (var d in a.Domains)
            sb.Append(Row(d.Domain, d.Category, d.Visits, Pct(d.Visits, a.Visits), d.UserActions, d.Strong, d.Engagement, LocalStr(d.FirstUtc), LocalStr(d.LastUtc)));
        File.WriteAllText(Path.Combine(dir, "domains.csv"), sb.ToString(), bom);

        sb = new StringBuilder(Row("Record", "Local time", "Domain", "Category", "Initiation", "Origin", "Within working hours",
                                   "Arrived via", "Workstation state", "Automatic / repeating", "Evidence strength", "Why"));
        foreach (var v in a.Presented)
            sb.Append(Row(v.Id, v.LocalText, v.Domain, a.CategoryById[v.Id], v.Init, v.Origin, a.Settings.IsWorkingTime(v.Local) ? "Yes" : "No",
                          v.ArrivedVia, v.Presence, v.Automation, v.Strength, v.StrengthReason));
        File.WriteAllText(Path.Combine(dir, "visit_categories.csv"), sb.ToString(), bom);

        sb = new StringBuilder(Row("Category", "Visits", "Strong evidence", "Estimated minutes (low)", "Estimated minutes (high)"));
        foreach (var x in a.Categories) sb.Append(Row(x.Category, x.Visits, x.Strong, x.LowMinutes, x.HighMinutes));
        File.WriteAllText(Path.Combine(dir, "estimated_time.csv"), sb.ToString(), bom);

        sb = new StringBuilder(Row("Domain", "Address", "Reason", "Visits", "First (local)", "Last (local)", "First record"));
        foreach (var x in a.Automatic) sb.Append(Row(x.Domain, x.Url, x.Reason, x.Visits, LocalStr(x.FirstUtc), LocalStr(x.LastUtc), x.FirstId));
        File.WriteAllText(Path.Combine(dir, "automatic.csv"), sb.ToString(), bom);

        if (a.Redacted > 0)
        {
            sb = new StringBuilder(Row("Record", "Local time", "UTC time", "Browser / profile", "Domain", "URL", "Title", "Initiation", "Arrived via",
                                       "Workstation state", "Evidence strength"));
            foreach (var v in a.Presented)
                sb.Append(Row(v.Id, v.LocalText, Iso(v.Utc), $"{v.Browser} / {v.Profile}", v.Domain, v.Url, v.Title, v.Init, v.ArrivedVia, v.Presence, v.Strength));
            File.WriteAllText(Path.Combine(dir, "visits_redacted.csv"), sb.ToString(), bom);
        }
        else if (File.Exists(Path.Combine(dir, "visits_redacted.csv"))) File.Delete(Path.Combine(dir, "visits_redacted.csv"));
    }

    // ------------------------------------------------------------------ helpers
    private static string Pct(int n, int total) => total == 0 ? "0%" : (100.0 * n / total).ToString(n * 1000 < total && n > 0 ? "0.0" : "0", Inv) + "%";
    private static string Num(long n) => n.ToString("N0", Inv);
    private static string D(DateTime utc) => ToLocal(utc).ToString("d MMMM yyyy", Inv);
    private static string Dd(DateTime local) => local.ToString("ddd d MMM yyyy", Inv);
    private static string T(DateTime utc) => ToLocal(utc).ToString("yyyy-MM-dd HH:mm", Inv);
    private static string NW(string s) => $"<span class=\"nw\">{Esc(s)}</span>";
    private static string Plural(long n, string one, string many) => $"{Num(n)} {(n == 1 ? one : many)}";
    private static string CssString(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ") + "\"";
    private static string Minutes(double m) => m < 1 ? "under 1 min" : m < 60 ? $"{Math.Round(m):0} min" : $"{(int)(Math.Round(m) / 60)} h {(int)Math.Round(m) % 60:00} min";
    private static string Range(double lo, double hi) => lo < 0.5 && hi < 0.5 ? "–" : $"{Minutes(lo)} – {Minutes(hi)}";
    private static string StrengthTag(string s) => s.Length == 0 ? "" : $"<span class=\"st st-{s.ToLowerInvariant()}\">{Esc(s)}</span>";

    private static string Table(string cls, string[] head, IEnumerable<string[]> rows)
    {
        var sb = new StringBuilder($"<table class=\"{cls}\"><thead><tr>");
        foreach (var h in head) sb.Append("<th>").Append(Esc(h)).Append("</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var r in rows) sb.Append("<tr>").Append(string.Concat(r.Select(x => $"<td>{x}</td>"))).Append("</tr>");
        return sb.Append("</tbody></table>").ToString();
    }

    private static string Bar(int n, int max) =>
        $"<span class=\"barcell\"><span class=\"bar\" style=\"width:{(max == 0 ? 0 : Math.Max(1.5, 100.0 * n / max)).ToString("0.#", Inv)}%\"></span></span>";

    // ------------------------------------------------------------------ the document
    private static string BuildHtml(LoadedCase c, AnalysisResult a)
    {
        var i = c.Info;
        var s = a.Settings;
        var notes = c.Notes;
        var visitsById = a.Presented.ToDictionary(v => v.Id);
        var now = DateTime.UtcNow;
        var logsRead = i.EventLogs.Status is "Read";
        var b = new StringBuilder();

        // ---------------- cover
        b.Append($"""
            <section class="cover">
              <div class="cover-band">CONFIDENTIAL</div>
              <p class="kicker">Human Resources</p>
              <h1>Employee Web History Review</h1>
              <table class="cover-meta"><tbody>
                <tr><th>Employee</th><td>{Esc(i.Subject)}</td></tr>
                <tr><th>Reference</th><td>{Esc(i.Reference)}</td></tr>
                <tr><th>Report date</th><td>{Esc(D(now))}</td></tr>
                <tr><th>Review period</th><td>{Esc(PeriodText(i))}</td></tr>
                <tr><th>Prepared by</th><td>{Esc(i.Examiner)}{(notes.ExaminerDepartment.Length > 0 ? ", " + Esc(notes.ExaminerDepartment) : "")}</td></tr>
                <tr><th>Authorized by</th><td>{Esc(i.Authorization)}</td></tr>
              </tbody></table>
              <p class="cover-note">This report contains confidential personal information gathered for an authorized workplace
              review. It states what browser records show and rates how strongly each record supports a deliberate action, using
              fixed rules. It does not determine intent, conduct, or whether any policy was breached. Distribute only to those with
              a need to know.</p>
            </section>
            """);

        // ---------------- 1. executive summary
        var top3 = a.Categories.Where(x => x.Category is not (Categorizer.Uncategorized or AnalysisResult.RedactedCategory)).Take(3).ToList();
        var uncat = a.Categories.FirstOrDefault(x => x.Category == Categorizer.Uncategorized)?.Visits ?? 0;
        var peak = PeakSlot(a);
        var adverse = a.ByState.Where(kv => Interpretation.IsAdverse(kv.Key)).Sum(kv => kv.Value);
        b.Append("<h2>1. Executive summary</h2>");
        if (a.Visits == 0)
        {
            b.Append($"<p>No browser visits were recorded on {Esc(TargetName(i.Target))} for the accounts and period reviewed. " +
                     $"{(c.Downloads.Count > 0 ? $"{Plural(c.Downloads.Count, "download was", "downloads were")} recorded." : "")}</p>");
        }
        else
        {
            b.Append("<ul class=\"summary\">");
            b.Append($"<li>Between <b>{Esc(D(a.FirstUtc!.Value))}</b> and <b>{Esc(D(a.LastUtc!.Value))}</b>, the browser databases for " +
                     $"{Esc(string.Join(", ", i.Accounts))} on {Esc(TargetName(i.Target))} recorded <b>{Plural(a.Visits, "visit", "visits")}</b> to " +
                     $"{Plural(a.Domains.Count, "website", "different websites")} on {Plural(a.Days.Count, "day", "days")}" +
                     $"{(c.Downloads.Count > 0 ? $", and {Plural(c.Downloads.Count, "download", "downloads")}" : "")}.</li>");
            if (!c.IsFormat1)
                b.Append($"<li>Rated by fixed rules (Section {SecRead}): <b>{Num(a.ByStrength[Interpretation.Strong])}</b> visits ({Pct(a.ByStrength[Interpretation.Strong], a.Visits)}) " +
                         $"are <b>strong</b> evidence of a direct action, {Num(a.ByStrength[Interpretation.Moderate])} ({Pct(a.ByStrength[Interpretation.Moderate], a.Visits)}) moderate, " +
                         $"and {Num(a.ByStrength[Interpretation.Weak])} ({Pct(a.ByStrength[Interpretation.Weak], a.Visits)}) weak.</li>");
            else
                b.Append($"<li><b>{Num(a.UserActions)}</b> visits ({Pct(a.UserActions, a.Visits)}) were recorded as direct user actions. " +
                         $"{Num(a.RedirectOrAutomatic)} ({Pct(a.RedirectOrAutomatic, a.Visits)}) were redirects or automatic loads.</li>");
            if (logsRead)
                b.Append($"<li>Windows sign-in records were available for this computer. {Plural(adverse, "visit was", "visits were")} recorded while the workstation " +
                         $"was locked, asleep, off or not signed in, and {Plural(a.ByState.GetValueOrDefault(Interpretation.SignedInUnlocked) + a.ByState.GetValueOrDefault(Interpretation.SignedInLockUnknown), "was", "were")} " +
                         $"recorded while the account was signed in{(i.EventLogs.LockEventsRecorded ? " and unlocked" : " (lock and unlock times were not recorded by Windows)")}.</li>");
            else if (!c.IsFormat1)
                b.Append($"<li>Windows sign-in and lock records were not available ({Esc(i.EventLogs.Note.Length > 0 ? i.EventLogs.Note.TrimEnd('.') : i.EventLogs.Status)}), " +
                         "so the report cannot show whether anyone was at the computer when each page loaded.</li>");
            if (a.Synced > 0)
                b.Append($"<li><b>{Num(a.Synced)}</b> visits were synced from another device signed in to the same browser account; they did " +
                         "not take place on the computer examined.</li>");
            if (!c.IsFormat1 && a.TimeHighMinutes > 0)
                b.Append($"<li>Estimated active browsing time, from strong and moderate visits: <b>{Range(a.TimeLowMinutes, a.TimeHighMinutes)}</b>" +
                         $"{(a.TimeHighOutsideMinutes > 0 ? $", of which {Range(a.TimeLowOutsideMinutes, a.TimeHighOutsideMinutes)} outside working hours" : "")}. " +
                         $"This is an estimate with a stated method, not a measurement (Section {SecActivity}).</li>");
            if (top3.Count > 0)
                b.Append($"<li>The most visited site categories were {string.Join(", ", top3.Select(x => $"{Esc(x.Category)} ({Pct(x.Visits, a.Visits)})"))}. " +
                         (uncat > 0 ? $"{Pct(uncat, a.Visits)} of visits were to sites not on the category list." : "Every visit matched a site category.") + "</li>");
            b.Append($"<li>{Num(a.OutsideHours)} visits ({Pct(a.OutsideHours, a.Visits)}) fell outside the working hours set for this review " +
                     $"({Esc(s.DescribeHours())}). Activity was highest on {peak}.</li>");
            if (a.Automatic.Count > 0)
                b.Append($"<li>{Plural(a.Automatic.Sum(x => x.Visits), "visit was", "visits were")} identified as automatic or repeating (start-up pages, " +
                         $"restored tabs or regular refreshes) and rated weak (Section {SecAuto}).</li>");
            var gaps = CoverageWarnings(c, a);
            if (gaps.Count > 0) b.Append($"<li>Gaps in the record: {string.Join(" ", gaps)} (Section {SecCoverage}).</li>");
            if (a.Network is { } net && net.VisitsInWindow > 0)
                b.Append($"<li>{Num(net.Corroborated)} of {Num(net.VisitsInWindow)} visits in the network log's time range ({Pct(net.Corroborated, net.VisitsInWindow)}) " +
                         $"matched a request in the separately kept network records (Section {SecNetwork}).</li>");
            if (i.Clock.OffsetSeconds is { } off && Math.Abs(off) > 60)
                b.Append($"<li class=\"warnli\">The target's clock differed from the examiner's by {Esc(Span(TimeSpan.FromSeconds(Math.Abs(off))))} at collection. Times are as recorded and have not been adjusted.</li>");
            b.Append($"<li>{Plural(a.Searches.Count, "search query was", "search queries were")} recorded (Section {SecSearches}).</li>");
            b.Append(notes.Observations.Count > 0
                ? $"<li>The examiner recorded {Plural(notes.Observations.Count, "observation", "observations")} (Section {SecObs}).</li>"
                : "<li>The examiner recorded no observations.</li>");
            if (a.Redacted > 0)
                b.Append($"<li>{Plural(a.Redacted, "record was", "records were")} redacted by the examiner in this report; the evidence itself is unchanged (Section {SecScope}).</li>");
            b.Append("</ul>");
        }
        if (notes.ExaminerSummary.Trim().Length > 0)
            b.Append($"<div class=\"examiner\"><p class=\"label\">Examiner's summary (written by {Esc(i.Examiner)})</p>{Paras(notes.ExaminerSummary)}</div>");
        b.Append("<p class=\"fineprint\">Figures and ratings in this summary are calculated by HistScope from the collected records using the fixed rules in Section " +
                 $"{SecRead}. They describe recorded activity only.</p>");

        // ---------------- 2. how to read
        b.Append($"<h2>{SecRead}. How to read the ratings</h2>");
        b.Append("<p>Each visit is given an <b>evidence strength</b> from what the browser and Windows recorded. The rating describes how directly the record " +
                 "points to a person choosing that page on this computer. It is not a finding about the person.</p>");
        b.Append(Table("kv scale", ["Rating", "Meaning"], Interpretation.StrengthScale.Select(x => new[] { StrengthTag(x.Level), Esc(x.Meaning) })));
        b.Append("<p><b>Workstation state</b> comes from Windows sign-in, lock, sleep and start-up events, matched to the account by name. " +
                 "A visit recorded while the workstation was locked, asleep or signed out is very unlikely to be a deliberate action at the keyboard, " +
                 "so it is rated weak whatever the browser recorded. <b>Arrived via</b> shows how the browser says the page was reached: typed, a bookmark, " +
                 "a link from another page (named), a new tab, another application, or a redirect.</p>");
        if (c.IsFormat1)
            b.Append("<p class=\"warn\">This collection was made with HistScope 2.2, before workstation state and navigation were recorded. " +
                     "Ratings are based on the browser's navigation type only. Collect again with this version for the full interpretation.</p>");

        // ---------------- 3. scope and methodology
        b.Append($"<h2>{SecScope}. Scope and methodology</h2>");
        var rows = new List<string[]>
        {
            new[] { "Purpose", Esc(i.Purpose.Length > 0 ? i.Purpose : "(not stated)") },
            new[] { "Authorization", Esc(i.Authorization) },
            new[] { "Evidence source", Esc($"Browser history databases (Chromium-based browsers: History; Firefox-based browsers: places.sqlite), browser settings and extension lists for {i.Target}") },
            new[] { "Windows accounts", Esc(string.Join(", ", i.Accounts)) },
            new[] { "Review period", Esc(PeriodText(i)) },
            new[] { "Collected", Esc($"{LocalStr(i.CollectedUtc)} by {i.Operator} on {i.Workstation} using HistScope {i.ToolVersion}") },
            new[] { "Evidence integrity", Esc($"{i.EvidenceVerified} of {i.EvidenceFiles} files copied and verified by SHA-256 before analysis; originals were not modified. Hashes: evidence_manifest.json, report_hashes.txt.") },
        };
        if (!c.IsFormat1)
        {
            rows.Add(["Workstation records", Esc(EventLogText(i))]);
            rows.Add(["Clock check", Esc($"{i.Clock.Method}. {i.Clock.Note}".Trim())]);
            rows.Add(["Tool verification", Esc(i.Tool.Sha256.Length > 0 ? $"{Path.GetFileName(i.Tool.Executable)} SHA-256 {i.Tool.Sha256}" + (i.Tool.EngineSha256.Length == 64 ? $"; engine {i.Tool.EngineSha256}" : "") : "Not recorded")]);
        }
        rows.Add(["Privacy exclusions", Esc(i.ExcludeDomains.Count > 0 ? $"{string.Join(", ", i.ExcludeDomains)}: {Plural(i.Withheld, "record", "records")} withheld and not analyzed" : "None")]);
        if (a.Redacted > 0)
            rows.Add(["Redactions", Esc($"{Plural(a.Redacted, "record", "records")} redacted by the examiner after collection: " +
                      string.Join("; ", notes.Redactions.Select(r => $"{r.Reason} ({r.Records.Count})")) +
                      ". Addresses and titles are replaced in this report; counts and times are kept. The evidence and the records report are unchanged.")]);
        if (notes.NetworkLogs.Count > 0)
            rows.Add(["Network records", Esc(string.Join(" ", notes.NetworkLogs.Select(n => $"{Path.GetFileName(n.File)} ({n.Format}, {Num(n.Rows)} rows, times {(n.TimesAreUtc ? "UTC" : "local")}" +
                      $"{(n.UserFilter.Length > 0 ? $", user '{n.UserFilter}'" : "")}, SHA-256 {n.Sha256})."))) ]);
        rows.Add(["Working hours used", Esc(s.DescribeHours() + " (examiner's local time)")]);
        rows.Add(["Site categories", Esc($"HistScope category list {a.Categorizer.ListVersion}, plus {s.CompanyDomains.Count} company and {s.HrDomains.Count} HR domain(s) and {s.CustomCategories.Count} custom rule(s) set by the examiner")]);
        rows.Add(["Detailed records", Esc($"{i.RecordsReport} (every record, searchable, with a timeline), visits.csv, downloads.csv, analysis\\*.csv")]);
        b.Append(Table("kv", ["Item", "Detail"], rows));
        if (i.Sources.Count > 0)
        {
            b.Append("<h3>Browser profiles examined</h3>");
            b.Append(Table("num", ["Account", "Browser", "Profile", "Signed-in account", "Visits", "Downloads", "Status"],
                i.Sources.Select(x => new[] { Esc(x.Account), Esc(x.Browser), Esc(x.Profile), Esc(x.SignedIn.Length > 0 ? x.SignedIn : "-"), Num(x.Visits), Num(x.Downloads), Esc(x.Status) })));
        }
        if (i.Errors.Count > 0)
            b.Append($"<p class=\"warn\"><b>Collection warnings:</b> {Esc(string.Join(" ", i.Errors))}</p>");
        b.Append("""
            <h3>Limitations</h3>
            <ul class="tight">
              <li>A record shows that a page loaded in a browser profile. Workstation state narrows who could have been at the keyboard; it does not identify them.
                  Shared, unattended or remotely accessed computers remain possible.</li>
              <li>Pages can load without a deliberate choice: redirects, pop-ups, advertisements, embedded content, restored sessions and extensions.</li>
              <li>Private / InPrivate / Incognito browsing, cleared history, unsupported browsers and other devices are not captured. Absence of a record is not absence of activity.</li>
              <li>Times come from the computer's clock. Recorded visit durations include time a tab sat open in the background and are not used. Estimated active time is calculated
                  from the gaps between visits and is a range, not a measurement.</li>
              <li>Windows records lock and unlock times only when that auditing is enabled; sign-in records can be overwritten when the log is full.</li>
              <li>Site categories describe the website, not the purpose of the visit. A category does not indicate whether a visit was permitted.</li>
            </ul>
            """);

        // ---------------- 4. activity analysis
        b.Append($"<h2>{SecActivity}. Activity analysis</h2>");
        b.Append("<div class=\"tiles\">");
        foreach (var (label, val) in new[]
        {
            ("Visits", Num(a.Visits)), ("Days with activity", Num(a.Days.Count)), ("Websites", Num(a.Domains.Count)),
            (c.IsFormat1 ? "Direct user actions" : "Strong evidence", c.IsFormat1 ? Pct(a.UserActions, a.Visits) : Pct(a.ByStrength[Interpretation.Strong], a.Visits)),
            ("Outside working hours", Pct(a.OutsideHours, a.Visits)),
            ("Browsing sessions", Num(a.Sessions.Count)),
        }) b.Append($"<div class=\"tile\"><div class=\"v\">{val}</div><div class=\"l\">{Esc(label)}</div></div>");
        b.Append("</div>");
        if (a.Visits > 0)
        {
            b.Append(DailyChart(a, c.IsFormat1));
            b.Append(Heatmap(a));
            b.Append($"""
                <h3>Working hours</h3>
                {Table("num", ["", "Visits", "Share", "Strong evidence", "Estimated active time"], new[]
                {
                    new[] { "Within working hours", Num(a.Visits - a.OutsideHours), Pct(a.Visits - a.OutsideHours, a.Visits),
                            Num(a.Presented.Count(v => v.Strength == Interpretation.Strong && s.IsWorkingTime(v.Local))),
                            NW(Range(a.TimeLowMinutes - a.TimeLowOutsideMinutes, a.TimeHighMinutes - a.TimeHighOutsideMinutes)) },
                    new[] { "Outside working hours", Num(a.OutsideHours), Pct(a.OutsideHours, a.Visits),
                            Num(a.Presented.Count(v => v.Strength == Interpretation.Strong && !s.IsWorkingTime(v.Local))),
                            NW(Range(a.TimeLowOutsideMinutes, a.TimeHighOutsideMinutes)) },
                })}
                <p class="fineprint">Working hours as set for this review: {Esc(s.DescribeHours())}. Breaks, flexible schedules and approved
                overtime are not known to HistScope; activity outside these hours is shown as a fact, not as an exception.</p>
                """);
            if (!c.IsFormat1)
            {
                b.Append("<h3>Workstation state when pages loaded</h3>");
                b.Append(Table("num", ["State", "Visits", "Share", "Rated"], a.ByState.Select(kv => new[]
                {
                    Esc(kv.Key), Num(kv.Value), Pct(kv.Value, a.Visits),
                    Interpretation.IsAdverse(kv.Key) ? StrengthTag(Interpretation.Weak) : "<span class=\"muted\">by navigation type</span>",
                })));
                if (i.EventLogs.Note.Length > 0) b.Append($"<p class=\"fineprint\">{Esc(i.EventLogs.Note)}</p>");
                if (a.TimeHighMinutes > 0)
                    b.Append($"""
                        <h3>Estimated active browsing time</h3>
                        <p>Between <b>{Esc(Minutes(a.TimeLowMinutes))}</b> and <b>{Esc(Minutes(a.TimeHighMinutes))}</b> in total. Method: each strong or moderate
                        visit counts from when it was recorded until the next such visit, up to {AnalysisResult.LowCapMinutes:0} minute (low estimate) or
                        {AnalysisResult.HighCapMinutes:0} minutes (high estimate), and stops early if the workstation was locked, put to sleep or signed out.
                        Weak visits (redirects, automatic loads, synced visits) add no time. Reading a single page for longer than the cap is not counted, and
                        two browsers open at once are not double-counted. Use the range, not either end, when discussing time.</p>
                        """);
            }
        }

        // ---------------- 5. categories
        b.Append($"<h2>{SecCategories}. Activity by site category</h2>");
        if (a.Categories.Count > 0)
        {
            var maxC = a.Categories.Max(x => x.Visits);
            b.Append(Table("num cat", c.IsFormat1 ? ["Category", "Visits", "Share", "", "Direct user actions", "Websites"]
                                                  : ["Category", "Visits", "Share", "", "Strong evidence", "Estimated active time", "Websites"],
                a.Categories.Select(x => c.IsFormat1
                    ? new[] { Esc(x.Category), Num(x.Visits), Pct(x.Visits, a.Visits), Bar(x.Visits, maxC), Num(x.UserActions), Num(x.Domains) }
                    : new[] { Esc(x.Category), Num(x.Visits), Pct(x.Visits, a.Visits), Bar(x.Visits, maxC), Num(x.Strong), NW(Range(x.LowMinutes, x.HighMinutes)), Num(x.Domains) })));
        }
        b.Append("<p class=\"fineprint\">Categories come from a fixed list of known websites plus the company and HR domains set by the examiner. " +
                 "They describe the site, not the reason for a visit. \"Uncategorized\" means no rule matched; it is not a finding.</p>");

        // ---------------- 6. top domains
        b.Append($"<h2>{SecSites}. Most visited websites</h2>");
        var topD = a.Domains.Take(25).ToList();
        var hasEng = topD.Any(d => d.Engagement is not null);
        b.Append(Table("num", hasEng ? ["#", "Website", "Category", "Visits", "Share", "Strong", "Engagement", "First seen", "Last seen"]
                                     : ["#", "Website", "Category", "Visits", "Share", c.IsFormat1 ? "Direct user actions" : "Strong", "First seen", "Last seen"],
            topD.Select((d, n) =>
            {
                var r = new List<string> { (n + 1).ToString(Inv), Esc(d.Domain), Esc(d.Category), Num(d.Visits), Pct(d.Visits, a.Visits), Num(c.IsFormat1 ? d.UserActions : d.Strong) };
                if (hasEng) r.Add(d.Engagement is { } e ? e.ToString("0", Inv) : "-");
                r.Add(NW(T(d.FirstUtc))); r.Add(NW(T(d.LastUtc)));
                return r.ToArray();
            })));
        if (a.Domains.Count > topD.Count)
            b.Append($"<p class=\"fineprint\">Top {topD.Count} of {Num(a.Domains.Count)} websites shown. All websites: analysis\\domains.csv.</p>");
        if (hasEng)
            b.Append("<p class=\"fineprint\">Engagement is the browser's own site-engagement score (0–100) at the time of collection, built up from active use of a site " +
                     "(scrolling, typing, playing media) over recent weeks. A high score means the site was actively used, not just loaded. It is not limited to the review period.</p>");

        // ---------------- 7. searches
        b.Append($"<h2>{SecSearches}. Searches</h2>");
        if (a.Searches.Count == 0) b.Append("<p>No search queries were recognized in the recorded visits.</p>");
        else
        {
            const int cap = 400;
            b.Append("<p>Search terms recovered from search-engine and site-search result addresses, in time order. Repeated result pages for the same " +
                     "query within five minutes are counted once." +
                     (a.TypedSearchesConfirmed > 0 ? " Searches marked <i>typed</i> are also in the browser's own record of searches typed into the address bar." : "") + "</p>");
            b.Append(Table("searches", ["Record", "Local time", "Where", "Search terms", "How entered", "Rating"],
                a.Searches.Take(cap).Select(q =>
                {
                    var v = visitsById.GetValueOrDefault(q.FirstId);
                    var how = v is null ? q.Init : v.ArrivedVia.StartsWith("Search typed", StringComparison.Ordinal) ? "Typed (confirmed)" : ViaShort(v);
                    return new[] { Esc(q.FirstId), NW(T(q.Utc)), NW(q.Engine), $"<span class=\"q\">{Esc(q.Query)}</span>" + (q.Repeats > 1 ? $" <span class=\"muted\">×{q.Repeats}</span>" : ""),
                                   Esc(how), StrengthTag(v?.Strength ?? "") };
                })));
            if (a.Searches.Count > cap) b.Append($"<p class=\"fineprint\">First {cap} of {Num(a.Searches.Count)} shown. All searches: analysis\\searches.csv.</p>");
        }

        // ---------------- 8. how pages were reached
        b.Append($"<h2>{SecVia}. How pages were reached</h2>");
        if (c.IsFormat1) b.Append("<p>Not recorded for this collection (made with HistScope 2.2).</p>");
        else if (a.Visits > 0)
        {
            b.Append("<p>From the referring page and navigation type the browser stored with each visit. A page reached from search results or a link " +
                     "was chosen from what another page offered; a typed address or bookmark was chosen directly; a redirect was chosen by another page.</p>");
            b.Append(Table("num", ["Arrived via", "Visits", "Share", "Strong evidence"],
                a.ByVia.OrderByDescending(kv => kv.Value.Visits).Select(kv => new[] { Esc(kv.Key), Num(kv.Value.Visits), Pct(kv.Value.Visits, a.Visits), Num(kv.Value.Strong) })));
            if (a.Referrers.Count > 0)
            {
                b.Append("<h3>Pages most often followed from</h3>");
                b.Append(Table("num", ["Referring site", "Visits that followed", "Strong evidence"],
                    a.Referrers.Select(r => new[] { Esc(r.Source), Num(r.Visits), Num(r.Strong) })));
            }
        }

        // ---------------- 9. automatic and repeating
        b.Append($"<h2>{SecAuto}. Automatic and repeating activity</h2>");
        if (c.IsFormat1) b.Append("<p>Not assessed for this collection (made with HistScope 2.2).</p>");
        else
        {
            b.Append("<p>Pages the browser opened at start-up or while restoring tabs, and pages that loaded again and again at a regular interval " +
                     "(typical of dashboards, webmail and pages that refresh themselves). These visits are rated weak and add no estimated time.</p>");
            b.Append(a.Automatic.Count == 0 ? "<p>None identified.</p>"
                : Table("recs", ["Website", "Address", "Pattern", "Visits", "From", "To"],
                    a.Automatic.Take(30).Select(x => new[] { Esc(x.Domain), $"<span class=\"url\">{Esc(x.Url)}</span>", Esc(x.Reason), Num(x.Visits), NW(T(x.FirstUtc)), NW(T(x.LastUtc)) })));
            var withExt = i.Sources.Where(x => x.Extras.Extensions.Count > 0 || x.Extras.StartupSetting.Length > 0).ToList();
            if (withExt.Count > 0)
            {
                b.Append("<h3>Browser start-up settings and extensions</h3>");
                b.Append(Table("num", ["Browser / profile", "When the browser starts", "Start-up pages"],
                    i.Sources.Select(x => new[] { Esc($"{x.Browser} / {x.Profile}"), Esc(x.Extras.StartupSetting.Length > 0 ? x.Extras.StartupSetting : "-"),
                                                  $"<span class=\"url\">{Esc(x.Extras.StartupUrls.Count > 0 ? string.Join(" ", x.Extras.StartupUrls) : "-")}</span>" })));
                var exts = i.Sources.SelectMany(x => x.Extras.Extensions.Select(e => (x, e))).ToList();
                if (exts.Count > 0)
                    b.Append(Table("recs", ["Browser / profile", "Extension", "Version", "Enabled", "Installed", "Source", "Access to all websites"],
                        exts.Select(p => new[] { Esc($"{p.x.Browser} / {p.x.Profile}"), Esc(p.e.Name), Esc(p.e.Version), p.e.Enabled switch { true => "Yes", false => "No", null => "?" },
                                                 p.e.InstalledUtc is { } it ? NW(T(it)) : "-", Esc(p.e.Source), p.e.AllSites ? "Yes" : "No" })));
                b.Append("<p class=\"fineprint\">Extensions with access to all websites can open, reload or change pages without the user choosing them. " +
                         "Their presence is a fact to consider, not evidence that any visit was caused by one.</p>");
            }
        }

        // ---------------- 10. coverage and gaps
        b.Append($"<h2>{SecCoverage}. Coverage and gaps</h2>");
        if (c.IsFormat1) b.Append("<p>Not recorded for this collection (made with HistScope 2.2).</p>");
        else
        {
            b.Append("<p>How far back each browser's history reaches, whether it was cleared, and days on which a record would be expected but none exists.</p>");
            b.Append(Table("num", ["Browser / profile", "Oldest record", "Newest record", "Visits held", "History last cleared", "Notes"],
                a.Coverage.Select(x => new[]
                {
                    Esc($"{x.Browser} / {x.Profile}"), x.EarliestUtc is { } e ? NW(T(e)) : "-", x.LatestUtc is { } l ? NW(T(l)) : "-", Num(x.VisitsInDatabase),
                    x.LastClearedUtc is { } lc ? NW(T(lc)) : "Not recorded",
                    Esc(string.Join(" ", new[]
                    {
                        x.StartsAfterPeriodStart ? "Begins after the start of the review period." : "",
                        x.Chromium ? "Chromium browsers delete history older than about 90 days." : "",
                    }.Where(t => t.Length > 0))),
                })));
            foreach (var n in i.Sources.SelectMany(x => x.Extras.Notes.Select(t => $"{x.Browser} / {x.Profile}: {t}")))
                b.Append($"<p class=\"warn\">{Esc(n)}</p>");
            if (logsRead)
                b.Append(a.SignedInNoHistory.Count == 0
                    ? "<p>On every day the account was signed in for at least 30 minutes, some browsing was recorded.</p>"
                    : $"<p><b>Signed in, no browsing recorded:</b> on {Plural(a.SignedInNoHistory.Count, "day", "days")} the account was signed in for at least 30 minutes " +
                      $"but no browser history exists: {Esc(string.Join(", ", a.SignedInNoHistory.Take(30).Select(Dd)))}{(a.SignedInNoHistory.Count > 30 ? ", …" : "")}. " +
                      "This can mean work without a browser, an unsupported or private browser window, or history that was deleted.</p>");
            if (a.WorkdaysNoHistory.Count > 0)
                b.Append($"<p><b>Working days with no browsing recorded</b> (within the period the history covers): {Plural(a.WorkdaysNoHistory.Count, "day", "days")}: " +
                         $"{Esc(string.Join(", ", a.WorkdaysNoHistory.Take(30).Select(Dd)))}{(a.WorkdaysNoHistory.Count > 30 ? ", …" : "")}. Leave, holidays and remote work are not known to HistScope.</p>");
            if (i.Presence.Count > 0)
            {
                b.Append("<h3>Sign-in activity on this computer</h3>");
                b.Append(SignInTable(c));
            }
        }

        // ---------------- 11. network corroboration
        b.Append($"<h2>{SecNetwork}. Corroboration with network records</h2>");
        if (a.Network is not { } nw)
            b.Append("<p>No web filter or proxy log was imported. Network records kept by a separate system can confirm browser history and reveal browsing " +
                     "the browser did not keep (private windows, cleared history). Import one from the review window to include it.</p>");
        else
        {
            b.Append($"<p>{Plural(nw.Entries, "network record", "network records")} from {Plural(nw.Logs, "log", "logs")} covering " +
                     $"{(nw.FirstUtc is { } nf ? Esc(T(nf)) : "-")} to {(nw.LastUtc is { } nl ? Esc(T(nl)) : "-")}. A visit is corroborated when the log shows a request to the same site " +
                     "within two minutes (after allowing for the clock difference measured at collection).</p>");
            if (nw.VisitsInWindow > 0)
                b.Append(Table("num", ["Evidence strength", "Visits in the log's time range", "Corroborated", "Share"],
                    Interpretation.StrengthOrder.Where(nw.ByStrength.ContainsKey).Select(k => new[] { StrengthTag(k), Num(nw.ByStrength[k].InWindow), Num(nw.ByStrength[k].Corroborated), Pct(nw.ByStrength[k].Corroborated, nw.ByStrength[k].InWindow) })
                      .Append([ "<b>All</b>", Num(nw.VisitsInWindow), Num(nw.Corroborated), Pct(nw.Corroborated, nw.VisitsInWindow) ])));
            if (nw.NoHistory.Count > 0)
            {
                b.Append("<h3>Sites in the network records with no browser history</h3>");
                b.Append(Table("num", ["Site", "Network records", "Category"], nw.NoHistory.Select(x => new[] { Esc(x.Domain), Num(x.Entries), Esc(x.Category) })));
                b.Append("<p class=\"fineprint\">Applications and background services (updates, sync, telemetry) also make network requests, so a site listed here was not " +
                         "necessarily visited in a browser. It may also reflect private browsing, another browser, or deleted history.</p>");
            }
        }

        // ---------------- 12. media and engagement
        b.Append($"<h2>{SecMedia}. Media playback</h2>");
        if (a.Media.Count == 0)
            b.Append($"<p>{(c.IsFormat1 ? "Not recorded for this collection." : "No media playback records were found for the review period. " + Esc(string.Join(" ", i.Sources.Where(x => x.Chromium).Select(x => $"{x.Browser} / {x.Profile}: {x.Extras.MediaHistoryStatus}."))))}</p>");
        else
        {
            b.Append("<p>From the browser's Media History: how long audio or video played on each site in the review period. Play time counts only while media was playing.</p>");
            b.Append(Table("num", ["Site", "Play time", "Pages with playback", "Video"], a.Media.Take(20).Select(m => new[] { Esc(m.Domain), NW(Span(TimeSpan.FromSeconds(m.Seconds))), Num(m.Plays), m.Video ? "Yes" : "Audio only" })));
        }
        var playbacks = a.Engagement.Where(e => e.MediaPlaybacks > 0).OrderByDescending(e => e.MediaPlaybacks).Take(10).ToList();
        if (playbacks.Count > 0)
        {
            b.Append("<h3>Sites where media was played (browser media-engagement record)</h3>");
            b.Append(Table("num", ["Site", "Playbacks counted", "Most recent"], playbacks.Select(e => new[] { Esc(e.Domain), Num(e.MediaPlaybacks ?? 0), e.LastUtc is { } lu ? NW(T(lu)) : "-" })));
            b.Append("<p class=\"fineprint\">Counts are cumulative in the browser profile and not limited to the review period.</p>");
        }

        // ---------------- 13. notable activity
        b.Append($"<h2>{SecNotable}. Notable activity</h2><p class=\"fineprint\">Selected by fixed rules (largest volumes, company systems, scope terms), not by judgment.</p>");
        if (a.Days.Count > 0)
        {
            b.Append("<h3>Busiest days</h3>");
            b.Append(Table("num", ["Date", "Visits", "Direct user actions", "Outside working hours"],
                a.Days.OrderByDescending(d => d.Visits).ThenBy(d => d.Date).Take(5)
                      .Select(d => new[] { Esc(d.Date.ToString("ddd d MMM yyyy", Inv)), Num(d.Visits), Num(d.UserActions), Num(d.OutsideHours) })));
        }
        if (a.Sessions.Count > 0)
        {
            var big = a.Sessions.OrderByDescending(x => x.Visits).ThenBy(x => x.StartUtc).Take(10).OrderBy(x => x.StartUtc).ToList();
            b.Append($"<h3>Largest browsing sessions</h3><p class=\"fineprint\">A session is a run of visits with no gap longer than {s.SessionGapMinutes} minutes. " +
                     $"{big.Count} largest of {Num(a.Sessions.Count)} shown; all sessions: analysis\\sessions.csv.</p>");
            b.Append(Table("num", ["Start", "End", "Length", "Visits", c.IsFormat1 ? "Direct user actions" : "Strong evidence", "Main websites", "Records"],
                big.Select(x => new[] { NW(T(x.StartUtc)), Esc(ToLocal(x.EndUtc).ToString("HH:mm", Inv)), NW(Dur(x.Length)), Num(x.Visits), Num(c.IsFormat1 ? x.UserActions : x.Strong),
                                        Esc(string.Join(", ", x.TopDomains.Select(t => $"{t.Domain} ({t.Visits})"))), Esc($"{x.FirstId}–{x.LastId}") })));
        }
        var sys = a.Domains.Where(d => d.Category is Categorizer.CompanySystems or Categorizer.HrSystems).ToList();
        b.Append("<h3>Company and HR systems</h3>");
        b.Append(sys.Count == 0
            ? (s.CompanyDomains.Count == 0 ? "<p>No company domains were set for this review, so company systems could not be identified.</p>"
                                           : "<p>No visits to the company or HR systems set for this review were recorded.</p>")
            : Table("num", ["Website", "Category", "Visits", "Direct user actions", "First seen", "Last seen"],
                sys.Select(d => new[] { Esc(d.Domain), Esc(d.Category), Num(d.Visits), Num(d.UserActions), Esc(T(d.FirstUtc)), Esc(T(d.LastUtc)) })));
        if (i.Terms.Count > 0)
        {
            var hits = a.Presented.Where(v => v.Match.Count > 0).ToList();
            b.Append($"<h3>Scope-term matches</h3><p>Terms set at collection: {Esc(string.Join(", ", i.Terms))}. " +
                     $"{Plural(hits.Count, "visit contains", "visits contain")} one or more of them in the address or title.</p>");
            if (hits.Count > 0)
                b.Append(Table("recs", ["Record", "Local time", "Title", "Address", "Arrived via", "Rating", "Term"],
                    hits.Take(60).Select(v => new[] { Esc(v.Id), NW(T(v.Utc)), Esc(v.Title), $"<span class=\"url\">{Esc(v.Url)}</span>", Esc(ViaShort(v)), StrengthTag(v.Strength), Esc(string.Join(", ", v.Match)) })));
            if (hits.Count > 60) b.Append($"<p class=\"fineprint\">First 60 of {Num(hits.Count)} shown; all are in visits.csv.</p>");
        }
        b.Append("<h3>Downloads</h3>");
        b.Append(c.Downloads.Count == 0 ? "<p>No downloads were recorded in the review period.</p>"
            : Table("recs dl", ["Record", "Local time", "Saved as", "Downloaded from", "State", "File on the computer now"],
                c.Downloads.Take(100).Select(d => new[]
                {
                    Esc(d.Id), NW(T(d.Utc)),
                    Esc(Path.GetFileName(d.File)) + (Path.GetDirectoryName(d.File) is { Length: > 0 } dir ? $"<br><span class=\"muted\">{Esc(dir)}</span>" : ""),
                    $"<span class=\"url\">{Esc(d.Url)}</span>",
                    Esc(d.State + (d.Opened == true ? "; opened from the browser" : "") + (d.Danger.Length > 0 ? $"; browser warning: {d.Danger}" : "")),
                    Esc(d.FileNow == "Present"
                        ? $"Present ({Num(d.SizeNow ?? 0)} bytes){(d.Sha256.Length == 64 ? $", SHA-256 {d.Sha256[..16]}…" : "")}{(d.ZoneId.Length > 0 ? $"; Windows download mark: zone {d.ZoneId}{(d.ZoneHostUrl.Length > 0 ? $", from {Util.DomainOf(d.ZoneHostUrl)}" : "")}" : "")}"
                        : d.FileNow),
                })));
        if (c.Downloads.Any(d => d.FileNow == "Present"))
            b.Append("<p class=\"fineprint\">Files were checked in place at collection and their contents were not copied. The Windows download mark (Zone.Identifier) is written " +
                     "by Windows when a file is downloaded and records the site it came from; full hashes are in downloads.csv.</p>");

        // ---------------- 14. observations
        b.Append($"<h2>{SecObs}. Examiner's observations</h2>");
        if (notes.Observations.Count == 0)
            b.Append("<p>The examiner recorded no observations.</p>");
        else
        {
            b.Append($"<p class=\"fineprint\">Written by {Esc(i.Examiner)}. Each observation cites the records it relies on; every cited record is reproduced " +
                     "as stored, with how the page was reached, the workstation state, and its evidence rating.</p>");
            var n = 0;
            foreach (var o in notes.Observations)
            {
                n++;
                b.Append($"<div class=\"obs\"><h3>Observation {n}</h3>{Paras(o.Text)}");
                if (o.Alternatives.Trim().Length > 0)
                    b.Append($"<div class=\"alt\"><p class=\"label\">Other explanations considered</p>{Paras(o.Alternatives)}</div>");
                var cited = o.Records.Select(id => visitsById.TryGetValue(id, out var v) ? v : null).ToList();
                b.Append(Table("recs cite", ["Record", "Time", "Browser / profile", "Title and address", "Arrived via", "Workstation", "Rating"],
                    o.Records.Zip(cited).Select(p => p.Second is { } v
                        ? new[] { Esc(v.Id), Esc(v.Local.ToString("yyyy-MM-dd", Inv)) + "<br>" + Esc(v.Local.ToString("HH:mm:ss", Inv)) +
                                  $"<br><span class=\"muted\">UTC {Esc(v.Utc.ToString("HH:mm:ss", Inv))}</span>", Esc($"{v.Browser} / {v.Profile}"),
                                  Esc(v.Title) + $"<br><span class=\"url\">{Esc(v.Url)}</span>", Esc(v.ArrivedVia.Length > 0 ? v.ArrivedVia : v.Nav) + (v.FromId.Length > 0 ? $" <span class=\"muted\">({Esc(v.FromId)})</span>" : ""),
                                  Esc(v.Presence), StrengthTag(v.Strength) + $"<br><span class=\"muted\">{Esc(v.StrengthReason)}</span>" }
                        : new[] { Esc(p.First), "", "", "<i>Record not found in this collection</i>", "", "", "" })));
                var weak = cited.Count(v => v?.Strength == Interpretation.Weak);
                if (weak > 0)
                    b.Append($"<p class=\"fineprint\">{Plural(weak, "cited record is", "cited records are")} rated weak; see the reasons above before relying on {(weak == 1 ? "it" : "them")}.</p>");
                b.Append("</div>");
            }
        }

        // ---------------- 15. recommendations
        var recs = new List<string>
        {
            $"Retain the collection folder for reference {Esc(i.Reference)} unchanged, including the evidence copies, audit log and hash files, for the period your records policy requires.",
        };
        if (!logsRead)
            recs.Add("Workstation sign-in and lock records were not available. Where any activity is material, obtain them (or badge, attendance or VPN records) to establish who was using the account.");
        else if (!i.EventLogs.LockEventsRecorded)
            recs.Add("Lock and unlock times were not recorded by Windows. Ask IT to enable 'Audit Other Logon/Logoff Events' so future reviews can show when the workstation was unattended.");
        if (a.Network is null)
            recs.Add("Where any recorded activity is material, compare it with web filter or proxy logs, which are kept independently of the browser.");
        recs.Add("Rely mainly on records rated strong. Treat moderate records as consistent with, not proof of, a deliberate visit, and give weak records little or no weight.");
        recs.Add("Give the employee an opportunity to explain the recorded activity before any conclusions are drawn.");
        recs.Add("Obtain separate authorization before reviewing other periods, accounts or devices.");
        recs.Add("Limit distribution of this report to those with a need to know, and store it with other confidential HR records.");
        b.Append($"<h2>{SecRec}. Recommendations</h2><ol class=\"tight\">{string.Concat(recs.Select(r => $"<li>{r}</li>"))}</ol>");

        // ---------------- 16. conclusion
        b.Append($"<h2>{SecConc}. Conclusion</h2>");
        b.Append(a.Visits == 0
            ? $"<p>For the accounts and period reviewed, no browser visits were recorded on {Esc(TargetName(i.Target))}.</p>"
            : $"<p>For the accounts and period reviewed, the browser databases on {Esc(TargetName(i.Target))} recorded {Plural(a.Visits, "visit", "visits")} " +
              $"between {Esc(D(a.FirstUtc!.Value))} and {Esc(D(a.LastUtc!.Value))}" +
              (c.IsFormat1 ? $", of which {Pct(a.UserActions, a.Visits)} were recorded as direct user actions. "
                           : $". {Pct(a.ByStrength[Interpretation.Strong], a.Visits)} are rated strong evidence of a direct action and {Pct(a.ByStrength[Interpretation.Weak], a.Visits)} weak. ") +
              $"{(notes.Observations.Count switch { 0 => "", 1 => $"The examiner's observation is set out in Section {SecObs}.", var n => $"The examiner's {n} observations are set out in Section {SecObs}." })}</p>");
        b.Append("<p>This report sets out what the browser databases and Windows recorded, and rates each record by fixed rules. It does not establish who was " +
                 "using the computer at a given time, why any page was visited, or whether any policy was breached. Those determinations rest with the reviewing " +
                 "HR officials, taking into account the employee's account of the activity and other available records.</p>");

        // ---------------- 17. signatures
        b.Append($"""
            <h2>{SecSig}. Signatures</h2>
            <div class="sigs">
              {Sig("Prepared by", i.Examiner + (notes.ExaminerDepartment.Length > 0 ? ", " + notes.ExaminerDepartment : ""))}
              {Sig("Reviewed by", notes.ReviewedBy)}
              {Sig("Human Resources approval", "")}
            </div>
            """);

        var header = $"Employee Web History Review · {i.Subject} · Ref {i.Reference}";
        return $$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8">
            <title>{{Esc($"Web History Review - {i.Subject} - {i.Reference}")}}</title>
            <style>
            @page { size: Letter; margin: 0.75in 0.7in 0.8in 0.7in;
              @top-left { content: "CONFIDENTIAL"; font: 700 8pt "Segoe UI", Arial, sans-serif; letter-spacing: .12em; color: #8a1c1c; }
              @top-right { content: {{CssString(header)}}; font: 8pt "Segoe UI", Arial, sans-serif; color: #5b6575; }
              @bottom-left { content: "Confidential HR record. Distribute only to those with a need to know."; font: 7.5pt "Segoe UI", Arial, sans-serif; color: #5b6575; }
              @bottom-right { content: "Page " counter(page) " of " counter(pages); font: 8pt "Segoe UI", Arial, sans-serif; color: #1d2430; }
            }
            @page :first { @top-right { content: none; } }
            {{Css}}
            </style></head><body>
            {{b}}
            <p class="endnote">End of report · generated {{Esc(LocalStr(now))}} by HistScope {{Engine.Version}}</p>
            </body></html>
            """;
    }

    private static string ViaShort(VisitRecord v) => v.ArrivedVia.Length > 0 ? v.ArrivedVia : v.Init;

    private static List<string> CoverageWarnings(LoadedCase c, AnalysisResult a)
    {
        var w = new List<string>();
        foreach (var x in a.Coverage.Where(x => x.StartsAfterPeriodStart))
            w.Add($"{Esc(x.Browser)} / {Esc(x.Profile)} history begins on {Esc(D(x.EarliestUtc!.Value))}, after the start of the review period.");
        var periodEnd = c.Info.EndUtc < c.Info.CollectedUtc ? c.Info.EndUtc : c.Info.CollectedUtc;
        foreach (var x in a.Coverage.Where(x => x.LatestUtc is { } l && l < periodEnd.AddDays(-2)))
            w.Add($"{Esc(x.Browser)} / {Esc(x.Profile)} has no history after {Esc(D(x.LatestUtc!.Value))}.");
        foreach (var x in a.Coverage.Where(x => x.LastClearedUtc is { } lc && lc >= c.Info.StartUtc.AddDays(-1)))
            w.Add($"{Esc(x.Browser)} / {Esc(x.Profile)} browsing data was cleared on {Esc(D(x.LastClearedUtc!.Value))}.");
        if (a.SignedInNoHistory.Count > 0)
            w.Add($"{Plural(a.SignedInNoHistory.Count, "day", "days")} with the account signed in but no browsing recorded.");
        if (a.Network is { NoHistory.Count: > 0 } n)
            w.Add($"{Plural(n.NoHistory.Count, "site appears", "sites appear")} in the network records with no browser history.");
        return w;
    }

    private static string EventLogText(CaseInfo i)
    {
        var e = i.EventLogs;
        if (e.Status == "Not requested") return "Not requested for this collection.";
        var srcs = string.Join(" ", e.Sources.Select(x => x.Error.Length > 0 ? $"{x.Name}: not read ({x.Error})." :
            $"{x.Name}: {x.Method.TrimEnd('.')}; {Num(x.Events)} relevant event(s); log reaches {(x.EarliestUtc is { } f ? T(f) : "-")} to {(x.LatestUtc is { } l ? T(l) : "-")}."));
        var matched = e.MatchedAccounts.Count > 0 ? $" Accounts matched: {string.Join(", ", e.MatchedAccounts)}." : "";
        return $"Windows sign-in, lock, sleep and start-up events. {srcs}{matched} {e.Note}".Trim();
    }

    private static string SignInTable(LoadedCase c)
    {
        // Per account: total time in each state within the review period.
        var start = c.Info.StartUtc;
        var end = c.Info.EndUtc < c.Info.CollectedUtc ? c.Info.EndUtc : c.Info.CollectedUtc;
        var rows = c.Info.Presence.Where(p => p.EndUtc > start && p.StartUtc < end)
            .GroupBy(p => (p.Account, p.State))
            .Select(g => (g.Key.Account, g.Key.State, Minutes: g.Sum(p => ((p.EndUtc < end ? p.EndUtc : end) - (p.StartUtc > start ? p.StartUtc : start)).TotalMinutes), Periods: g.Count()))
            .OrderBy(r => r.Account).ThenBy(r => Array.IndexOf(Interpretation.StateOrder, r.State)).ToList();
        return Table("num", ["Account", "Workstation state", "Total time in the review period", "Separate periods"],
            rows.Select(r => new[] { Esc(r.Account), Esc(r.State), NW(Span(TimeSpan.FromMinutes(r.Minutes))), Num(r.Periods) })) +
            "<p class=\"fineprint\">From the Windows event logs; the full timeline is shown in the records report. Periods before the oldest event in the log are not counted.</p>";
    }

    private static string Sig(string role, string name) => $"""
        <div class="sig"><p class="role">{Esc(role)}</p><p class="name">{(name.Trim().Length > 0 ? Esc(name) : "&nbsp;")}</p>
        <div class="lines"><span>Signature</span><span>Date</span></div></div>
        """;

    private static string Paras(string text) =>
        string.Concat(text.Replace("\r\n", "\n").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(p => $"<p>{Esc(p.Trim()).Replace("\n", "<br>")}</p>"));

    private static string Dur(TimeSpan t) => t.TotalMinutes < 1 ? "<1 min" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min" : $"{(int)t.TotalMinutes} min";

    private static string TargetName(string target) =>
        target.StartsWith("Remote computer ", StringComparison.Ordinal) ? target["Remote computer ".Length..].Split(' ')[0]
        : target.StartsWith("Local computer (", StringComparison.Ordinal) ? target["Local computer (".Length..].TrimEnd(')')
        : target.StartsWith("Disk image / folder: ", StringComparison.Ordinal) ? "the disk image or folder examined"
        : target;

    private static string PeriodText(CaseInfo i) => i.AllHistory
        ? "All history held by the browsers"
        : $"{ToLocal(i.StartUtc).ToString("d MMM yyyy HH:mm", Inv)} to {ToLocal(i.EndUtc).ToString("d MMM yyyy HH:mm", Inv)}" + (i.PeriodLabel.Length > 0 ? $" ({i.PeriodLabel})" : "");

    private static string PeakSlot(AnalysisResult a)
    {
        int bd = 0, bh = 0;
        for (int d = 0; d < 7; d++) for (int h = 0; h < 24; h++) if (a.WeekdayHour[d, h] > a.WeekdayHour[bd, bh]) (bd, bh) = (d, h);
        var dayTotals = Enumerable.Range(0, 7).Select(d => Enumerable.Range(0, 24).Sum(h => a.WeekdayHour[d, h])).ToArray();
        var peakDay = Array.IndexOf(dayTotals, dayTotals.Max());
        return $"{FullDay(peakDay)}s overall, and in the {bh:00}:00–{(bh + 1) % 24:00}:00 hour on {FullDay(bd)}s";
        static string FullDay(int d) => new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" }[d];
    }

    // ------------------------------------------------------------------ figures (single hue; tables carry the numbers)
    private const string Blue = "#2a78d6";
    private static readonly string[] Ramp = ["#cde2fb", "#9ec5f4", "#6da7ec", "#3987e5", "#256abf", "#184f95", "#0d366b"];
    // Evidence strength is ordinal, so it takes three steps of the same blue ramp: darker = stronger.
    private static readonly Dictionary<string, string> StrengthColor = new()
    {
        [Interpretation.Strong] = "#184f95", [Interpretation.Moderate] = "#6da7ec", [Interpretation.Weak] = "#cde2fb",
    };

    private static string DailyChart(AnalysisResult a, bool plain)
    {
        // One bar per day, or per week when the period is long; stacked by evidence strength.
        var first = a.Days[0].Date;
        var last = a.Days[^1].Date;
        var weekly = (last - first).TotalDays > 75;
        DateTime Bucket(DateTime local) => weekly ? local.Date.AddDays(-(((int)local.DayOfWeek + 6) % 7)) : local.Date;
        var counts = a.Presented.GroupBy(v => Bucket(v.Local))
            .ToDictionary(g => g.Key, g => Interpretation.StrengthOrder.Select(k => plain ? (k == Interpretation.Strong ? g.Count() : 0) : g.Count(v => v.Strength == k)).ToArray());
        var buckets = new List<(DateTime Start, int[] N)>();
        var start = Bucket(first);
        for (var d = start; d <= last; d = d.AddDays(weekly ? 7 : 1)) buckets.Add((d, counts.GetValueOrDefault(d) ?? [0, 0, 0]));

        const double W = 680, H = 170, L = 34, B = 22, T = 10;
        var max = Math.Max(1, buckets.Max(x => x.N.Sum()));
        var nice = NiceMax(max);
        var slot = (W - L) / buckets.Count;
        var bw = Math.Max(1.5, Math.Min(18, slot - 2));
        var svg = new StringBuilder($"<svg viewBox=\"0 0 {W} {H}\" class=\"chart\" role=\"img\" aria-label=\"Visits per {(weekly ? "week" : "day")}\">");
        foreach (var g in new[] { 0.0, 0.5, 1.0 })
        {
            var y = T + (H - B - T) * (1 - g);
            svg.Append($"<line x1=\"{L}\" x2=\"{W}\" y1=\"{y:0.#}\" y2=\"{y:0.#}\" class=\"{(g == 0 ? "base" : "grid")}\"/>");
            svg.Append($"<text x=\"{L - 6}\" y=\"{y + 3:0.#}\" class=\"ax\" text-anchor=\"end\">{(nice * g).ToString("N0", Inv)}</text>");
        }
        for (int k = 0; k < buckets.Count; k++)
        {
            var (bStart, n) = buckets[k];
            var x = L + k * slot + (slot - bw) / 2;
            var yBase = H - B;
            var total = n.Sum();
            var segs = n.Select((v, idx) => (v, idx)).Where(p => p.v > 0).ToList();
            for (int si = 0; si < segs.Count; si++)
            {
                var (v, idx) = segs[si];
                var h = Math.Max(1.2, (H - B - T) * v / nice);
                var top = si == segs.Count - 1;
                var y = yBase - h;
                var color = plain ? Blue : StrengthColor[Interpretation.StrengthOrder[idx]];
                var label = $"{bStart.ToString("d MMM yyyy", Inv)}: {v.ToString("N0", Inv)} {(plain ? "visits" : Interpretation.StrengthOrder[idx].ToLowerInvariant())} of {total.ToString("N0", Inv)}";
                var gapTop = top ? y : y + 0.8;   // a thin surface gap between stacked segments
                if (top)
                {
                    var r = Math.Min(Math.Min(4, bw / 2), h);
                    svg.Append($"<path d=\"M{x:0.##},{yBase:0.##}V{y + r:0.##}Q{x:0.##},{y:0.##} {x + r:0.##},{y:0.##}H{x + bw - r:0.##}Q{x + bw:0.##},{y:0.##} {x + bw:0.##},{y + r:0.##}V{yBase:0.##}Z\" fill=\"{color}\"{(color == "#cde2fb" ? " stroke=\"#9ec5f4\" stroke-width=\"0.5\"" : "")}><title>{label}</title></path>");
                }
                else
                    svg.Append($"<rect x=\"{x:0.##}\" y=\"{gapTop:0.##}\" width=\"{bw:0.##}\" height=\"{Math.Max(0.4, yBase - gapTop):0.##}\" fill=\"{color}\"{(color == "#cde2fb" ? " stroke=\"#9ec5f4\" stroke-width=\"0.5\"" : "")}><title>{label}</title></rect>");
                yBase = y;
            }
            var labelEvery = Math.Max(1, (int)Math.Ceiling(buckets.Count / 8.0));
            if (k % labelEvery == 0)
                svg.Append($"<text x=\"{x + bw / 2:0.#}\" y=\"{H - 6}\" class=\"ax\" text-anchor=\"middle\">{bStart.ToString("d MMM", Inv)}</text>");
        }
        svg.Append("</svg>");
        string Key(string k)
        {
            var outline = k == Interpretation.Weak ? ";box-shadow:inset 0 0 0 0.5pt #9ec5f4" : "";
            var n = Num(a.ByStrength[k]);
            return $"<i style=\"background:{StrengthColor[k]}{outline}\"></i><span>{k} ({n})</span>";
        }
        var legend = plain ? "" : "<div class=\"legend\">" + string.Concat(Interpretation.StrengthOrder.Select(Key)) + "</div>";
        return $"<figure><figcaption>Visits per {(weekly ? "week (weeks start Monday)" : "day")}{(plain ? "" : ", by evidence strength")}</figcaption>{svg}{legend}</figure>";
    }

    private static int NiceMax(int max)
    {
        var p = Math.Pow(10, Math.Floor(Math.Log10(max)));
        foreach (var m in new[] { 1, 2, 2.5, 5, 10 }) if (m * p >= max) return (int)(m * p);
        return max;
    }

    private static string Heatmap(AnalysisResult a)
    {
        var max = 0;
        for (int d = 0; d < 7; d++) for (int h = 0; h < 24; h++) max = Math.Max(max, a.WeekdayHour[d, h]);
        string Color(int v) => v == 0 ? "#f3f2ef" : Ramp[Math.Min(Ramp.Length - 1, (int)Math.Floor((double)(v - 1) / Math.Max(1, max) * Ramp.Length))];
        var sb = new StringBuilder("<figure><figcaption>Visits by weekday and hour of day (local time). Darker cells mean more visits; a dark underline marks working hours.</figcaption><table class=\"heat\"><thead><tr><th></th>");
        for (int h = 0; h < 24; h++) sb.Append($"<th>{(h % 3 == 0 ? h.ToString("00", Inv) : "")}</th>");
        sb.Append("<th class=\"tot\">Total</th></tr></thead><tbody>");
        for (int d = 0; d < 7; d++)
        {
            sb.Append($"<tr><th>{Weekdays[d]}</th>");
            var dow = (DayOfWeek)((d + 1) % 7);
            for (int h = 0; h < 24; h++)
            {
                var v = a.WeekdayHour[d, h];
                var work = a.Settings.Days.Contains(dow) && h >= a.Settings.Start.TotalHours - 0.001 && h + 1 <= a.Settings.End.TotalHours + 0.001;
                sb.Append($"<td class=\"{(work ? "wk" : "")}\" style=\"background:{Color(v)}\" title=\"{Weekdays[d]} {h:00}:00 – {v} visits\"></td>");
            }
            sb.Append($"<td class=\"tot\">{Enumerable.Range(0, 24).Sum(h => a.WeekdayHour[d, h]):N0}</td></tr>");
        }
        sb.Append("</tbody></table>");
        sb.Append("<div class=\"legend\"><span>Fewer</span>");
        sb.Append("<i style=\"background:#f3f2ef\"></i><span class=\"muted\">0</span>");
        for (int k = 0; k < Ramp.Length; k++)
        {
            var lo = (int)Math.Floor((double)k * max / Ramp.Length) + 1;
            var hi = (int)Math.Floor((double)(k + 1) * max / Ramp.Length);
            if (hi < lo) continue;
            sb.Append($"<i style=\"background:{Ramp[k]}\"></i><span class=\"muted\">{(lo == hi ? lo.ToString(Inv) : $"{lo}–{hi}")}</span>");
        }
        sb.Append("<span>More</span><span class=\"wkkey\"><b></b>Working hours</span></div></figure>");
        return sb.ToString();
    }

    private const string Css = """
        * { box-sizing: border-box; }
        html { -webkit-print-color-adjust: exact; print-color-adjust: exact; }
        body { font: 9.5pt/1.45 "Segoe UI", Arial, sans-serif; color: #1d2430; margin: 0; }
        h1 { font-size: 26pt; font-weight: 600; margin: 4pt 0 18pt; color: #10233f; }
        h2 { font-size: 13.5pt; font-weight: 600; color: #10233f; margin: 20pt 0 6pt; padding-bottom: 3pt; border-bottom: 1.5pt solid #10233f; break-after: avoid; }
        h3 { font-size: 10.5pt; font-weight: 600; margin: 12pt 0 4pt; break-after: avoid; }
        p { margin: 4pt 0 6pt; }
        b { font-weight: 600; }
        .muted { color: #5b6575; }
        .fineprint { font-size: 8pt; color: #5b6575; }
        table { width: 100%; border-collapse: collapse; margin: 4pt 0 8pt; font-size: 8.5pt; }
        th, td { text-align: left; vertical-align: top; padding: 3pt 5pt; border-bottom: 0.5pt solid #d9dee6; }
        thead th { background: #eef1f5; font-weight: 600; border-bottom: 1pt solid #b8c0cc; }
        tr { break-inside: avoid; }
        table.num td:not(:first-child) { font-variant-numeric: tabular-nums; }
        table.kv th { width: 26%; background: #f6f7f9; font-weight: 600; }
        table.kv thead { display: none; }
        table.scale td:first-child { width: 14%; }
        .nw { white-space: nowrap; }
        .url { font-family: Consolas, "Cascadia Mono", monospace; font-size: 7.5pt; word-break: break-all; }
        .q { font-weight: 600; }
        .st { display: inline-block; font-size: 7.5pt; font-weight: 600; padding: 0 5pt; border-radius: 6pt; white-space: nowrap; }
        .st-strong { background: #184f95; color: #fff; }
        .st-moderate { background: #d6e6fa; color: #10233f; }
        .st-weak { background: #fff; color: #5b6575; box-shadow: inset 0 0 0 0.6pt #9aa4b2; }
        table.searches td:nth-child(4) { width: 45%; }
        table.recs td:nth-child(4), table.recs td:nth-child(5) { word-break: break-word; }
        table.cite { table-layout: fixed; }
        table.cite td:nth-child(1), table.cite th:nth-child(1) { width: 9%; }
        table.cite td:nth-child(2), table.cite th:nth-child(2) { width: 11%; }
        table.cite td:nth-child(3), table.cite th:nth-child(3) { width: 10%; }
        table.cite td:nth-child(4), table.cite th:nth-child(4) { width: 26%; }
        table.cite td:nth-child(5), table.cite th:nth-child(5) { width: 17%; word-break: normal; overflow-wrap: break-word; }
        table.cite td:nth-child(6), table.cite th:nth-child(6) { width: 10%; }
        table.cite td:nth-child(7), table.cite th:nth-child(7) { width: 17%; }
        table.dl td:nth-child(3) { width: 24%; word-break: break-word; }
        table.dl td:nth-child(4) { width: 22%; }
        table.dl td:nth-child(5) { width: 16%; }
        .cover { break-after: page; padding-top: 1.2in; }
        .cover-band { display: inline-block; background: #8a1c1c; color: #fff; font-weight: 700; letter-spacing: .2em; font-size: 10pt; padding: 4pt 12pt; }
        .kicker { margin-top: 28pt; text-transform: uppercase; letter-spacing: .12em; font-size: 9pt; color: #5b6575; }
        table.cover-meta { width: 75%; font-size: 10.5pt; margin-top: 10pt; }
        table.cover-meta th { width: 32%; color: #5b6575; font-weight: 400; background: none; }
        table.cover-meta td { font-weight: 600; }
        .cover-note { margin-top: 36pt; width: 75%; font-size: 8.5pt; color: #5b6575; border-left: 2pt solid #8a1c1c; padding-left: 8pt; }
        ul.summary li { margin: 3pt 0; }
        ul.summary li.warnli { color: #7a4a00; }
        ul.tight li, ol.tight li { margin: 2pt 0; }
        .examiner { border-left: 2pt solid #2a78d6; background: #f4f8fd; padding: 6pt 10pt; margin: 8pt 0; break-inside: avoid; }
        .examiner .label, .alt .label { font-size: 8pt; font-weight: 600; color: #256abf; text-transform: uppercase; letter-spacing: .06em; margin: 0 0 2pt; }
        .alt { border-left: 2pt solid #9ec5f4; padding: 2pt 10pt; margin: 6pt 0; }
        .warn { background: #fff7e0; border-left: 2pt solid #b7791f; padding: 4pt 8pt; font-size: 8.5pt; }
        .tiles { display: grid; grid-template-columns: repeat(6, 1fr); gap: 6pt; margin: 6pt 0 10pt; }
        .tile { border: 0.5pt solid #d9dee6; border-radius: 4pt; padding: 6pt 8pt; break-inside: avoid; }
        .tile .v { font-size: 15pt; font-weight: 600; color: #10233f; }
        .tile .l { font-size: 7.5pt; color: #5b6575; }
        figure { margin: 6pt 0 10pt; break-inside: avoid; }
        figcaption { font-size: 8.5pt; font-weight: 600; margin-bottom: 4pt; }
        svg.chart { width: 100%; height: auto; }
        svg .grid { stroke: #e6e9ee; stroke-width: 0.6; }
        svg .base { stroke: #8a93a3; stroke-width: 0.8; }
        svg .ax { font: 7pt "Segoe UI", Arial, sans-serif; fill: #5b6575; }
        table.heat { table-layout: fixed; font-size: 7pt; border-collapse: separate; border-spacing: 1.5pt; }
        table.heat th { background: none; border: 0; padding: 0 2pt; font-weight: 400; color: #5b6575; text-align: center; }
        table.heat tbody th { text-align: left; width: 28pt; }
        table.heat td { height: 12pt; border: 0; padding: 0; border-radius: 1.5pt; }
        table.heat td.wk { box-shadow: inset 0 -1.5pt 0 #10233f; }
        table.heat .tot { width: 34pt; text-align: right; color: #1d2430; background: none !important; }
        .legend { display: flex; align-items: center; gap: 4pt; flex-wrap: wrap; font-size: 7.5pt; margin-top: 3pt; }
        .legend i { display: inline-block; width: 12pt; height: 9pt; border-radius: 1.5pt; }
        .legend .wkkey { margin-left: 12pt; display: inline-flex; align-items: center; gap: 4pt; }
        .legend .wkkey b { display: inline-block; width: 12pt; height: 9pt; box-shadow: inset 0 -1.5pt 0 #10233f; background: #e6e9ee; border-radius: 1.5pt; }
        table.cat td:nth-child(4) { width: 28%; }
        .barcell { display: block; height: 8pt; }
        .bar { display: block; height: 8pt; background: #2a78d6; border-radius: 0 2pt 2pt 0; }
        .obs { margin-bottom: 10pt; }
        .obs > h3, .obs > p { break-after: avoid; }
        .sigs { display: grid; grid-template-columns: 1fr; gap: 18pt; margin-top: 8pt; break-inside: avoid; }
        .sig .role { font-size: 8pt; text-transform: uppercase; letter-spacing: .08em; color: #5b6575; margin: 0; }
        .sig .name { font-size: 10.5pt; font-weight: 600; margin: 2pt 0 22pt; min-height: 12pt; }
        .sig .lines { display: grid; grid-template-columns: 2fr 1fr; gap: 24pt; }
        .sig .lines span { border-top: 0.75pt solid #1d2430; padding-top: 2pt; font-size: 7.5pt; color: #5b6575; }
        .endnote { margin-top: 24pt; font-size: 7.5pt; color: #8a93a3; text-align: center; }
        """;
}
