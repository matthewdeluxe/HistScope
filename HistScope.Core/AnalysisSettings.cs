using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HistScope.Core;

/// <summary>How collected records are analyzed for the summary report. Saved per examiner in
/// %APPDATA%\HistScope\analysis.json and printed in the report's methodology section.</summary>
public sealed class AnalysisSettings
{
    [JsonPropertyName("work_start")] public string WorkStart { get; set; } = "08:00";
    [JsonPropertyName("work_end")] public string WorkEnd { get; set; } = "17:00";
    [JsonPropertyName("work_days")] public List<string> WorkDays { get; set; } = ["Mon", "Tue", "Wed", "Thu", "Fri"];
    [JsonPropertyName("session_gap_minutes")] public int SessionGapMinutes { get; set; } = 30;
    /// <summary>Domains of the organization's own systems (intranet, line-of-business apps). Subdomains match too.</summary>
    [JsonPropertyName("company_domains")] public List<string> CompanyDomains { get; set; } = [];
    /// <summary>HR / payroll systems the organization uses, in addition to the built-in list.</summary>
    [JsonPropertyName("hr_domains")] public List<string> HrDomains { get; set; } = [];
    /// <summary>Extra or overriding domain → category assignments.</summary>
    [JsonPropertyName("custom_categories")] public Dictionary<string, string> CustomCategories { get; set; } = [];

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HistScope", "analysis.json");

    public static AnalysisSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<AnalysisSettings>(File.ReadAllText(path)) ?? new();
        }
        catch (JsonException) { }
        return new AnalysisSettings();
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, CaseFile.Pretty), new UTF8Encoding(false));
    }

    /// <summary>Reads a category list: one "domain,category" pair per line (CSV or tab-separated; a header row and
    /// #comments are ignored). Typical source: a URL-category export from the organization's web filter.</summary>
    public static List<(string Domain, string Category)> ReadCategoryList(string path)
    {
        var list = new List<(string, string)>();
        foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split(line.Contains('\t') ? '\t' : ',', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2) continue;
            var d = parts[0].Trim('"').ToLowerInvariant();
            var c = parts[1].Trim('"');
            if (d is "domain" or "host" or "site" or "url" || d.Length == 0 || c.Length == 0 || !d.Contains('.')) continue;
            list.Add((d, c));
        }
        if (list.Count == 0) throw new HistScopeException($"No domain,category pairs were found in {path}.");
        return list;
    }

    private static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    internal TimeSpan Start => ParseTime(WorkStart, "work start");
    internal TimeSpan End => ParseTime(WorkEnd, "work end");
    internal HashSet<DayOfWeek> Days => WorkDays.Select(ParseDay).ToHashSet();

    /// <summary>Throws a HistScopeException describing the first invalid value.</summary>
    public void Validate()
    {
        if (End <= Start) throw new HistScopeException("Working hours must end after they start.");
        _ = Days;
        if (SessionGapMinutes is < 1 or > 1440) throw new HistScopeException("The session gap must be between 1 and 1440 minutes.");
    }

    public bool IsWorkingTime(DateTime local) =>
        Days.Contains(local.DayOfWeek) && local.TimeOfDay >= Start && local.TimeOfDay < End;

    public string DescribeHours()
    {
        var days = Days.OrderBy(d => ((int)d + 6) % 7).ToList();   // Monday first
        var mondayFirst = days.Select(d => ((int)d + 6) % 7).ToList();
        var contiguous = mondayFirst.Count > 1 && mondayFirst.Zip(mondayFirst.Skip(1)).All(p => p.Second == p.First + 1);
        var dayText = days.Count == 0 ? "no days"
            : contiguous ? $"{DayNames[(int)days[0]]}–{DayNames[(int)days[^1]]}"
            : string.Join(", ", days.Select(d => DayNames[(int)d]));
        return $"{dayText} {WorkStart}–{WorkEnd}";
    }

    /// <summary>Parses "Mon-Fri" or "Mon,Wed,Fri" into day names.</summary>
    public static List<string> ParseDays(string s)
    {
        var result = new List<string>();
        foreach (var part in s.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var range = part.Split('-', StringSplitOptions.TrimEntries);
            if (range.Length == 2)
            {
                int a = (int)ParseDay(range[0]), b = (int)ParseDay(range[1]);
                for (int i = a; ; i = (i + 1) % 7) { result.Add(DayNames[i]); if (i == b) break; }
            }
            else result.Add(DayNames[(int)ParseDay(part)]);
        }
        return result.Distinct().ToList();
    }

    private static DayOfWeek ParseDay(string s)
    {
        var i = Array.FindIndex(DayNames, d => s.Trim().StartsWith(d, StringComparison.OrdinalIgnoreCase));
        return i >= 0 ? (DayOfWeek)i : throw new HistScopeException($"Unknown day '{s}'. Use Mon, Tue, Wed, Thu, Fri, Sat, Sun.");
    }

    private static TimeSpan ParseTime(string s, string what) =>
        TimeSpan.TryParseExact(s.Trim(), ["h\\:mm", "hh\\:mm"], CultureInfo.InvariantCulture, out var t) && t < TimeSpan.FromDays(1)
            ? t : throw new HistScopeException($"Invalid {what} time '{s}'. Use 24-hour HH:MM, e.g. 08:00.");
}
