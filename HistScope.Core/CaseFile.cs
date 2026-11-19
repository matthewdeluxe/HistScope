using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HistScope.Core;

/// <summary>Collection metadata saved as case.json, so a collection can be reopened for review and reporting.</summary>
public sealed class CaseInfo
{
    [JsonPropertyName("format")] public string Format { get; set; } = "histscope-case/1";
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
}

/// <summary>An examiner-written observation citing one or more records.</summary>
public sealed class Observation
{
    [JsonPropertyName("text")] public string Text { get; set; } = "";
    [JsonPropertyName("records")] public List<string> Records { get; set; } = [];
    [JsonPropertyName("added_utc")] public DateTime AddedUtc { get; set; }
}

/// <summary>The examiner's review work for a collection, saved as observations.json in the case folder.</summary>
public sealed class ReviewNotes
{
    [JsonPropertyName("examiner_summary")] public string ExaminerSummary { get; set; } = "";
    [JsonPropertyName("examiner_department")] public string ExaminerDepartment { get; set; } = "";
    [JsonPropertyName("reviewed_by")] public string ReviewedBy { get; set; } = "";
    [JsonPropertyName("observations")] public List<Observation> Observations { get; set; } = [];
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
            visits.Add(new VisitRecord
            {
                Id = S(v, "id"), Utc = Utc(S(v, "utc_time")), Account = S(v, "account"), Browser = S(v, "browser"),
                Profile = S(v, "profile"), Url = S(v, "url"), Title = S(v, "title"), Nav = S(v, "nav"), Init = S(v, "init"),
                Origin = S(v, "origin"), Duration = v.TryGetProperty("dur", out var d) ? d.GetDouble() : 0,
                Domain = S(v, "domain"), Match = Arr(v, "match"),
            });
        var downloads = new List<DownloadRecord>();
        foreach (var x in doc.RootElement.GetProperty("downloads").EnumerateArray())
            downloads.Add(new DownloadRecord
            {
                Id = S(x, "id"), Utc = Utc(S(x, "utc_time")), Account = S(x, "account"), Browser = S(x, "browser"),
                Profile = S(x, "profile"), File = S(x, "file"), Url = S(x, "url"), Page = S(x, "page"),
                Size = x.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0, State = S(x, "state"), Match = Arr(x, "match"),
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
