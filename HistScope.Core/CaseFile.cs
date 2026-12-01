using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HistScope.Core;

/// <summary>Collection metadata saved as case.json, so a collection can be reopened for review and reporting.</summary>
public sealed class CaseInfo
{
    public const string CurrentFormat = "histscope-case/2";
    [JsonPropertyName("format")] public string Format { get; set; } = CurrentFormat;
    [JsonPropertyName("tool_version")] public string ToolVersion { get; set; } = Engine.Version;
    [JsonPropertyName("reference")] public string Reference { get; set; } = "";
    [JsonPropertyName("reference_assigned")] public bool ReferenceAssigned { get; set; }
    [JsonPropertyName("subject")] public string Subject { get; set; } = "";
    [JsonPropertyName("examiner")] public string Examiner { get; set; } = "";
    [JsonPropertyName("authorization")] public string Authorization { get; set; } = "";
    [JsonPropertyName("purpose")] public string Purpose { get; set; } = "";
    [JsonPropertyName("target")] public string Target { get; set; } = "";
    [JsonPropertyName("accounts")] public List<string> Accounts { get; set; } = [];
    [JsonPropertyName("period_label")] public string PeriodLabel { get; set; } = "";
    [JsonPropertyName("all_history")] public bool AllHistory { get; set; }
    [JsonPropertyName("start_utc")] public DateTime StartUtc { get; set; }
    [JsonPropertyName("end_utc")] public DateTime EndUtc { get; set; }
    [JsonPropertyName("terms")] public List<string> Terms { get; set; } = [];
    [JsonPropertyName("exclude_domains")] public List<string> ExcludeDomains { get; set; } = [];
    [JsonPropertyName("withheld")] public int Withheld { get; set; }
    [JsonPropertyName("collected_utc")] public DateTime CollectedUtc { get; set; }
    [JsonPropertyName("operator")] public string Operator { get; set; } = "";
    [JsonPropertyName("workstation")] public string Workstation { get; set; } = "";
    [JsonPropertyName("sources")] public List<CaseSource> Sources { get; set; } = [];
    [JsonPropertyName("errors")] public List<string> Errors { get; set; } = [];
    [JsonPropertyName("evidence_files")] public int EvidenceFiles { get; set; }
    [JsonPropertyName("evidence_verified")] public int EvidenceVerified { get; set; }
    [JsonPropertyName("records_report")] public string RecordsReport { get; set; } = "";

    // ---- format 2
    [JsonPropertyName("tool")] public ToolInfo Tool { get; set; } = new();
    [JsonPropertyName("clock")] public ClockCheck Clock { get; set; } = new();
    [JsonPropertyName("event_logs")] public EventLogSummary EventLogs { get; set; } = new();
    /// <summary>Workstation state over time for each account, from the event logs. Empty when logs weren't read.</summary>
    [JsonPropertyName("presence")] public List<PresenceInterval> Presence { get; set; } = [];
    [JsonPropertyName("examiner_utc_offset_minutes")] public int ExaminerUtcOffsetMinutes { get; set; }
}

public sealed class CaseSource
{
    [JsonPropertyName("account")] public string Account { get; set; } = "";
    [JsonPropertyName("browser")] public string Browser { get; set; } = "";
    [JsonPropertyName("profile")] public string Profile { get; set; } = "";
    [JsonPropertyName("signed_in")] public string SignedIn { get; set; } = "";
    [JsonPropertyName("visits")] public int Visits { get; set; }
    [JsonPropertyName("downloads")] public int Downloads { get; set; }
    [JsonPropertyName("status")] public string Status { get; set; } = "";
    [JsonPropertyName("chromium")] public bool Chromium { get; set; }
    /// <summary>Oldest and newest visit held anywhere in the database (not limited to the review period).</summary>
    [JsonPropertyName("earliest_utc")] public DateTime? EarliestUtc { get; set; }
    [JsonPropertyName("latest_utc")] public DateTime? LatestUtc { get; set; }
    [JsonPropertyName("visits_in_database")] public long VisitsInDatabase { get; set; }
    [JsonPropertyName("extras")] public ProfileExtras Extras { get; set; } = new();
}

/// <summary>Profile settings and secondary databases that help explain the history.</summary>
public sealed class ProfileExtras
{
    [JsonPropertyName("extensions")] public List<ExtensionInfo> Extensions { get; set; } = [];
    [JsonPropertyName("startup_setting")] public string StartupSetting { get; set; } = "";
    [JsonPropertyName("startup_urls")] public List<string> StartupUrls { get; set; } = [];
    [JsonPropertyName("last_cleared_utc")] public DateTime? LastClearedUtc { get; set; }
    [JsonPropertyName("engagement")] public List<EngagementEntry> Engagement { get; set; } = [];
    [JsonPropertyName("media")] public List<MediaPlayback> Media { get; set; } = [];
    [JsonPropertyName("media_history")] public string MediaHistoryStatus { get; set; } = "";
    [JsonPropertyName("typed_searches")] public int TypedSearches { get; set; }
    [JsonPropertyName("notes")] public List<string> Notes { get; set; } = [];
}

public sealed class ExtensionInfo
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("enabled")] public bool? Enabled { get; set; }
    [JsonPropertyName("installed_utc")] public DateTime? InstalledUtc { get; set; }
    [JsonPropertyName("source")] public string Source { get; set; } = "";
    /// <summary>The extension's manifest grants it access to every website.</summary>
    [JsonPropertyName("all_sites")] public bool AllSites { get; set; }
}

public sealed class EngagementEntry
{
    [JsonPropertyName("domain")] public string Domain { get; set; } = "";
    /// <summary>Chromium site-engagement score, 0-100: how much the user interacted with the site recently.</summary>
    [JsonPropertyName("score")] public double? Score { get; set; }
    [JsonPropertyName("media_playbacks")] public int? MediaPlaybacks { get; set; }
    [JsonPropertyName("last_utc")] public DateTime? LastUtc { get; set; }
}

public sealed class MediaPlayback
{
    [JsonPropertyName("url")] public string Url { get; set; } = "";
    [JsonPropertyName("domain")] public string Domain { get; set; } = "";
    [JsonPropertyName("watch_seconds")] public double WatchSeconds { get; set; }
    [JsonPropertyName("video")] public bool Video { get; set; }
    [JsonPropertyName("audio")] public bool Audio { get; set; }
    [JsonPropertyName("last_utc")] public DateTime LastUtc { get; set; }
}

public sealed class ToolInfo
{
    [JsonPropertyName("executable")] public string Executable { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("engine_sha256")] public string EngineSha256 { get; set; } = "";
}

/// <summary>Comparison of the target's clock with the examiner's at collection time.</summary>
public sealed class ClockCheck
{
    [JsonPropertyName("method")] public string Method { get; set; } = "Not checked";
    [JsonPropertyName("target_utc")] public DateTime? TargetUtc { get; set; }
    [JsonPropertyName("examiner_utc")] public DateTime? ExaminerUtc { get; set; }
    /// <summary>Target minus examiner, in seconds. Positive means the target's clock was ahead.</summary>
    [JsonPropertyName("offset_seconds")] public double? OffsetSeconds { get; set; }
    [JsonPropertyName("target_utc_offset_minutes")] public int? TargetUtcOffsetMinutes { get; set; }
    [JsonPropertyName("note")] public string Note { get; set; } = "";
}

public sealed class EventLogSummary
{
    /// <summary>"Read", "Not available", or "Not requested".</summary>
    [JsonPropertyName("status")] public string Status { get; set; } = "Not requested";
    [JsonPropertyName("sources")] public List<EventLogSource> Sources { get; set; } = [];
    [JsonPropertyName("events")] public int Events { get; set; }
    [JsonPropertyName("lock_events_recorded")] public bool LockEventsRecorded { get; set; }
    [JsonPropertyName("coverage_start_utc")] public DateTime? CoverageStartUtc { get; set; }
    [JsonPropertyName("coverage_end_utc")] public DateTime? CoverageEndUtc { get; set; }
    [JsonPropertyName("matched_accounts")] public List<string> MatchedAccounts { get; set; } = [];
    [JsonPropertyName("note")] public string Note { get; set; } = "";
}

public sealed class EventLogSource
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("method")] public string Method { get; set; } = "";
    [JsonPropertyName("events")] public int Events { get; set; }
    [JsonPropertyName("earliest_utc")] public DateTime? EarliestUtc { get; set; }
    [JsonPropertyName("latest_utc")] public DateTime? LatestUtc { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = "";
}

public sealed class PresenceInterval
{
    [JsonPropertyName("account")] public string Account { get; set; } = "";
    [JsonPropertyName("start_utc")] public DateTime StartUtc { get; set; }
    [JsonPropertyName("end_utc")] public DateTime EndUtc { get; set; }
    [JsonPropertyName("state")] public string State { get; set; } = "";
}

/// <summary>A visit as stored in records.json.</summary>
public sealed class VisitRecord
{
    public string Id { get; init; } = "";
    public DateTime Utc { get; init; }
    public DateTime Local => Util.ToLocal(Utc);
    public string Account { get; init; } = "";
    public string Browser { get; init; } = "";
    public string Profile { get; init; } = "";
    public string Url { get; init; } = "";
    public string Title { get; init; } = "";
    public string Nav { get; init; } = "";
    public string Init { get; init; } = "";
    public string Origin { get; init; } = "";
    public double Duration { get; init; }
    public string Domain { get; init; } = "";
    public List<string> Match { get; init; } = [];
    public string LocalText => Util.LocalStr(Utc);
    public string FromId { get; init; } = "";
    public string FromUrl { get; init; } = "";
    public string ArrivedVia { get; init; } = "";
    public string Presence { get; init; } = Interpretation.NotChecked;
    public string Automation { get; init; } = "";
    public string Strength { get; init; } = "";
    public string StrengthReason { get; init; } = "";
    public string TypedSearch { get; init; } = "";
    public bool Synced => Origin.StartsWith("Synced", StringComparison.Ordinal);
}

public sealed class DownloadRecord
{
    public string Id { get; init; } = "";
    public DateTime Utc { get; init; }
    public string Account { get; init; } = "";
    public string Browser { get; init; } = "";
    public string Profile { get; init; } = "";
    public string File { get; init; } = "";
    public string Url { get; init; } = "";
    public string Page { get; init; } = "";
    public long Size { get; init; }
    public string State { get; init; } = "";
    public List<string> Match { get; init; } = [];
    public string Domain { get; init; } = "";
    public bool? Opened { get; init; }
    public string Danger { get; init; } = "";
    public string FileNow { get; init; } = "Not checked";
    public long? SizeNow { get; init; }
    public string Sha256 { get; init; } = "";
    public string ZoneId { get; init; } = "";
    public string ZoneHostUrl { get; init; } = "";
    public string ZoneReferrer { get; init; } = "";
}

/// <summary>An examiner-written observation citing one or more records.</summary>
public sealed class Observation
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("records")] public List<string> Records { get; set; } = [];
    [JsonPropertyName("added_utc")] public DateTime AddedUtc { get; set; }
    /// <summary>Other explanations the examiner considered for what the records show.</summary>
    [JsonPropertyName("alternatives")] public string Alternatives { get; set; } = "";
}

/// <summary>Records the examiner hid from the summary report after collection (e.g. special-category personal data).
/// The evidence and the records report are not changed.</summary>
public sealed class Redaction
{
    [JsonPropertyName("records")] public List<string> Records { get; set; } = [];
    [JsonPropertyName("reason")] public string Reason { get; set; } = "";
    [JsonPropertyName("added_utc")] public DateTime AddedUtc { get; set; }
}

/// <summary>A web filter / proxy log imported into the collection to corroborate the browser history.</summary>
public sealed class NetworkLogRef
{
    [JsonPropertyName("file")] public string File { get; set; } = "";
    [JsonPropertyName("original_path")] public string OriginalPath { get; set; } = "";
    [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    [JsonPropertyName("format")] public string Format { get; set; } = "";
    [JsonPropertyName("times_are_utc")] public bool TimesAreUtc { get; set; } = true;
    [JsonPropertyName("user_filter")] public string UserFilter { get; set; } = "";
    [JsonPropertyName("rows")] public int Rows { get; set; }
    [JsonPropertyName("first_utc")] public DateTime? FirstUtc { get; set; }
    [JsonPropertyName("last_utc")] public DateTime? LastUtc { get; set; }
    [JsonPropertyName("added_utc")] public DateTime AddedUtc { get; set; }
}

/// <summary>The examiner's review work for a collection, saved as observations.json in the case folder.</summary>
public sealed class ReviewNotes
{
    [JsonPropertyName("examiner_summary")] public string ExaminerSummary { get; set; } = "";
    [JsonPropertyName("examiner_department")] public string ExaminerDepartment { get; set; } = "";
    [JsonPropertyName("reviewed_by")] public string ReviewedBy { get; set; } = "";
    [JsonPropertyName("observations")] public List<Observation> Observations { get; set; } = [];
    [JsonPropertyName("redactions")] public List<Redaction> Redactions { get; set; } = [];
    [JsonPropertyName("network_logs")] public List<NetworkLogRef> NetworkLogs { get; set; } = [];

    public Dictionary<string, string> RedactedIds() =>
        Redactions.SelectMany(r => r.Records.Select(id => (id, r.Reason))).GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.First().Reason);
}

/// <summary>A collection reopened from its case folder.</summary>
public sealed class LoadedCase
{
    public required string Folder { get; init; }
    public required CaseInfo Info { get; init; }
    public required List<VisitRecord> Visits { get; init; }
    public required List<DownloadRecord> Downloads { get; init; }
    public ReviewNotes Notes { get; set; } = new();
    public string NotesPath => Path.Combine(Folder, "observations.json");
    /// <summary>Collected with HistScope 2.2 (no event logs, navigation or ratings).</summary>
    public bool IsFormat1 => Info.Format == "histscope-case/1";

    public static LoadedCase Open(string folder)
    {
        folder = Path.GetFullPath(folder);
        var casePath = Path.Combine(folder, "case.json");
        var recPath = Path.Combine(folder, "records.json");
        if (!File.Exists(casePath) || !File.Exists(recPath))
            throw new HistScopeException(File.Exists(recPath)
                ? "This collection was made with HistScope 2.1 or earlier and has no case.json. Run a new collection to use review and PDF reports."
                : $"{folder} is not a HistScope collection folder (expected case.json and records.json).");

        var info = JsonSerializer.Deserialize<CaseInfo>(File.ReadAllText(casePath))
                   ?? throw new HistScopeException("case.json could not be read.");
        using var doc = JsonDocument.Parse(File.ReadAllText(recPath));
        var visits = new List<VisitRecord>();
        foreach (var v in doc.RootElement.GetProperty("visits").EnumerateArray())
        {
            var init = S(v, "init");
            var origin = S(v, "origin");
            var presence = S(v, "presence") is { Length: > 0 } p ? p : Interpretation.NotChecked;
            var automation = S(v, "automation");
            var strength = S(v, "strength");
            var reason = S(v, "strength_reason");
            if (strength.Length == 0)
                (strength, reason) = Interpretation.Rate(init, S(v, "nav"), origin, presence, automation, false);
            visits.Add(new VisitRecord
            {
                Id = S(v, "id"), Utc = Utc(S(v, "utc_time")), Account = S(v, "account"), Browser = S(v, "browser"),
                Profile = S(v, "profile"), Url = S(v, "url"), Title = S(v, "title"), Nav = S(v, "nav"), Init = init,
                Origin = origin, Duration = v.TryGetProperty("dur", out var d) ? d.GetDouble() : 0,
                Domain = S(v, "domain"), Match = Arr(v, "match"),
                FromId = S(v, "from_id"), FromUrl = S(v, "from_url"), ArrivedVia = S(v, "arrived_via"), Presence = presence,
                Automation = automation, Strength = strength, StrengthReason = reason, TypedSearch = S(v, "typed_search"),
            });
        }
        var downloads = new List<DownloadRecord>();
        foreach (var x in doc.RootElement.GetProperty("downloads").EnumerateArray())
            downloads.Add(new DownloadRecord
            {
                Id = S(x, "id"), Utc = Utc(S(x, "utc_time")), Account = S(x, "account"), Browser = S(x, "browser"),
                Profile = S(x, "profile"), File = S(x, "file"), Url = S(x, "url"), Page = S(x, "page"),
                Size = x.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0, State = S(x, "state"), Match = Arr(x, "match"),
                Domain = S(x, "domain"),
                Opened = x.TryGetProperty("opened", out var op) && op.ValueKind is JsonValueKind.True or JsonValueKind.False ? op.GetBoolean() : null,
                Danger = S(x, "danger"), FileNow = S(x, "file_now") is { Length: > 0 } fn ? fn : "Not checked",
                SizeNow = x.TryGetProperty("size_now", out var sn) && sn.ValueKind == JsonValueKind.Number ? sn.GetInt64() : null,
                Sha256 = S(x, "sha256"), ZoneId = S(x, "zone_id"), ZoneHostUrl = S(x, "zone_host_url"), ZoneReferrer = S(x, "zone_referrer"),
            });

        var lc = new LoadedCase { Folder = folder, Info = info, Visits = visits, Downloads = downloads };
        if (File.Exists(lc.NotesPath))
            lc.Notes = JsonSerializer.Deserialize<ReviewNotes>(File.ReadAllText(lc.NotesPath)) ?? new ReviewNotes();
        return lc;
    }

    /// <summary>Saves observations.json (writes to a temp file first so a crash can't leave it half-written).</summary>
    public void SaveNotes()
    {
        var tmp = NotesPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Notes, CaseFile.Pretty), new UTF8Encoding(false));
        File.Move(tmp, NotesPath, overwrite: true);
    }

    public void Audit(string message) => CaseFile.AppendAudit(Folder, message);

    private static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static List<string> Arr(JsonElement e, string n) =>
        e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
    private static DateTime Utc(string s) =>
        DateTime.SpecifyKind(DateTime.ParseExact(s, "yyyy-MM-dd HH:mm:ss", Util.Inv), DateTimeKind.Utc);
}

public static class CaseFile
{
    internal static readonly JsonSerializerOptions Pretty = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Create(System.Text.Unicode.UnicodeRanges.All),
    };

    internal static void Write(string folder, CaseInfo info) =>
        File.WriteAllText(Path.Combine(folder, "case.json"), JsonSerializer.Serialize(info, Pretty), new UTF8Encoding(false));

    /// <summary>Appends a timestamped line to the collection's audit log (same format the engine uses).</summary>
    public static void AppendAudit(string folder, string message) =>
        File.AppendAllText(Path.Combine(folder, "audit_log.txt"),
            $"{DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", Util.Inv)}\t{message}\n", new UTF8Encoding(false));
}
