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
                                     IReadOnlyList<(string Domain, int Visits)> TopDomains, string FirstId, string LastId)
{
    public TimeSpan Length => EndUtc - StartUtc;
}

public sealed record CategoryStat(string Category, int Visits, int UserActions, int Domains);
public sealed record DomainStat(string Domain, string Category, int Visits, int UserActions, DateTime FirstUtc, DateTime LastUtc);
public sealed record DayStat(DateTime Date, int Visits, int UserActions, int OutsideHours);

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

    public static AnalysisResult Compute(LoadedCase c, AnalysisSettings s)
    {
        s.Validate();
        var cat = new Categorizer(s);
        var visits = c.Visits.OrderBy(v => v.Utc).ToList();
        var catById = visits.ToDictionary(v => v.Id, v => cat.Categorize(v.Domain, v.Url));
        bool User(VisitRecord v) => v.Init == "User action";

        var heat = new int[7, 24];
        foreach (var v in visits) heat[((int)v.Local.DayOfWeek + 6) % 7, v.Local.Hour]++;

        var days = visits.GroupBy(v => v.Local.Date).OrderBy(g => g.Key)
            .Select(g => new DayStat(g.Key, g.Count(), g.Count(User), g.Count(v => !s.IsWorkingTime(v.Local)))).ToList();

        var catStats = visits.GroupBy(v => catById[v.Id])
            .Select(g => new CategoryStat(g.Key, g.Count(), g.Count(User), g.Select(v => v.Domain).Distinct().Count()))
            .OrderByDescending(x => x.Visits).ThenBy(x => cat.Categories.ToList().IndexOf(x.Category)).ToList();

        var domStats = visits.GroupBy(v => v.Domain.Length > 0 ? v.Domain : "(none)")
            .Select(g => new DomainStat(g.Key, catById[g.First().Id], g.Count(), g.Count(User), g.First().Utc, g.Last().Utc))
            .OrderByDescending(x => x.Visits).ThenBy(x => x.FirstUtc).ToList();

        // Sessions: consecutive visits with no gap longer than the configured gap.
        var sessions = new List<BrowsingSession>();
        var gap = TimeSpan.FromMinutes(s.SessionGapMinutes);
        for (int i = 0; i < visits.Count;)
        {
            int j = i;
            while (j + 1 < visits.Count && visits[j + 1].Utc - visits[j].Utc <= gap) j++;
            var part = visits.GetRange(i, j - i + 1);
            var top = part.GroupBy(v => v.Domain).Select(g => (g.Key, g.Count())).OrderByDescending(x => x.Item2).Take(3).ToList();
            sessions.Add(new BrowsingSession(sessions.Count + 1, part[0].Utc, part[^1].Utc, part.Count, part.Count(User),
                                             top, part[0].Id, part[^1].Id));
            i = j + 1;
        }

        return new AnalysisResult
        {
            Settings = s, Categorizer = cat, Visits = visits.Count,
            UserActions = visits.Count(User),
            Undetermined = visits.Count(v => v.Init == "Undetermined"),
            RedirectOrAutomatic = visits.Count(v => v.Init is "Redirect" or "Automatic"),
            Synced = visits.Count(v => v.Origin.StartsWith("Synced", StringComparison.Ordinal)),
            OutsideHours = visits.Count(v => !s.IsWorkingTime(v.Local)),
            OutsideHoursUserActions = visits.Count(v => User(v) && !s.IsWorkingTime(v.Local)),
            FirstUtc = visits.Count > 0 ? visits[0].Utc : null,
            LastUtc = visits.Count > 0 ? visits[^1].Utc : null,
            WeekdayHour = heat, Days = days, Categories = catStats, Domains = domStats,
            Searches = SearchExtractor.Extract(visits), Sessions = sessions, CategoryById = catById,
            TermMatches = visits.Count(v => v.Match.Count > 0),
        };
    }
}
