using System.Reflection;
using System.Text.Json;

namespace HistScope.Core;

/// <summary>Assigns each domain a site category from the built-in list plus the examiner's settings.</summary>
public sealed class Categorizer
{
    public const string Uncategorized = "Uncategorized";
    public const string CompanySystems = "Company systems";
    public const string HrSystems = "HR & payroll systems";

    public IReadOnlyList<string> Categories { get; }
    public string ListVersion { get; }
    private readonly Dictionary<string, string> _domains = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Domain, string Path, string Category)> _paths = [];

    public Categorizer(AnalysisSettings s)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("HistScope.categories.json")
                           ?? throw new InvalidOperationException("categories.json resource missing.");
        using var doc = JsonDocument.Parse(stream);
        ListVersion = doc.RootElement.GetProperty("version").GetString() ?? "";
        var cats = doc.RootElement.GetProperty("categories").EnumerateArray().Select(c => c.GetString()!).ToList();
        foreach (var rule in doc.RootElement.GetProperty("rules").EnumerateObject())
            foreach (var d in rule.Value.EnumerateArray())
                Add(d.GetString()!, rule.Name);

        // Examiner settings override the built-in list.
        foreach (var d in s.HrDomains) Add(d, HrSystems, overwrite: true);
        foreach (var d in s.CompanyDomains) Add(d, CompanySystems, overwrite: true);
        foreach (var (d, c) in s.CustomCategories)
        {
            Add(d, c, overwrite: true);
            if (!cats.Contains(c, StringComparer.OrdinalIgnoreCase)) cats.Insert(cats.Count - 1, c);
        }
        Categories = cats;
    }

    private void Add(string rule, string category, bool overwrite = false)
    {
        rule = rule.Trim().ToLowerInvariant();
        if (rule.StartsWith("http://") || rule.StartsWith("https://")) rule = rule[(rule.IndexOf("//") + 2)..];
        if (rule.StartsWith("www.")) rule = rule[4..];
        rule = rule.TrimEnd('/');
        if (rule.Length == 0) return;
        var slash = rule.IndexOf('/');
        if (slash > 0)
        {
            if (overwrite) _paths.RemoveAll(p => p.Domain == rule[..slash] && p.Path == rule[slash..]);
            _paths.Add((rule[..slash], rule[slash..], category));
        }
        else if (overwrite || !_domains.ContainsKey(rule)) _domains[rule] = category;
    }

    public string Categorize(string domain, string url)
    {
        if (domain.Length == 0) return Uncategorized;
        if (_paths.Count > 0)
        {
            var path = PathOf(url);
            var hit = _paths.Where(p => (domain == p.Domain || domain.EndsWith("." + p.Domain, StringComparison.Ordinal))
                                        && path.StartsWith(p.Path, StringComparison.OrdinalIgnoreCase))
                            .OrderByDescending(p => p.Domain.Length + p.Path.Length).FirstOrDefault();
            if (hit.Category is not null) return hit.Category;
        }
        for (var d = domain; d.Length > 0;)
        {
            if (_domains.TryGetValue(d, out var c)) return c;
            var dot = d.IndexOf('.');
            if (dot < 0) break;
            d = d[(dot + 1)..];
        }
        return Uncategorized;
    }

    internal static string PathOf(string url)
    {
        var i = url.IndexOf("://", StringComparison.Ordinal);
        if (i < 0) return "";
        var slash = url.IndexOf('/', i + 3);
        if (slash < 0) return "/";
        var end = url.IndexOfAny(['?', '#'], slash);
        return end < 0 ? url[slash..] : url[slash..end];
    }
}

public sealed record SearchQuery(string FirstId, DateTime Utc, string Engine, string Query, int Repeats, string Init, string Browser);

/// <summary>Pulls typed search terms out of search-engine result URLs.</summary>
public static class SearchExtractor
{
    // (host test, path prefix, query parameter, engine name)
    private static readonly (Func<string, bool> Host, string Path, string Param, string Engine)[] Rules =
    [
        (h => h.StartsWith("google.") || h.Contains(".google."), "/search", "q", "Google"),
        (h => h == "bing.com" || h.EndsWith(".bing.com"), "/search", "q", "Bing"),
        (h => h == "duckduckgo.com" || h == "html.duckduckgo.com", "/", "q", "DuckDuckGo"),
        (h => h == "search.yahoo.com", "/search", "p", "Yahoo"),
        (h => h.StartsWith("yandex."), "/search", "text", "Yandex"),
        (h => h == "ecosia.org", "/search", "q", "Ecosia"),
        (h => h == "search.brave.com", "/search", "q", "Brave Search"),
        (h => h == "startpage.com", "/", "query", "Startpage"),
        (h => h == "baidu.com", "/s", "wd", "Baidu"),
        (h => h == "youtube.com" || h == "m.youtube.com", "/results", "search_query", "YouTube"),
        (h => h.StartsWith("amazon."), "/s", "k", "Amazon"),
        (h => h == "indeed.com" || h.EndsWith(".indeed.com"), "/jobs", "q", "Indeed"),
        (h => h == "linkedin.com", "/jobs/search", "keywords", "LinkedIn Jobs"),
        (h => h == "perplexity.ai", "/search", "q", "Perplexity"),
    ];

    /// <summary>Search queries in time order. The same query on the same engine within five minutes
    /// (result pages, pagination, back/forward) is counted once.</summary>
    public static List<SearchQuery> Extract(IEnumerable<VisitRecord> visits)
    {
        var raw = new List<(VisitRecord V, string Engine, string Q)>();
        foreach (var v in visits.OrderBy(v => v.Utc))
        {
            if (Find(v.Domain, v.Url) is { } hit) raw.Add((v, hit.Engine, hit.Query));
        }
        var result = new List<SearchQuery>();
        var last = new Dictionary<(string, string), (int Index, DateTime Utc)>();
        foreach (var (v, engine, q) in raw)
        {
            var key = (engine, q.ToLowerInvariant());
            if (last.TryGetValue(key, out var prev) && v.Utc - prev.Utc <= TimeSpan.FromMinutes(5))
            {
                result[prev.Index] = result[prev.Index] with { Repeats = result[prev.Index].Repeats + 1 };
                last[key] = (prev.Index, v.Utc);
                continue;
            }
            last[key] = (result.Count, v.Utc);
            result.Add(new SearchQuery(v.Id, v.Utc, engine, q, 1, v.Init, $"{v.Browser} / {v.Profile}"));
        }
        return result;
    }

    public static (string Engine, string Query)? Find(string domain, string url)
    {
        var path = Categorizer.PathOf(url);
        foreach (var r in Rules)
        {
            if (!r.Host(domain) || !path.StartsWith(r.Path, StringComparison.OrdinalIgnoreCase)) continue;
            if (r.Path == "/" && path.Length > 1 && !path.StartsWith("/html", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith("/do/", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith("/sp/", StringComparison.OrdinalIgnoreCase)) continue;
            var q = QueryParam(url, r.Param) ?? (r.Engine == "Startpage" ? QueryParam(url, "q") : null);
            if (!string.IsNullOrWhiteSpace(q)) return (r.Engine, q.Trim());
        }
        return null;
    }

    private static string? QueryParam(string url, string name)
    {
        var qi = url.IndexOf('?');
        if (qi < 0) return null;
        var hash = url.IndexOf('#', qi);
        var query = hash < 0 ? url[(qi + 1)..] : url[(qi + 1)..hash];
        foreach (var pair in query.Split('&'))
        {
            var eq = pair.IndexOf('=');
            if (eq <= 0 || !pair[..eq].Equals(name, StringComparison.Ordinal)) continue;
            try { return Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' ')); }
            catch (UriFormatException) { return pair[(eq + 1)..]; }
        }
        return null;
    }
}

public sealed record BrowsingSession(int Number, DateTime StartUtc, DateTime EndUtc, int Visits, int UserActions,
                                     IReadOnlyList<(string Domain, int Visits)> TopDomains, string FirstId, string LastId, int Strong = 0)
{
    public TimeSpan Length => EndUtc - StartUtc;
}

public sealed record CategoryStat(string Category, int Visits, int UserActions, int Domains, int Strong = 0, double LowMinutes = 0, double HighMinutes = 0);
public sealed record DomainStat(string Domain, string Category, int Visits, int UserActions, DateTime FirstUtc, DateTime LastUtc, int Strong = 0, double? Engagement = null);
public sealed record DayStat(DateTime Date, int Visits, int UserActions, int OutsideHours);
public sealed record AutomaticGroup(string Domain, string Url, string Reason, int Visits, DateTime FirstUtc, DateTime LastUtc, string FirstId);
public sealed record ReferrerStat(string Source, int Visits, int Strong);
public sealed record CoverageRow(string Account, string Browser, string Profile, DateTime? EarliestUtc, DateTime? LatestUtc, long VisitsInDatabase,
                                 DateTime? LastClearedUtc, bool Chromium, bool StartsAfterPeriodStart);
public sealed record NetworkResult(int Logs, int Entries, DateTime? FirstUtc, DateTime? LastUtc, int VisitsInWindow, int Corroborated,
                                   Dictionary<string, (int InWindow, int Corroborated)> ByStrength, List<(string Domain, int Entries, string Category)> NoHistory);

/// <summary>Everything the summary report shows, computed from a loaded collection.</summary>
public sealed class AnalysisResult
{
    public required AnalysisSettings Settings { get; init; }
    public required Categorizer Categorizer { get; init; }
    public int Visits { get; init; }
    public int UserActions { get; init; }
    public int Undetermined { get; init; }
    public int RedirectOrAutomatic { get; init; }
    public int Synced { get; init; }
    public int OutsideHours { get; init; }
    public int OutsideHoursUserActions { get; init; }
    public DateTime? FirstUtc { get; init; }
    public DateTime? LastUtc { get; init; }
    public int[,] WeekdayHour { get; init; } = new int[7, 24];   // [Mon=0..Sun=6, hour], local time
    public required List<DayStat> Days { get; init; }
    public required List<CategoryStat> Categories { get; init; }
    public required List<DomainStat> Domains { get; init; }
    public required List<SearchQuery> Searches { get; init; }
    public required List<BrowsingSession> Sessions { get; init; }
    public required Dictionary<string, string> CategoryById { get; init; }
    public int TermMatches { get; init; }

    // ---- interpretation
    /// <summary>The visits as presented in the summary (redacted records replaced by placeholders).</summary>
    public required List<VisitRecord> Presented { get; init; }
    public int Redacted { get; init; }
    public required Dictionary<string, int> ByStrength { get; init; }
    public required Dictionary<string, int> ByState { get; init; }
    public required Dictionary<string, (int Visits, int Strong)> ByVia { get; init; }
    public required List<ReferrerStat> Referrers { get; init; }
    public required List<AutomaticGroup> Automatic { get; init; }
    public double TimeLowMinutes { get; init; }
    public double TimeHighMinutes { get; init; }
    public double TimeLowOutsideMinutes { get; init; }
    public double TimeHighOutsideMinutes { get; init; }
    public required List<CoverageRow> Coverage { get; init; }
    /// <summary>Days with at least 30 minutes signed in and unlocked, but no recorded browsing.</summary>
    public required List<DateTime> SignedInNoHistory { get; init; }
    /// <summary>Working days in the period, inside the history's date range, with no recorded browsing.</summary>
    public required List<DateTime> WorkdaysNoHistory { get; init; }
    public required List<(string Domain, double Seconds, int Plays, bool Video)> Media { get; init; }
    public required List<EngagementEntry> Engagement { get; init; }
    public NetworkResult? Network { get; init; }
    public int TypedSearchesConfirmed { get; init; }

    public const double LowCapMinutes = 1, HighCapMinutes = 10;
    public const string RedactedCategory = "Redacted";

    /// <summary>Visit records with the examiner's redactions applied: address, title and domain replaced.</summary>
    public static List<VisitRecord> ApplyRedactions(LoadedCase c)
    {
        var red = c.Notes.RedactedIds();
        if (red.Count == 0) return c.Visits;
        return c.Visits.Select(v => !red.TryGetValue(v.Id, out var reason) ? v : new VisitRecord
        {
            Id = v.Id, Utc = v.Utc, Account = v.Account, Browser = v.Browser, Profile = v.Profile,
            Url = $"[Redacted by examiner: {reason}]", Title = "[Redacted]", Nav = v.Nav, Init = v.Init, Origin = v.Origin,
            Duration = v.Duration, Domain = "[redacted]", Match = [], FromId = v.FromId, FromUrl = "", ArrivedVia = "[Redacted]",
            Presence = v.Presence, Automation = v.Automation, Strength = v.Strength, StrengthReason = v.StrengthReason, TypedSearch = "",
        }).ToList();
    }

    public static AnalysisResult Compute(LoadedCase c, AnalysisSettings s)
    {
        s.Validate();
        var cat = new Categorizer(s);
        var redactedIds = c.Notes.RedactedIds();
        var visits = ApplyRedactions(c).OrderBy(v => v.Utc).ToList();
        var catById = visits.ToDictionary(v => v.Id, v => redactedIds.ContainsKey(v.Id) ? RedactedCategory : cat.Categorize(v.Domain, v.Url));
        bool User(VisitRecord v) => v.Init == "User action";
        bool Strong(VisitRecord v) => v.Strength == Interpretation.Strong;

        var heat = new int[7, 24];
        foreach (var v in visits) heat[((int)v.Local.DayOfWeek + 6) % 7, v.Local.Hour]++;

        var days = visits.GroupBy(v => v.Local.Date).OrderBy(g => g.Key)
            .Select(g => new DayStat(g.Key, g.Count(), g.Count(User), g.Count(v => !s.IsWorkingTime(v.Local)))).ToList();

        // ---- estimated active time: each attributable visit counts until the next one, capped, and cut short
        // when the workstation is locked, asleep or signed out.
        var attributable = visits.Where(v => v.Strength != Interpretation.Weak).ToList();
        var adverseStarts = c.Info.Presence.Where(p => Interpretation.IsAdverse(p.State))
            .GroupBy(p => p.Account, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(p => p.StartUtc).Order().ToArray(), StringComparer.OrdinalIgnoreCase);
        var lowBy = new Dictionary<string, double>();
        var highBy = new Dictionary<string, double>();
        double lowAll = 0, highAll = 0, lowOut = 0, highOut = 0;
        for (int i = 0; i < attributable.Count; i++)
        {
            var v = attributable[i];
            var gap = i + 1 < attributable.Count ? (attributable[i + 1].Utc - v.Utc).TotalMinutes : HighCapMinutes;
            var high = Math.Min(gap, HighCapMinutes);
            if (adverseStarts.TryGetValue(v.Account, out var starts))
            {
                var k = Array.BinarySearch(starts, v.Utc);
                k = k < 0 ? ~k : k + 1;
                if (k < starts.Length) high = Math.Min(high, (starts[k] - v.Utc).TotalMinutes);
            }
            high = Math.Max(0, high);
            var low = Math.Min(Math.Min(gap, LowCapMinutes), high);
            var key = catById[v.Id];
            lowBy[key] = lowBy.GetValueOrDefault(key) + low;
            highBy[key] = highBy.GetValueOrDefault(key) + high;
            lowAll += low; highAll += high;
            if (!s.IsWorkingTime(v.Local)) { lowOut += low; highOut += high; }
        }

        var catStats = visits.GroupBy(v => catById[v.Id])
            .Select(g => new CategoryStat(g.Key, g.Count(), g.Count(User), g.Select(v => v.Domain).Distinct().Count(), g.Count(Strong),
                                          Math.Round(lowBy.GetValueOrDefault(g.Key), 1), Math.Round(highBy.GetValueOrDefault(g.Key), 1)))
            .OrderByDescending(x => x.Visits).ThenBy(x => cat.Categories.ToList().IndexOf(x.Category)).ToList();

        var engagement = c.Info.Sources.SelectMany(x => x.Extras.Engagement).GroupBy(e => e.Domain, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(e => e.Score ?? 0).First()).ToList();
        var engByDomain = engagement.Where(e => e.Score is not null).ToDictionary(e => e.Domain, e => e.Score!.Value, StringComparer.OrdinalIgnoreCase);

        var domStats = visits.GroupBy(v => v.Domain.Length > 0 ? v.Domain : "(none)")
            .Select(g => new DomainStat(g.Key, catById[g.First().Id], g.Count(), g.Count(User), g.First().Utc, g.Last().Utc, g.Count(Strong),
                                        engByDomain.TryGetValue(g.Key, out var sc) ? sc : null))
            .OrderByDescending(x => x.Visits).ThenBy(x => x.FirstUtc).ToList();

        // ---- how pages were reached
        static string ViaKind(VisitRecord v) => v.ArrivedVia switch
        {
            "" => "Not recorded",
            "[Redacted]" => "Redacted",
            var a when a.StartsWith("Search typed", StringComparison.Ordinal) || a == "Search from the address bar" => "Search typed in the address bar",
            "Typed in the address bar" or "Address-bar suggestion" => "Typed address or address-bar suggestion",
            "Bookmark" => "Bookmark",
            var a when a.StartsWith("Opened from another application", StringComparison.Ordinal) => "Opened from another application",
            var a when a.StartsWith("Opened in a new tab", StringComparison.Ordinal) => "Opened in a new tab from another page",
            var a when a.StartsWith("Redirected", StringComparison.Ordinal) => "Redirected from another page",
            var a when a.StartsWith("From ", StringComparison.Ordinal) && a.Contains(" search “", StringComparison.Ordinal) => "Link from search results",
            var a when a.StartsWith("From ", StringComparison.Ordinal) || a.StartsWith("Referred", StringComparison.Ordinal) => "Link from another page",
            "Embedded in another page" => "Embedded in another page",
            var a when a.StartsWith("Reload", StringComparison.Ordinal) => "Reload or restored tab",
            var a when a.StartsWith("Opened at start-up", StringComparison.Ordinal) || a == "Browser home page" => "Start-up or home page",
            var a when a.StartsWith("Form submission", StringComparison.Ordinal) => "Form submission",
            _ => "No referring page recorded",
        };
        var byVia = visits.GroupBy(ViaKind).ToDictionary(g => g.Key, g => (g.Count(), g.Count(Strong)));
        var referrers = visits.Where(v => v.Init != "Redirect" && v.FromUrl.Length > 0 && !v.FromUrl.StartsWith('['))
            .GroupBy(v => SearchExtractor.Find(Util.DomainOf(v.FromUrl), v.FromUrl) is { } q ? $"{q.Engine} search results" : Util.DomainOf(v.FromUrl))
            .Where(g => g.Key.Length > 0)
            .Select(g => new ReferrerStat(g.Key, g.Count(), g.Count(Strong))).OrderByDescending(r => r.Visits).Take(15).ToList();

        var automatic = visits.Where(v => v.Automation.Length > 0)
            .GroupBy(v => (v.Domain, Url: v.Url.Split('#')[0], Reason: v.Automation.StartsWith("Repeats", StringComparison.Ordinal) ? v.Automation : v.Automation))
            .Select(g => new AutomaticGroup(g.Key.Domain, g.Key.Url, g.Key.Reason, g.Count(), g.Min(v => v.Utc), g.Max(v => v.Utc), g.OrderBy(v => v.Utc).First().Id))
            .OrderByDescending(a => a.Visits).ToList();

        // ---- coverage and gaps
        var periodStart = c.Info.AllHistory ? (DateTime?)null : c.Info.StartUtc;
        var coverage = c.Info.Sources.Select(x => new CoverageRow(x.Account, x.Browser, x.Profile, x.EarliestUtc, x.LatestUtc, x.VisitsInDatabase,
                x.Extras.LastClearedUtc, x.Chromium, periodStart is { } ps && x.EarliestUtc is { } e && e > ps.AddDays(1))).ToList();
        var visitDays = visits.Select(v => v.Local.Date).ToHashSet();
        var signedDays = new Dictionary<DateTime, double>();
        foreach (var p in c.Info.Presence.Where(p => p.State is Interpretation.SignedInUnlocked or Interpretation.SignedInLockUnknown))
        {
            var from = p.StartUtc < c.Info.StartUtc ? c.Info.StartUtc : p.StartUtc;
            var to = p.EndUtc > c.Info.EndUtc ? c.Info.EndUtc : p.EndUtc;
            for (var t = from; t < to;)
            {
                var localDay = Util.ToLocal(t).Date;
                var next = DateTime.SpecifyKind(localDay.AddDays(1), DateTimeKind.Local).ToUniversalTime();
                var segEnd = next < to ? next : to;
                signedDays[localDay] = signedDays.GetValueOrDefault(localDay) + (segEnd - t).TotalMinutes;
                t = segEnd;
            }
        }
        var signedNoHistory = signedDays.Where(kv => kv.Value >= 30 && !visitDays.Contains(kv.Key)).Select(kv => kv.Key).Order().ToList();
        var workdaysNoHistory = new List<DateTime>();
        if (visits.Count > 0)
        {
            var first = (c.Info.AllHistory ? visits[0].Local : Util.ToLocal(c.Info.StartUtc)).Date;
            var last = Util.ToLocal(c.Info.EndUtc < c.Info.CollectedUtc ? c.Info.EndUtc : c.Info.CollectedUtc).Date;
            var historyStart = c.Info.Sources.Where(x => x.EarliestUtc is not null).Select(x => Util.ToLocal(x.EarliestUtc!.Value).Date).DefaultIfEmpty(first).Min();
            var historyEnd = c.Info.Sources.Where(x => x.LatestUtc is not null).Select(x => Util.ToLocal(x.LatestUtc!.Value).Date).DefaultIfEmpty(last).Max();
            if (historyStart > first) first = historyStart;
            if (historyEnd < last) last = historyEnd;   // after the newest record, the history simply hasn't been written yet
            for (var d = first; d <= last; d = d.AddDays(1))
                if (s.Days.Contains(d.DayOfWeek) && !visitDays.Contains(d)) workdaysNoHistory.Add(d);
        }

        // ---- media playback
        var media = c.Info.Sources.SelectMany(x => x.Extras.Media).GroupBy(m => m.Domain, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, g.Sum(m => m.WatchSeconds), g.Count(), g.Any(m => m.Video))).OrderByDescending(m => m.Item2).ToList();

        // ---- network log corroboration
        NetworkResult? network = null;
        if (c.Notes.NetworkLogs.Count > 0)
        {
            var entries = new List<NetEntry>();
            foreach (var r in c.Notes.NetworkLogs)
                try { entries.AddRange(NetworkLog.Load(c, r)); }
                catch (IOException) { }
            network = Corroborate(visits, entries, c.Notes.NetworkLogs.Count, c.Info.Clock.OffsetSeconds ?? 0, c.Info.ExcludeDomains, cat);
        }

        // Sessions: consecutive visits with no gap longer than the configured gap.
        var sessions = new List<BrowsingSession>();
        var gapSpan = TimeSpan.FromMinutes(s.SessionGapMinutes);
        for (int i = 0; i < visits.Count;)
        {
            int j = i;
            while (j + 1 < visits.Count && visits[j + 1].Utc - visits[j].Utc <= gapSpan) j++;
            var part = visits.GetRange(i, j - i + 1);
            var top = part.GroupBy(v => v.Domain).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).Take(3).ToList();
            sessions.Add(new BrowsingSession(sessions.Count + 1, part[0].Utc, part[^1].Utc, part.Count, part.Count(User),
                                             top, part[0].Id, part[^1].Id, part.Count(Strong)));
            i = j + 1;
        }

        return new AnalysisResult
        {
            Settings = s, Categorizer = cat, Visits = visits.Count,
            UserActions = visits.Count(User),
            Undetermined = visits.Count(v => v.Init == "Undetermined"),
            RedirectOrAutomatic = visits.Count(v => v.Init is "Redirect" or "Automatic"),
            Synced = visits.Count(v => v.Synced),
            OutsideHours = visits.Count(v => !s.IsWorkingTime(v.Local)),
            OutsideHoursUserActions = visits.Count(v => User(v) && !s.IsWorkingTime(v.Local)),
            FirstUtc = visits.Count > 0 ? visits[0].Utc : null,
            LastUtc = visits.Count > 0 ? visits[^1].Utc : null,
            WeekdayHour = heat, Days = days, Categories = catStats, Domains = domStats,
            Searches = SearchExtractor.Extract(visits), Sessions = sessions, CategoryById = catById,
            TermMatches = visits.Count(v => v.Match.Count > 0),
            Presented = visits, Redacted = redactedIds.Count,
            ByStrength = Interpretation.StrengthOrder.ToDictionary(k => k, k => visits.Count(v => v.Strength == k)),
            ByState = visits.GroupBy(v => v.Presence).OrderBy(g => Array.IndexOf(Interpretation.StateOrder, g.Key) is var ix && ix < 0 ? 99 : ix)
                            .ToDictionary(g => g.Key, g => g.Count()),
            ByVia = byVia, Referrers = referrers, Automatic = automatic,
            TimeLowMinutes = lowAll, TimeHighMinutes = highAll, TimeLowOutsideMinutes = lowOut, TimeHighOutsideMinutes = highOut,
            Coverage = coverage, SignedInNoHistory = signedNoHistory, WorkdaysNoHistory = workdaysNoHistory,
            Media = media, Engagement = engagement.OrderByDescending(e => e.Score ?? 0).ToList(), Network = network,
            TypedSearchesConfirmed = visits.Count(v => v.ArrivedVia.StartsWith("Search typed", StringComparison.Ordinal)),
        };
    }

    /// <summary>The part of a domain used to match browser visits with network records (the last two labels,
    /// or three for names like example.co.uk).</summary>
    internal static string BaseDomain(string d)
    {
        var parts = d.Split('.');
        if (parts.Length <= 2) return d;
        var take = parts[^1].Length == 2 && parts[^2].Length <= 3 ? 3 : 2;
        return string.Join('.', parts[^Math.Min(take, parts.Length)..]);
    }

    private static NetworkResult Corroborate(List<VisitRecord> visits, List<NetEntry> entries, int logs, double clockOffsetSeconds,
                                             List<string> exclude, Categorizer cat)
    {
        entries = entries.Where(e => exclude.Count == 0 || !Util.DomainMatches(e.Domain, exclude)).OrderBy(e => e.Utc).ToList();
        if (entries.Count == 0)
            return new NetworkResult(logs, 0, null, null, 0, 0, [], []);
        var first = entries[0].Utc;
        var last = entries[^1].Utc;
        var index = entries.GroupBy(e => BaseDomain(e.Domain)).ToDictionary(g => g.Key, g => g.Select(e => e.Utc).ToArray());
        var window = TimeSpan.FromMinutes(2);
        var offset = TimeSpan.FromSeconds(clockOffsetSeconds);   // browser times come from the target's clock
        var byStrength = new Dictionary<string, (int, int)>();
        int inWindow = 0, corroborated = 0;
        var visitedBases = new HashSet<string>();
        foreach (var v in visits.Where(v => !v.Synced && v.Domain.Length > 0 && v.Domain != "[redacted]"))
        {
            var real = v.Utc - offset;
            if (real < first - window || real > last + window) continue;
            inWindow++;
            var b = BaseDomain(v.Domain);
            visitedBases.Add(b);
            var hit = false;
            if (index.TryGetValue(b, out var times))
            {
                var k = Array.BinarySearch(times, real - window);
                k = k < 0 ? ~k : k;
                hit = k < times.Length && times[k] <= real + window;
            }
            if (hit) corroborated++;
            var (n, h) = byStrength.GetValueOrDefault(v.Strength);
            byStrength[v.Strength] = (n + 1, h + (hit ? 1 : 0));
        }
        var noHistory = entries.GroupBy(e => BaseDomain(e.Domain)).Where(g => !visitedBases.Contains(g.Key))
            .Select(g => (g.Key, g.Count(), g.Select(e => e.Category).FirstOrDefault(x => x.Length > 0) is { } c0 ? c0 : cat.Categorize(g.Key, "")))
            .OrderByDescending(x => x.Item2).Take(20).ToList();
        return new NetworkResult(logs, entries.Count, first, last, inWindow, corroborated, byStrength, noHistory);
    }
}
