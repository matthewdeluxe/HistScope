namespace HistScope.Core;

/// <summary>Everything the examiner specifies for one collection.</summary>
public sealed class CollectionOptions
{
    // Target: Computer (via \\NAME\Share\Users), Root (a Users folder, e.g. mounted image), or neither (this computer).
    public string? Computer { get; set; }
    public string Share { get; set; } = "C$";
    public string? Root { get; set; }

    // Accounts: explicit profile folder names, or AllUsers.
    public List<string> Users { get; set; } = [];
    public bool AllUsers { get; set; }

    // Period: exactly one of Days, AllHistory, or From (with optional To). Dates are local time strings
    // "YYYY-MM-DD[ HH:MM[:SS]]"; a date-only To includes that whole day.
    public double? Days { get; set; }
    public bool AllHistory { get; set; }
    public string? From { get; set; }
    public string? To { get; set; }

    public List<string> Terms { get; set; } = [];
    public List<string> ExcludeDomains { get; set; } = [];

    /// <summary>Event log files exported from the target (.evtx, or XML from wevtutil / Event Viewer), used when the
    /// target's own logs can't be read directly. They are copied into the evidence folder like any other source.</summary>
    public List<string> EventLogFiles { get; set; } = [];
    /// <summary>Read the target's Windows event logs (sign-in, lock, sleep) to show whether the workstation was in use.</summary>
    public bool ReadEventLogs { get; set; } = true;
    /// <summary>Check whether downloaded files still exist on the target, and record their hash and download origin.</summary>
    public bool CheckDownloads { get; set; } = true;

    /// <summary>Optional external reference (HR ticket, matter number). When blank, a reference such as
    /// HS-20261119-081502 is assigned from the collection start time.</summary>
    public string CaseId { get; set; } = "";
    public string Examiner { get; set; } = "";
    public string Authorization { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Purpose { get; set; } = "";

    public string OutDir { get; set; } = "HistScope Cases";
}

public sealed class CollectionResult
{
    public required string Reference { get; init; }
    public required string CaseFolder { get; init; }
    public required string ReportPath { get; init; }
    public int Visits { get; init; }
    public int Downloads { get; init; }
    public int Withheld { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];
}

/// <summary>A problem the examiner must fix (bad input, unreachable target). Message is user-facing.</summary>
public sealed class HistScopeException(string message) : Exception(message);

internal sealed record RecordContext(string Account, string Browser, string Profile, string SignedIn);

internal sealed class Visit
{
    public required RecordContext Ctx { get; init; }
    public DateTime When { get; init; }           // UTC
    public string Url { get; init; } = "";
    public string Title { get; init; } = "";
    public string Nav { get; init; } = "";
    public string Init { get; init; } = "";
    public string Origin { get; init; } = "";
    public double Duration { get; init; }         // seconds, 1 decimal
    public long VisitCount { get; init; }
    public long TypedCount { get; init; }
    public string Domain { get; set; } = "";
    public List<string> Match { get; set; } = [];
    public string Id { get; set; } = "";

    // ---- navigation, as stored by the browser
    public string SourceKey { get; init; } = "";  // identifies the database the visit came from
    public long NativeId { get; init; }           // the browser's own visit id
    public long FromNativeId { get; init; }       // referring visit (0 = none)
    public string FromUrl { get; set; } = "";     // address of the referring visit, if recorded
    public string OpenerUrl { get; set; } = "";   // page that opened this one in a new tab (Chromium)
    public string ExternalReferrer { get; set; } = "";
    public bool FromOtherApp { get; init; }       // opened by another application (e.g. an email link)
    public bool HomePage { get; init; }           // the browser's home or start-up page
    public uint CoreTransition { get; init; } = 99;
    public string TypedSearch { get; init; } = "";  // term from the browser's own typed-search table

    // ---- interpretation (set after collection, from fixed rules)
    public string FromId { get; set; } = "";
    public string ArrivedVia { get; set; } = "";
    public string Presence { get; set; } = Interpretation.NotChecked;
    public string Automation { get; set; } = "";
    public string Strength { get; set; } = "";
    public string StrengthReason { get; set; } = "";
}

internal sealed class Download
{
    public required RecordContext Ctx { get; init; }
    public DateTime When { get; init; }           // UTC
    public string File { get; init; } = "";
    public string Url { get; init; } = "";
    public string Page { get; init; } = "";
    public long Size { get; init; }
    public string State { get; init; } = "";
    public string Mime { get; init; } = "";
    public string Domain { get; set; } = "";
    public List<string> Match { get; set; } = [];
    public string Id { get; set; } = "";
    public bool? Opened { get; init; }
    public string Danger { get; init; } = "";
    // ---- checked on the target after collection
    public string FileNow { get; set; } = "Not checked";
    public long? SizeNow { get; set; }
    public string Sha256 { get; set; } = "";
    public string ZoneId { get; set; } = "";
    public string ZoneHostUrl { get; set; } = "";
    public string ZoneReferrer { get; set; } = "";
}

internal sealed class SourceInfo
{
    public string Account { get; init; } = "";
    public string Browser { get; init; } = "";
    public string Profile { get; init; } = "";
    public string ProfileDir { get; init; } = "";
    public string SignedIn { get; init; } = "";
    public bool Chromium { get; init; }
    public int Visits { get; set; }
    public int Downloads { get; set; }
    public string Status { get; set; } = "OK";
    public DateTime? EarliestUtc { get; set; }
    public DateTime? LatestUtc { get; set; }
    public long VisitsInDatabase { get; set; }
    public ProfileExtras Extras { get; set; } = new();
}

internal sealed class ManifestEntry
{
    public string Source { get; init; } = "";
    public string EvidenceCopy { get; init; } = "";
    public long? Size { get; set; }
    public string? SourceModifiedUtc { get; set; }
    public string? Sha256 { get; set; }
    public bool? CopyVerified { get; set; }
    public bool? SourceUnchanged { get; set; }
    public string? Error { get; set; }
}
