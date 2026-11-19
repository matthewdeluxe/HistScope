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

    public static SummaryOutput Generate(LoadedCase c, AnalysisSettings s, bool pdf = true, Action<string>? log = null)
    {
        void Log(string m) { c.Audit(m); log?.Invoke(m); }
        var a = AnalysisResult.Compute(c, s);
        Log($"SUMMARY started: {a.Visits} visits analyzed; working hours {s.DescribeHours()}; session gap {s.SessionGapMinutes} min; " +
            $"categories v{a.Categorizer.ListVersion} + {s.CompanyDomains.Count} company, {s.HrDomains.Count} HR, {s.CustomCategories.Count} custom rule(s); " +
            $"{c.Notes.Observations.Count} observation(s)");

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
    private static void WriteCsvs(string dir, LoadedCase c, AnalysisResult a)
    {
        static string Row(params object?[] f) => string.Join(",", f.Select(x =>
        {
            var s = Convert.ToString(x, Inv) ?? "";
            return s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        })) + "\r\n";
        var bom = new UTF8Encoding(true);

        var sb = new StringBuilder(Row("Record", "Local time", "Engine", "Query", "Repeats within 5 min", "Initiation", "Browser / profile"));
        foreach (var q in a.Searches) sb.Append(Row(q.FirstId, LocalStr(q.Utc), q.Engine, q.Query, q.Repeats, q.Init, q.Browser));
        File.WriteAllText(Path.Combine(dir, "searches.csv"), sb.ToString(), bom);

        sb = new StringBuilder(Row("Session", "Start (local)", "End (local)", "Minutes", "Visits", "User actions", "Top domains", "First record", "Last record"));
        foreach (var x in a.Sessions)
            sb.Append(Row(x.Number, LocalStr(x.StartUtc), LocalStr(x.EndUtc), Math.Round(x.Length.TotalMinutes, 1), x.Visits, x.UserActions,
                          string.Join("; ", x.TopDomains.Select(t => $"{t.Domain} ({t.Visits})")), x.FirstId, x.LastId));
        File.WriteAllText(Path.Combine(dir, "sessions.csv"), sb.ToString(), bom);

        sb = new StringBuilder(Row("Domain", "Category", "Visits", "Percent of visits", "User actions", "First seen (local)", "Last seen (local)"));
        foreach (var d in a.Domains)
            sb.Append(Row(d.Domain, d.Category, d.Visits, Pct(d.Visits, a.Visits), d.UserActions, LocalStr(d.FirstUtc), LocalStr(d.LastUtc)));
        File.WriteAllText(Path.Combine(dir, "domains.csv"), sb.ToString(), bom);

        sb = new StringBuilder(Row("Record", "Local time", "Domain", "Category", "Initiation", "Origin", "Within working hours"));
        foreach (var v in c.Visits)
            sb.Append(Row(v.Id, v.LocalText, v.Domain, a.CategoryById[v.Id], v.Init, v.Origin, a.Settings.IsWorkingTime(v.Local) ? "Yes" : "No"));
        File.WriteAllText(Path.Combine(dir, "visit_categories.csv"), sb.ToString(), bom);
    }

    // ------------------------------------------------------------------ helpers
    private static string Pct(int n, int total) => total == 0 ? "0%" : (100.0 * n / total).ToString(n * 1000 < total && n > 0 ? "0.0" : "0", Inv) + "%";
    private static string Num(int n) => n.ToString("N0", Inv);
    private static string D(DateTime utc) => ToLocal(utc).ToString("d MMMM yyyy", Inv);
    private static string T(DateTime utc) => ToLocal(utc).ToString("yyyy-MM-dd HH:mm", Inv);
    private static string NW(string s) => $"<span class=\"nw\">{Esc(s)}</span>";
    private static string Plural(int n, string one, string many) => $"{Num(n)} {(n == 1 ? one : many)}";
    private static string CssString(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ") + "\"";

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
        var visitsById = c.Visits.ToDictionary(v => v.Id);
        var now = DateTime.UtcNow;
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
              review. It states what browser records show. It does not determine intent, conduct, or whether any policy was
              breached. Distribute only to those with a need to know.</p>
            </section>
            """);

        // ---------------- 1. executive summary
        var top3 = a.Categories.Where(x => x.Category != Categorizer.Uncategorized).Take(3).ToList();
        var uncat = a.Categories.FirstOrDefault(x => x.Category == Categorizer.Uncategorized)?.Visits ?? 0;
        var peak = PeakSlot(a);
        b.Append("<h2>1. Executive summary</h2>");
        if (a.Visits == 0)
        {
            b.Append($"<p>No browser visits were recorded on {Esc(i.Target)} for the accounts and period reviewed. " +
                     $"{(c.Downloads.Count > 0 ? $"{Plural(c.Downloads.Count, "download was", "downloads were")} recorded." : "")}</p>");
        }
        else
        {
            b.Append("<ul class=\"summary\">");
            b.Append($"<li>Between <b>{Esc(D(a.FirstUtc!.Value))}</b> and <b>{Esc(D(a.LastUtc!.Value))}</b>, the browser databases for " +
                     $"{Esc(string.Join(", ", i.Accounts))} on {Esc(TargetName(i.Target))} recorded <b>{Plural(a.Visits, "visit", "visits")}</b> to " +
                     $"{Plural(a.Domains.Count, "website", "different websites")} on {Plural(a.Days.Count, "day", "days")}" +
                     $"{(c.Downloads.Count > 0 ? $", and {Plural(c.Downloads.Count, "download", "downloads")}" : "")}.</li>");
            b.Append($"<li><b>{Num(a.UserActions)}</b> visits ({Pct(a.UserActions, a.Visits)}) were recorded as direct user actions " +
                     $"(typed addresses, bookmarks, form submissions or searches). {Num(a.RedirectOrAutomatic)} ({Pct(a.RedirectOrAutomatic, a.Visits)}) " +
                     $"were redirects or automatic loads, which are not evidence of deliberate browsing. The remaining {Num(a.Undetermined)} were " +
                     "links or reloads, which the browser does not record as either.</li>");
            if (a.Synced > 0)
                b.Append($"<li><b>{Num(a.Synced)}</b> visits were synced from another device signed in to the same browser account; they did " +
                         "not take place on the computer examined.</li>");
            if (top3.Count > 0)
                b.Append($"<li>The most visited site categories were {string.Join(", ", top3.Select(x => $"{Esc(x.Category)} ({Pct(x.Visits, a.Visits)})"))}. " +
                         (uncat > 0 ? $"{Pct(uncat, a.Visits)} of visits were to sites not on the category list." : "Every visit matched a site category.") + "</li>");
            b.Append($"<li>{Num(a.OutsideHours)} visits ({Pct(a.OutsideHours, a.Visits)}) fell outside the working hours set for this review " +
                     $"({Esc(s.DescribeHours())}). Activity was highest on {peak}.</li>");
            b.Append($"<li>{Plural(a.Searches.Count, "search query was", "search queries were")} recorded (Section 6).</li>");
            b.Append(notes.Observations.Count > 0
                ? $"<li>The examiner recorded {Plural(notes.Observations.Count, "observation", "observations")} (Section 8).</li>"
                : "<li>The examiner recorded no observations.</li>");
            b.Append("</ul>");
        }
        if (notes.ExaminerSummary.Trim().Length > 0)
            b.Append($"<div class=\"examiner\"><p class=\"label\">Examiner's summary (written by {Esc(i.Examiner)})</p>{Paras(notes.ExaminerSummary)}</div>");
        b.Append("<p class=\"fineprint\">Figures in this summary are calculated by HistScope from the collected records. They describe recorded browser activity only.</p>");

        // ---------------- 2. scope and methodology
        b.Append("<h2>2. Scope and methodology</h2>");
        b.Append(Table("kv", ["Item", "Detail"], new[]
        {
            new[] { "Purpose", Esc(i.Purpose.Length > 0 ? i.Purpose : "(not stated)") },
            new[] { "Authorization", Esc(i.Authorization) },
            new[] { "Evidence source", Esc($"Browser history databases (Chromium-based browsers: History; Firefox-based browsers: places.sqlite) for {i.Target}") },
            new[] { "Windows accounts", Esc(string.Join(", ", i.Accounts)) },
            new[] { "Review period", Esc(PeriodText(i)) },
            new[] { "Collected", Esc($"{LocalStr(i.CollectedUtc)} by {i.Operator} on {i.Workstation} using HistScope {i.ToolVersion}") },
            new[] { "Evidence integrity", Esc($"{i.EvidenceVerified} of {i.EvidenceFiles} database files copied and verified by SHA-256 before analysis; originals were not modified. Hashes: evidence_manifest.json, report_hashes.txt.") },
            new[] { "Privacy exclusions", Esc(i.ExcludeDomains.Count > 0 ? $"{string.Join(", ", i.ExcludeDomains)}: {Plural(i.Withheld, "record", "records")} withheld and not analyzed" : "None") },
            new[] { "Working hours used", Esc(s.DescribeHours() + " (examiner's local time)") },
            new[] { "Site categories", Esc($"HistScope category list {a.Categorizer.ListVersion}, plus {s.CompanyDomains.Count} company and {s.HrDomains.Count} HR domain(s) and {s.CustomCategories.Count} custom rule(s) set by the examiner") },
            new[] { "Detailed records", Esc($"{i.RecordsReport} (every record, searchable), visits.csv, downloads.csv, analysis\\*.csv") },
        }));
        if (i.Sources.Count > 0)
        {
            b.Append("<h3>Browser profiles examined</h3>");
            b.Append(Table("num", ["Account", "Browser", "Profile", "Signed-in account", "Visits", "Downloads", "Status"],
                i.Sources.Select(x => new[] { Esc(x.Account), Esc(x.Browser), Esc(x.Profile), Esc(x.SignedIn.Length > 0 ? x.SignedIn : "-"), Num(x.Visits), Num(x.Downloads), Esc(x.Status) })));
        }
        if (i.Errors.Count > 0)
            b.Append($"<p class=\"warn\"><b>Collection warnings:</b> {Esc(string.Join(" ", i.Errors))}</p>");
        b.Append("""
            <h3>Limitations of browser-history evidence</h3>
            <ul class="tight">
              <li>A record shows that a page loaded in a browser profile, not who was at the keyboard or why the page loaded.</li>
              <li>Pages can load without a deliberate choice: redirects, pop-ups, advertisements, embedded content and restored sessions.</li>
              <li>Private / InPrivate / Incognito browsing, cleared history, unsupported browsers and other devices are not captured. Absence of a record is not absence of activity.</li>
              <li>Times come from the computer's clock. Recorded visit durations include time a tab sat open in the background and are not used in this report.</li>
              <li>Site categories describe the website, not the purpose of the visit. A category does not indicate whether a visit was permitted.</li>
            </ul>
            """);

        // ---------------- 3. activity analysis
        b.Append("<h2>3. Activity analysis</h2>");
        b.Append("<div class=\"tiles\">");
        foreach (var (label, val) in new[]
        {
            ("Visits", Num(a.Visits)), ("Days with activity", Num(a.Days.Count)), ("Websites", Num(a.Domains.Count)),
            ("Direct user actions", Pct(a.UserActions, a.Visits)), ("Outside working hours", Pct(a.OutsideHours, a.Visits)),
            ("Browsing sessions", Num(a.Sessions.Count)),
        }) b.Append($"<div class=\"tile\"><div class=\"v\">{val}</div><div class=\"l\">{Esc(label)}</div></div>");
        b.Append("</div>");
        if (a.Visits > 0)
        {
            b.Append(DailyChart(a));
            b.Append(Heatmap(a));
            b.Append($"""
                <h3>Working hours</h3>
                {Table("num", ["", "Visits", "Share", "Direct user actions"], new[]
                {
                    new[] { "Within working hours", Num(a.Visits - a.OutsideHours), Pct(a.Visits - a.OutsideHours, a.Visits), Num(a.UserActions - a.OutsideHoursUserActions) },
                    new[] { "Outside working hours", Num(a.OutsideHours), Pct(a.OutsideHours, a.Visits), Num(a.OutsideHoursUserActions) },
                })}
                <p class="fineprint">Working hours as set for this review: {Esc(s.DescribeHours())}. Breaks, flexible schedules and approved
                overtime are not known to HistScope; activity outside these hours is shown as a fact, not as an exception.</p>
                """);
        }

        // ---------------- 4. categories
        b.Append("<h2>4. Activity by site category</h2>");
        if (a.Categories.Count > 0)
        {
            var maxC = a.Categories.Max(x => x.Visits);
            b.Append(Table("num cat", ["Category", "Visits", "Share", "", "Direct user actions", "Websites"],
                a.Categories.Select(x => new[] { Esc(x.Category), Num(x.Visits), Pct(x.Visits, a.Visits), Bar(x.Visits, maxC), Num(x.UserActions), Num(x.Domains) })));
        }
        b.Append("<p class=\"fineprint\">Categories come from a fixed list of known websites plus the company and HR domains set by the examiner. " +
                 "They describe the site, not the reason for a visit. \"Uncategorized\" means no rule matched; it is not a finding.</p>");

        // ---------------- 5. top domains
        b.Append("<h2>5. Most visited websites</h2>");
        var topD = a.Domains.Take(25).ToList();
        b.Append(Table("num", ["#", "Website", "Category", "Visits", "Share", "Direct user actions", "First seen", "Last seen"],
            topD.Select((d, n) => new[] { (n + 1).ToString(Inv), Esc(d.Domain), Esc(d.Category), Num(d.Visits), Pct(d.Visits, a.Visits), Num(d.UserActions), NW(T(d.FirstUtc)), NW(T(d.LastUtc)) })));
        if (a.Domains.Count > topD.Count)
            b.Append($"<p class=\"fineprint\">Top {topD.Count} of {Num(a.Domains.Count)} websites shown. All websites: analysis\\domains.csv.</p>");

        // ---------------- 6. searches
        b.Append("<h2>6. Searches</h2>");
        if (a.Searches.Count == 0) b.Append("<p>No search queries were recognized in the recorded visits.</p>");
        else
        {
            const int cap = 400;
            b.Append("<p>Search terms recovered from search-engine and site-search result addresses, in time order. Repeated result pages for the same " +
                     "query within five minutes are counted once.</p>");
            b.Append(Table("searches", ["Record", "Local time", "Where", "Search terms", "Initiation"],
                a.Searches.Take(cap).Select(q => new[] { Esc(q.FirstId), NW(T(q.Utc)), NW(q.Engine), $"<span class=\"q\">{Esc(q.Query)}</span>" + (q.Repeats > 1 ? $" <span class=\"muted\">×{q.Repeats}</span>" : ""), NW(q.Init) })));
            if (a.Searches.Count > cap) b.Append($"<p class=\"fineprint\">First {cap} of {Num(a.Searches.Count)} shown. All searches: analysis\\searches.csv.</p>");
        }

        // ---------------- 7. notable activity
        b.Append("<h2>7. Notable activity</h2><p class=\"fineprint\">Selected by fixed rules (largest volumes, company systems, scope terms), not by judgment.</p>");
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
            b.Append(Table("num", ["Start", "End", "Length", "Visits", "Direct user actions", "Main websites", "Records"],
                big.Select(x => new[] { NW(T(x.StartUtc)), Esc(ToLocal(x.EndUtc).ToString("HH:mm", Inv)), NW(Dur(x.Length)), Num(x.Visits), Num(x.UserActions),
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
            var hits = c.Visits.Where(v => v.Match.Count > 0).ToList();
            b.Append($"<h3>Scope-term matches</h3><p>Terms set at collection: {Esc(string.Join(", ", i.Terms))}. " +
                     $"{Plural(hits.Count, "visit contains", "visits contain")} one or more of them in the address or title.</p>");
            if (hits.Count > 0)
                b.Append(Table("recs", ["Record", "Local time", "Title", "Address", "Initiation", "Term"],
                    hits.Take(60).Select(v => new[] { Esc(v.Id), NW(T(v.Utc)), Esc(v.Title), $"<span class=\"url\">{Esc(v.Url)}</span>", NW(v.Init), Esc(string.Join(", ", v.Match)) })));
            if (hits.Count > 60) b.Append($"<p class=\"fineprint\">First 60 of {Num(hits.Count)} shown; all are in visits.csv.</p>");
        }
        b.Append("<h3>Downloads</h3>");
        b.Append(c.Downloads.Count == 0 ? "<p>No downloads were recorded in the review period.</p>"
            : Table("recs", ["Record", "Local time", "Saved as", "Downloaded from", "State"],
                c.Downloads.Take(100).Select(d => new[] { Esc(d.Id), NW(T(d.Utc)), Esc(d.File), $"<span class=\"url\">{Esc(d.Url)}</span>", NW(d.State) })));

        // ---------------- 8. observations
        b.Append("<h2>8. Examiner's observations</h2>");
        if (notes.Observations.Count == 0)
            b.Append("<p>The examiner recorded no observations.</p>");
        else
        {
            b.Append($"<p class=\"fineprint\">Written by {Esc(i.Examiner)}. Each observation cites the records it relies on; every cited record is reproduced " +
                     "as stored, with how the browser recorded the visit.</p>");
            var n = 0;
            foreach (var o in notes.Observations)
            {
                n++;
                b.Append($"<div class=\"obs\"><h3>Observation {n}</h3>{Paras(o.Text)}");
                var cited = o.Records.Select(id => visitsById.TryGetValue(id, out var v) ? v : null).ToList();
                b.Append(Table("recs", ["Record", "Local time", "Browser / profile", "Title", "Address", "Initiation", "Origin"],
                    o.Records.Zip(cited).Select(p => p.Second is { } v
                        ? new[] { Esc(v.Id), NW(T(v.Utc)), Esc($"{v.Browser} / {v.Profile}"), Esc(v.Title), $"<span class=\"url\">{Esc(v.Url)}</span>", Esc(v.Nav) + "<br>" + NW(v.Init), Esc(v.Origin) }
                        : new[] { Esc(p.First), "", "", "<i>Record not found in this collection</i>", "", "", "" })));
                b.Append("</div>");
            }
        }

        // ---------------- 9. recommendations
        b.Append($"""
            <h2>9. Recommendations</h2>
            <ol class="tight">
              <li>Retain the collection folder for reference {Esc(i.Reference)} unchanged, including the evidence copies, audit log and hash files,
                  for the period your records policy requires.</li>
              <li>Where any recorded activity is material to a decision, correlate it with other records (computer sign-in and lock times,
                  badge or attendance records, network or proxy logs) to establish who was using the account at those times.</li>
              <li>Give the employee an opportunity to explain the recorded activity before any conclusions are drawn.</li>
              <li>Obtain separate authorization before reviewing other periods, accounts or devices.</li>
              <li>Limit distribution of this report to those with a need to know, and store it with other confidential HR records.</li>
            </ol>
            """);

        // ---------------- 10. conclusion
        b.Append("<h2>10. Conclusion</h2>");
        b.Append(a.Visits == 0
            ? $"<p>For the accounts and period reviewed, no browser visits were recorded on {Esc(TargetName(i.Target))}.</p>"
            : $"<p>For the accounts and period reviewed, the browser databases on {Esc(TargetName(i.Target))} recorded {Plural(a.Visits, "visit", "visits")} " +
              $"between {Esc(D(a.FirstUtc!.Value))} and {Esc(D(a.LastUtc!.Value))}, of which {Pct(a.UserActions, a.Visits)} were recorded as direct user actions. " +
              $"{(notes.Observations.Count switch { 0 => "", 1 => "The examiner's observation is set out in Section 8.", var n => $"The examiner's {n} observations are set out in Section 8." })}</p>");
        b.Append("<p>This report sets out what the browser databases recorded. It does not establish who was using the computer at a given time, " +
                 "why any page was visited, or whether any policy was breached. Those determinations rest with the reviewing HR officials, " +
                 "taking into account the employee's account of the activity and other available records.</p>");

        // ---------------- 11. signatures
        b.Append($"""
            <h2>11. Signatures</h2>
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

    private static string DailyChart(AnalysisResult a)
    {
        // One bar per day, or per week when the period is long.
        var first = a.Days[0].Date;
        var last = a.Days[^1].Date;
        var weekly = (last - first).TotalDays > 75;
        var byDay = a.Days.ToDictionary(d => d.Date, d => d.Visits);
        var buckets = new List<(DateTime Start, int Visits)>();
        if (weekly)
        {
            var start = first.AddDays(-(((int)first.DayOfWeek + 6) % 7));
            for (var w = start; w <= last; w = w.AddDays(7))
                buckets.Add((w, Enumerable.Range(0, 7).Sum(k => byDay.GetValueOrDefault(w.AddDays(k)))));
        }
        else for (var d = first; d <= last; d = d.AddDays(1)) buckets.Add((d, byDay.GetValueOrDefault(d)));

        const double W = 680, H = 170, L = 34, B = 22, T = 10;
        var max = Math.Max(1, buckets.Max(x => x.Visits));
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
            var (start, v) = buckets[k];
            var x = L + k * slot + (slot - bw) / 2;
            if (v > 0)
            {
                var h = Math.Max(1.5, (H - B - T) * v / nice);
                var y = H - B - h;
                var r = Math.Min(Math.Min(4, bw / 2), h);
                svg.Append($"<path d=\"M{x:0.##},{H - B:0.##}V{y + r:0.##}Q{x:0.##},{y:0.##} {x + r:0.##},{y:0.##}H{x + bw - r:0.##}Q{x + bw:0.##},{y:0.##} {x + bw:0.##},{y + r:0.##}V{H - B:0.##}Z\" fill=\"{Blue}\"><title>{start.ToString("d MMM yyyy", Inv)}: {v.ToString("N0", Inv)} visits</title></path>");
            }
            var labelEvery = Math.Max(1, (int)Math.Ceiling(buckets.Count / 8.0));
            if (k % labelEvery == 0)
                svg.Append($"<text x=\"{x + bw / 2:0.#}\" y=\"{H - 6}\" class=\"ax\" text-anchor=\"middle\">{start.ToString("d MMM", Inv)}</text>");
        }
        svg.Append("</svg>");
        return $"<figure><figcaption>Visits per {(weekly ? "week (weeks start Monday)" : "day")}, all initiation types</figcaption>{svg}</figure>";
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
        // Legend: the ramp with its value ranges.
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
        .nw { white-space: nowrap; }
        .url { font-family: Consolas, "Cascadia Mono", monospace; font-size: 7.5pt; word-break: break-all; }
        .q { font-weight: 600; }
        table.searches td:nth-child(4) { width: 55%; }
        table.recs td:nth-child(4), table.recs td:nth-child(5) { word-break: break-word; }
        .cover { break-after: page; padding-top: 1.2in; }
        .cover-band { display: inline-block; background: #8a1c1c; color: #fff; font-weight: 700; letter-spacing: .2em; font-size: 10pt; padding: 4pt 12pt; }
        .kicker { margin-top: 28pt; text-transform: uppercase; letter-spacing: .12em; font-size: 9pt; color: #5b6575; }
        table.cover-meta { width: 75%; font-size: 10.5pt; margin-top: 10pt; }
        table.cover-meta th { width: 32%; color: #5b6575; font-weight: 400; background: none; }
        table.cover-meta td { font-weight: 600; }
        .cover-note { margin-top: 36pt; width: 75%; font-size: 8.5pt; color: #5b6575; border-left: 2pt solid #8a1c1c; padding-left: 8pt; }
        ul.summary li { margin: 3pt 0; }
        ul.tight li, ol.tight li { margin: 2pt 0; }
        .examiner { border-left: 2pt solid #2a78d6; background: #f4f8fd; padding: 6pt 10pt; margin: 8pt 0; break-inside: avoid; }
        .examiner .label { font-size: 8pt; font-weight: 600; color: #256abf; text-transform: uppercase; letter-spacing: .06em; margin: 0 0 2pt; }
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
        table.cat td:nth-child(4) { width: 34%; }
        .barcell { display: block; height: 8pt; }
        .bar { display: block; height: 8pt; background: #2a78d6; border-radius: 0 2pt 2pt 0; }
        .obs { break-inside: avoid-page; margin-bottom: 10pt; }
        .sigs { display: grid; grid-template-columns: 1fr; gap: 18pt; margin-top: 8pt; break-inside: avoid; }
        .sig .role { font-size: 8pt; text-transform: uppercase; letter-spacing: .08em; color: #5b6575; margin: 0; }
        .sig .name { font-size: 10.5pt; font-weight: 600; margin: 2pt 0 22pt; min-height: 12pt; }
        .sig .lines { display: grid; grid-template-columns: 2fr 1fr; gap: 24pt; }
        .sig .lines span { border-top: 0.75pt solid #1d2430; padding-top: 2pt; font-size: 7.5pt; color: #5b6575; }
        .endnote { margin-top: 24pt; font-size: 7.5pt; color: #8a93a3; text-align: center; }
        """;
}
