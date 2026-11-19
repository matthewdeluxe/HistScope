using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.Data.Sqlite;

namespace HistScope.Core;

/// <summary>Runs a complete collection: acquire, parse, scope, and write the case folder.</summary>
public static class Engine
{
    public const string Version = "2.2.0";

    private static readonly HashSet<string> SkipProfiles =
        new(StringComparer.OrdinalIgnoreCase) { "public", "default", "default user", "all users", "defaultapppool" };

    /// <summary>Profile folders under a Users folder, excluding system profiles. Used by front ends to offer a pick list.</summary>
    public static List<string> ListProfiles(string usersRoot) =>
        Directory.GetDirectories(usersRoot).Select(Path.GetFileName).OfType<string>()
                 .Where(n => !SkipProfiles.Contains(n)).Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The Users folder an options object points at.</summary>
    public static (string Root, string Description) ResolveRoot(CollectionOptions o)
    {
        if (!string.IsNullOrWhiteSpace(o.Root)) return (o.Root, "Disk image / folder: " + o.Root);
        var c = (o.Computer ?? "").Trim().TrimStart('\\');
        var local = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "", ".", "localhost", "127.0.0.1", Environment.MachineName, System.Net.Dns.GetHostName() };
        if (local.Contains(c))
        {
            var drive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
            return (drive + "\\Users", $"Local computer ({System.Net.Dns.GetHostName()})");
        }
        return ($@"\\{c}\{o.Share}\Users", $@"Remote computer {c} (\\{c}\{o.Share})");
    }

    public static CollectionResult Run(CollectionOptions o, Action<string>? log = null)
    {
        // ---- validate and resolve the period
        if (string.IsNullOrWhiteSpace(o.Subject)) throw new HistScopeException("The employee under review is required.");
        if (string.IsNullOrWhiteSpace(o.Examiner)) throw new HistScopeException("The examiner's name is required.");
        if (string.IsNullOrWhiteSpace(o.Authorization)) throw new HistScopeException("The authorization is required.");
        if (!o.AllUsers && o.Users.Count == 0) throw new HistScopeException("Choose the user profile(s) to examine, or all users.");

        DateTime start, end;
        string periodLabel;
        var now = DateTime.UtcNow;
        if (o.AllHistory)
        {
            (start, end, periodLabel) = (Util.UnixEpoch, now.AddMinutes(1), "All history held by the browsers");
        }
        else if (o.Days is { } days)
        {
            if (days <= 0) throw new HistScopeException("The number of days must be positive.");
            end = now.AddMinutes(1);
            start = end - TimeSpan.FromDays(days) - TimeSpan.FromMinutes(1);
            periodLabel = $"Last {days.ToString("0.######", Util.Inv)} day(s)";
        }
        else if (!string.IsNullOrWhiteSpace(o.From))
        {
            start = Util.ParseWhen(o.From);
            end = string.IsNullOrWhiteSpace(o.To) ? now.AddMinutes(1) : Util.ParseWhen(o.To, end: true);
            periodLabel = "";
        }
        else throw new HistScopeException("Choose how much history to pull.");
        if (end <= start) throw new HistScopeException("The review period end must be after its start.");

        var terms = Normalize(o.Terms);
        var exclude = Normalize(o.ExcludeDomains);

        // ---- collect
        var startedLocal = DateTime.Now;
        var caseId = o.CaseId.Trim();
        var reference = caseId.Length > 0 ? caseId : "HS-" + startedLocal.ToString("yyyyMMdd-HHmmss", Util.Inv);
        var cx = new CaseContext(o.OutDir, caseId.Length > 0 ? caseId : o.Subject.Trim(), startedLocal, log);
        var op = Environment.UserName;
        var ws = System.Net.Dns.GetHostName();
        cx.Log($"START HistScope {Version} reference={reference} subject={o.Subject.Trim()} examiner={o.Examiner} operator={op} workstation={ws}");
        cx.Log($"AUTHORIZATION {o.Authorization}");
        cx.Log($"SCOPE {Util.Iso(start)}Z to {Util.Iso(end)}Z users={(o.AllUsers ? "ALL" : string.Join(",", o.Users))} " +
               $"terms=[{string.Join(", ", terms.Select(t => $"'{t}'"))}] exclusions={exclude.Count} rule(s)");

        var (visits, downloads, sources, target, accounts) = Collect(o, cx, start, end);
        var withheld = ApplyScope(ref visits, ref downloads, terms, exclude);
        cx.Log($"IN SCOPE {visits.Count} visits, {downloads.Count} downloads; {withheld} withheld by exclusion rules");

        // ---- outputs
        WriteCsvJson(cx, visits, downloads);
        File.WriteAllText(Path.Combine(cx.Dir, "evidence_manifest.json"), ManifestJson(cx.Manifest), new UTF8Encoding(false));
        var meta = new ReportMeta(reference, caseId.Length == 0, target, accounts, start, end, periodLabel, terms, exclude,
                                  DateTime.UtcNow, op, ws);
        var report = ReportBuilder.Build(cx, o, meta, visits, downloads, sources, withheld);
        CaseFile.Write(cx.Dir, new CaseInfo
        {
            Reference = reference, ReferenceAssigned = caseId.Length == 0, Subject = o.Subject.Trim(), Examiner = o.Examiner.Trim(),
            Authorization = o.Authorization.Trim(), Purpose = o.Purpose.Trim(), Target = target, Accounts = accounts,
            PeriodLabel = periodLabel, AllHistory = o.AllHistory, StartUtc = start, EndUtc = end, Terms = terms,
            ExcludeDomains = exclude, Withheld = withheld, CollectedUtc = meta.Collected, Operator = op, Workstation = ws,
            Sources = sources.Select(s => new CaseSource
            {
                Account = s.Account, Browser = s.Browser, Profile = s.Profile, SignedIn = s.SignedIn,
                Visits = s.Visits, Downloads = s.Downloads, Status = s.Status,
            }).ToList(),
            Errors = [.. cx.Errors],
            EvidenceFiles = cx.Manifest.Count(m => m.Error is null),
            EvidenceVerified = cx.Manifest.Count(m => m.CopyVerified == true),
            RecordsReport = Path.GetFileName(report),
        });

        var sb = new StringBuilder();
        foreach (var name in new[] { Path.GetFileName(report), "visits.csv", "downloads.csv", "records.json", "evidence_manifest.json", "case.json" })
        {
            var h = Util.Sha256File(Path.Combine(cx.Dir, name));
            sb.Append($"{h}  {name}\n");
            cx.Log($"OUTPUT {name} sha256={h}");
        }
        File.WriteAllText(Path.Combine(cx.Dir, "report_hashes.txt"), sb.ToString(), new UTF8Encoding(false));
        cx.Log("COMPLETE");

        return new CollectionResult
        {
            Reference = reference, CaseFolder = cx.Dir, ReportPath = report, Visits = visits.Count, Downloads = downloads.Count,
            Withheld = withheld, Errors = cx.Errors,
        };
    }

    private static List<string> Normalize(IEnumerable<string> items) =>
        items.Select(x => x.Trim().ToLowerInvariant()).Where(x => x.Length > 0 && !x.StartsWith('#')).Distinct().ToList();

    // ------------------------------------------------------------ collection
    private static (List<Visit>, List<Download>, List<SourceInfo>, string, List<string>) Collect(
        CollectionOptions o, CaseContext cx, DateTime start, DateTime end)
    {
        var (root, targetDesc) = ResolveRoot(o);
        cx.Log($"TARGET {targetDesc} -> {root}");
        if (!Directory.Exists(root))
            throw new HistScopeException($"Cannot reach {root}. For a remote computer you need local admin rights on it, " +
                                         "the admin share enabled, and file sharing allowed through its firewall.");

        HashSet<string>? wanted = o.AllUsers ? null
            : new HashSet<string>(o.Users.Select(u => u.Trim()).Where(u => u.Length > 0), StringComparer.OrdinalIgnoreCase);
        var accounts = new List<string>();
        foreach (var d in Directory.GetDirectories(root).Order(StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(d);
            if (SkipProfiles.Contains(name)) continue;
            if (wanted is not null && !wanted.Contains(name)) continue;
            accounts.Add(d);
        }
        if (wanted is not null)
        {
            var have = accounts.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var m in wanted.Where(w => !have.Contains(w)).Order(StringComparer.OrdinalIgnoreCase))
            {
                cx.Errors.Add($"User profile folder '{m}' not found under {root}");
                cx.Log($"WARNING user profile '{m}' not found");
            }
        }

        var visits = new List<Visit>();
        var downloads = new List<Download>();
        var sources = new List<SourceInfo>();
        foreach (var acct in accounts)
        {
            var acctName = Path.GetFileName(acct);
            cx.Log($"SCAN account {acctName}");
            var found = new List<(bool chromium, string browser, Browsers.Profile prof, string db)>();
            try
            {
                foreach (var (browser, rel) in Browsers.Chromium)
                {
                    var b = Path.Combine(acct, rel);
                    if (Directory.Exists(b))
                        foreach (var p in Browsers.ChromiumProfiles(b)) found.Add((true, browser, p, Path.Combine(p.Dir, "History")));
                }
                foreach (var (browser, rel) in Browsers.Gecko)
                {
                    var b = Path.Combine(acct, rel);
                    if (Directory.Exists(b))
                        foreach (var p in Browsers.GeckoProfiles(b)) found.Add((false, browser, p, Path.Combine(p.Dir, "places.sqlite")));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                cx.Errors.Add($"Could not read the profile folder of {acctName}: {e.Message}");
                cx.Log($"ERROR reading profile folder of {acctName}: {e.Message}");
            }

            foreach (var (chromium, browser, prof, db) in found)
            {
                var destRel = Path.Combine(Util.SafeName(acctName), Util.SafeName(browser), Util.SafeName(Path.GetFileName(prof.Dir)));
                var src = new SourceInfo
                {
                    Account = acctName, Browser = browser, Profile = prof.Name, ProfileDir = prof.Dir, SignedIn = prof.SignedIn,
                };
                sources.Add(src);
                var work = cx.AcquireDb(db, destRel);
                if (work is null) { src.Status = "Not acquired (see errors)"; continue; }
                var ctx = new RecordContext(acctName, browser, prof.Name, prof.SignedIn);
                try
                {
                    var (v, dl) = chromium ? Browsers.ParseChromium(work, start, end, ctx) : Browsers.ParseGecko(work, start, end, ctx);
                    src.Visits = v.Count;
                    src.Downloads = dl.Count;
                    cx.Log($"PARSED {browser} / {prof.Name} ({acctName}): {v.Count} visits, {dl.Count} downloads in scope");
                    visits.AddRange(v);
                    downloads.AddRange(dl);
                }
                catch (SqliteException e)
                {
                    cx.Errors.Add($"Could not parse {db}: {e.Message}");
                    cx.Log($"ERROR parsing {db}: {e.Message}");
                    src.Status = $"Parse error: {e.Message}";
                }
            }
            if (found.Count == 0) cx.Log($"No supported browser profiles found for {acctName}");
        }

        SqliteConnection.ClearAllPools();
        try { Directory.Delete(cx.Working, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        cx.Log("Working copies deleted; evidence copies retained read-only");
        return (visits, downloads, sources, targetDesc, accounts.Select(a => Path.GetFileName(a)).ToList());
    }

    private static int ApplyScope(ref List<Visit> visits, ref List<Download> downloads, List<string> terms, List<string> exclude)
    {
        var excluded = 0;
        var kept = new List<Visit>();
        foreach (var v in visits)
        {
            v.Domain = Util.DomainOf(v.Url);
            if (exclude.Count > 0 && Util.DomainMatches(v.Domain, exclude)) { excluded++; continue; }
            var hay = (v.Url + " " + v.Title).ToLowerInvariant();
            v.Match = terms.Where(hay.Contains).ToList();
            kept.Add(v);
        }
        var keptDl = new List<Download>();
        foreach (var d in downloads)
        {
            d.Domain = Util.DomainOf(d.Url);
            if (exclude.Count > 0 && (Util.DomainMatches(d.Domain, exclude) || Util.DomainMatches(Util.DomainOf(d.Page), exclude)))
            { excluded++; continue; }
            var hay = (d.Url + " " + d.File + " " + d.Page).ToLowerInvariant();
            d.Match = terms.Where(hay.Contains).ToList();
            keptDl.Add(d);
        }
        visits = kept.OrderBy(v => v.When).ToList();        // stable: ties keep collection order
        downloads = keptDl.OrderBy(d => d.When).ToList();
        for (var i = 0; i < visits.Count; i++) visits[i].Id = $"V{i + 1:000000}";
        for (var i = 0; i < downloads.Count; i++) downloads[i].Id = $"D{i + 1:00000}";
        return excluded;
    }

    // ------------------------------------------------------------ exports
    private static string Csv(IEnumerable<object?> fields) => string.Join(",", fields.Select(f =>
    {
        var s = f switch { null => "", double d => Util.Dur(d), _ => Convert.ToString(f, Util.Inv) ?? "" };
        return s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    })) + "\r\n";

    private static void WriteCsvJson(CaseContext cx, List<Visit> visits, List<Download> downloads)
    {
        var bom = new UTF8Encoding(true);
        var sb = new StringBuilder();
        sb.Append(Csv(["Record", "Local time", "UTC time", "Windows account", "Browser", "Profile", "Signed-in account",
                       "Domain", "URL", "Title", "Navigation (as recorded)", "Initiation", "Origin", "Duration (s)",
                       "URL total visits", "URL typed count", "Scope terms matched"]));
        foreach (var v in visits)
            sb.Append(Csv([v.Id, Util.LocalStr(v.When), Util.Iso(v.When), v.Ctx.Account, v.Ctx.Browser, v.Ctx.Profile,
                           v.Ctx.SignedIn, v.Domain, v.Url, v.Title, v.Nav, v.Init, v.Origin, v.Duration, v.VisitCount,
                           v.TypedCount, string.Join("; ", v.Match)]));
        File.WriteAllText(Path.Combine(cx.Dir, "visits.csv"), sb.ToString(), bom);

        sb.Clear();
        sb.Append(Csv(["Record", "Local time", "UTC time", "Windows account", "Browser", "Profile", "Saved as",
                       "Download URL", "From page", "Size (bytes)", "State", "MIME type", "Scope terms matched"]));
        foreach (var d in downloads)
            sb.Append(Csv([d.Id, Util.LocalStr(d.When), Util.Iso(d.When), d.Ctx.Account, d.Ctx.Browser, d.Ctx.Profile,
                           d.File, d.Url, d.Page, d.Size, d.State, d.Mime, string.Join("; ", d.Match)]));
        File.WriteAllText(Path.Combine(cx.Dir, "downloads.csv"), sb.ToString(), bom);

        using var fs = File.Create(Path.Combine(cx.Dir, "records.json"));
        using var w = new Utf8JsonWriter(fs, JsonOpts);
        w.WriteStartObject();
        w.WriteStartArray("visits");
        foreach (var v in visits)
        {
            w.WriteStartObject();
            Ctx(w, v.Ctx);
            w.WriteString("url", v.Url); w.WriteString("title", v.Title); w.WriteString("nav", v.Nav);
            w.WriteString("init", v.Init); w.WriteString("origin", v.Origin); w.WriteNumber("dur", v.Duration);
            w.WriteNumber("vcount", v.VisitCount); w.WriteNumber("tcount", v.TypedCount);
            Tail(w, v.Domain, v.Match, v.Id, v.When);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("downloads");
        foreach (var d in downloads)
        {
            w.WriteStartObject();
            Ctx(w, d.Ctx);
            w.WriteString("file", d.File); w.WriteString("url", d.Url); w.WriteString("page", d.Page);
            w.WriteNumber("size", d.Size); w.WriteString("state", d.State); w.WriteString("mime", d.Mime);
            Tail(w, d.Domain, d.Match, d.Id, d.When);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();

        static void Ctx(Utf8JsonWriter w, RecordContext c)
        {
            w.WriteString("account", c.Account); w.WriteString("browser", c.Browser);
            w.WriteString("profile", c.Profile); w.WriteString("signed_in", c.SignedIn);
        }
        static void Tail(Utf8JsonWriter w, string domain, List<string> match, string id, DateTime when)
        {
            w.WriteString("domain", domain);
            w.WriteStartArray("match"); foreach (var m in match) w.WriteStringValue(m); w.WriteEndArray();
            w.WriteString("id", id); w.WriteString("utc_time", Util.Iso(when)); w.WriteString("local_time", Util.LocalStr(when));
        }
    }

    internal static readonly JsonWriterOptions JsonOpts = new()
    { Indented = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    private static string ManifestJson(List<ManifestEntry> manifest)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, JsonOpts))
        {
            w.WriteStartArray();
            foreach (var m in manifest)
            {
                w.WriteStartObject();
                w.WriteString("source", m.Source);
                w.WriteString("evidence_copy", m.EvidenceCopy);
                if (m.Size is { } s) w.WriteNumber("size", s);
                if (m.SourceModifiedUtc is { } t) w.WriteString("source_modified_utc", t);
                if (m.Sha256 is { } h) w.WriteString("sha256", h);
                if (m.CopyVerified is { } cv) w.WriteBoolean("copy_verified", cv);
                if (m.Sha256 is not null)
                {
                    if (m.SourceUnchanged is { } su) w.WriteBoolean("source_unchanged", su);
                    else w.WriteNull("source_unchanged");
                }
                if (m.Error is { } e) w.WriteString("error", e);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}

internal sealed record ReportMeta(string Reference, bool ReferenceAssigned, string Target, List<string> Accounts, DateTime Start, DateTime End, string PeriodLabel,
                                  List<string> Terms, List<string> Exclude, DateTime Collected, string Operator, string Workstation);
