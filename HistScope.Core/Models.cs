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
}

internal sealed class SourceInfo
{
    public string Account { get; init; } = "";
    public string Browser { get; init; } = "";
    public string Profile { get; init; } = "";
    public string ProfileDir { get; init; } = "";
    public string SignedIn { get; init; } = "";
    public int Visits { get; set; }
    public int Downloads { get; set; }
    public string Status { get; set; } = "OK";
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
