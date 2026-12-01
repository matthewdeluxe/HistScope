using System.Globalization;
using System.Text;
using HistScope.Core;

// histscope - command-line front end for HistScope.Core. Run with no arguments for guided prompts.
Console.OutputEncoding = Encoding.UTF8;

const string Usage = """
usage: histscope [--computer NAME | --root PATH] (--user A,B | --all-users)
                 (--days N | --all-history | --from DATE [--to DATE])
                 --subject NAME --examiner NAME --authorization TEXT
                 [--case REF] [--purpose TEXT] [--terms A,B] [--exclude-domains A,B|@file] [--out DIR]

Browser history collection and impartial reporting for authorized workplace investigations.

target:
  --computer NAME          Remote computer name or IP (read via \\NAME\C$). Omit for this computer.
  --share SHARE            Admin share holding the Users folder (default C$)
  --root PATH              Read a Users folder directly, e.g. a mounted forensic image: E:\Users
  --user A,B               Windows profile folder names to examine
  --all-users              Examine every profile on the target (use sparingly)
scope:
  --days N                 Pull the last N days of history (e.g. 1, 7, 30)
  --all-history            Pull all history the browsers still hold
  --from DATE              Start of review period, local time (YYYY-MM-DD[ HH:MM])
  --to DATE                End of review period with --from; a date alone includes that whole day
  --terms A,B              Terms to highlight (never used to filter), or @file
  --exclude-domains A,B    Domains to withhold for privacy (health, legal counsel, EAP...), or @file
review:
  --subject NAME           Employee under review, as it should appear in the report
  --examiner NAME          Name of the person running the collection
  --authorization TEXT     Who authorized it, e.g. 'J. Doe, HR Director, email 2026-11-18'
  --case REF               Optional reference (e.g. an HR ticket). Default: assigned automatically, HS-<date>-<time>
  --purpose TEXT           Neutral statement of what is being reviewed
  --out DIR                Output folder (default: .\HistScope Cases). Collections are grouped
                           by employee name, or by --case when given.
  --pdf                    Also create the summary PDF report after collecting
workstation context:
  --event-logs A,B         Event logs exported from the target (.evtx, or XML from wevtutil qe /f:xml), used
                           when its own logs can't be read directly (e.g. a disk image without a Windows folder)
  --no-event-logs          Don't read the target's Windows event logs (sign-in, lock, sleep)
  --no-download-check      Don't check whether downloaded files are still on the target

summary report:  histscope summarize <collection folder> [analysis options] [--no-pdf]
  Builds HistScope_Summary_<reference>.pdf (and .html) from a collection, including any observations
  the examiner recorded in the app. Needs Microsoft Edge (built into Windows) to create the PDF.
  --network-log FILE       Import a web filter / proxy log (CSV, TSV or W3C) to corroborate the history.
                           It is copied into the collection and hashed. Times are taken as UTC unless
  --network-log-local      is given. --network-user NAME keeps only rows whose user contains NAME.
  --redact IDS --reason R  Redact records (e.g. V000012,V000040) from the summary report, with a reason
analysis options (default to the settings saved in %APPDATA%\HistScope\analysis.json):
  --work-hours HH:MM-HH:MM Working hours, e.g. 08:00-17:00
  --workdays DAYS          e.g. Mon-Fri or Mon,Tue,Thu
  --company-domains A,B    Your organization's own systems (intranet, line-of-business apps), or @file
  --hr-domains A,B         HR / payroll systems in addition to the built-in list, or @file
  --category-list FILE     CSV of domain,category pairs (e.g. exported from your web filter) to add to
                           or override the built-in site categories
  --session-gap MINUTES    Gap that separates browsing sessions (default 30)
  --save-settings          Save these analysis options as the new defaults
""";

try
{
    var argv = args.Length == 0 ? Interactive() : args;
    if (argv.Contains("-h") || argv.Contains("--help")) { Console.WriteLine(Usage); return 0; }
    if (argv.Contains("--version")) { Console.WriteLine($"histscope {Engine.Version}"); return 0; }

    var (settings, pdf, noPdf, rest) = ParseAnalysis(argv);

    if (rest.Length > 0 && rest[0] == "summarize")
    {
        string? netLog = null, netUser = null, redact = null, reason = null;
        var netLocal = false;
        var folder = new List<string>();
        for (var k = 1; k < rest.Length; k++)
        {
            var a = rest[k];
            string Val() => k + 1 < rest.Length ? rest[++k] : throw new UsageException($"argument {a}: expected one argument");
            switch (a)
            {
                case "--network-log": netLog = Val(); break;
                case "--network-user": netUser = Val(); break;
                case "--network-log-local": netLocal = true; break;
                case "--redact": redact = Val(); break;
                case "--reason": reason = Val(); break;
                default: folder.Add(a); break;
            }
        }
        if (folder.Count != 1) throw new UsageException("summarize takes one collection folder");
        var lc = LoadedCase.Open(folder[0]);
        if (netLog is not null)
        {
            var r = NetworkLog.Import(lc, netLog, !netLocal, netUser ?? "");
            Console.WriteLine($"Imported network log: {r.Rows:N0} rows ({r.Format}), {r.File}");
        }
        if (redact is not null)
        {
            if (string.IsNullOrWhiteSpace(reason)) throw new UsageException("--redact needs --reason");
            var ids = redact.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(x => x.ToUpperInvariant()).ToList();
            var known = lc.Visits.Select(v => v.Id).ToHashSet();
            if (ids.FirstOrDefault(x => !known.Contains(x)) is { } bad) throw new HistScopeException($"Record {bad} is not in this collection.");
            lc.Notes.Redactions.Add(new Redaction { Records = ids, Reason = reason.Trim(), AddedUtc = DateTime.UtcNow });
            lc.SaveNotes();
            lc.Audit($"REDACTION added for {string.Join(", ", ids)}: {reason.Trim()}");
        }
        return Summarize(lc, settings, !noPdf);
    }

    var o = Parse(rest);
    var result = Engine.Run(o, Console.WriteLine);
    Console.WriteLine($"\nReference: {result.Reference}");
    Console.WriteLine($"Records report: {result.ReportPath}");
    return pdf ? Summarize(LoadedCase.Open(result.CaseFolder), settings, true) : 0;
}
catch (UsageException e)
{
    Console.Error.WriteLine(Usage.Split("\n\n")[0]);
    Console.Error.WriteLine($"histscope: error: {e.Message}");
    return 2;
}
catch (HistScopeException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}

static int Summarize(LoadedCase lc, AnalysisSettings settings, bool pdf)
{
    var s = SummaryReport.Generate(lc, settings, pdf, m => Console.WriteLine("  " + m));
    Console.WriteLine($"\nSummary (HTML): {s.HtmlPath}");
    if (s.PdfPath is not null) Console.WriteLine($"Summary (PDF):  {s.PdfPath}");
    if (s.PdfError is not null) { Console.Error.WriteLine($"PDF not created: {s.PdfError}"); return 3; }
    return 0;
}

// Analysis options start from the examiner's saved settings (%APPDATA%\HistScope\analysis.json).
static (AnalysisSettings Settings, bool Pdf, bool NoPdf, string[] Remaining) ParseAnalysis(string[] argv)
{
    var s = AnalysisSettings.Load();
    bool pdf = false, noPdf = false, save = false;
    var rest = new List<string>();
    for (var i = 0; i < argv.Length; i++)
    {
        var a = argv[i];
        string Val() => i + 1 < argv.Length ? argv[++i] : throw new UsageException($"argument {a}: expected one argument");
        switch (a)
        {
            case "--pdf": pdf = true; break;
            case "--no-pdf": noPdf = true; break;
            case "--save-settings": save = true; break;
            case "--work-hours":
                var wh = Val().Split('-', StringSplitOptions.TrimEntries);
                if (wh.Length != 2) throw new UsageException("argument --work-hours: expected HH:MM-HH:MM, e.g. 08:00-17:00");
                (s.WorkStart, s.WorkEnd) = (wh[0], wh[1]);
                break;
            case "--workdays": s.WorkDays = AnalysisSettings.ParseDays(Val()); break;
            case "--company-domains": s.CompanyDomains = Lists.Split(Val()); break;
            case "--hr-domains": s.HrDomains = Lists.Split(Val()); break;
            case "--category-list":
                foreach (var (d, c) in AnalysisSettings.ReadCategoryList(Val())) s.CustomCategories[d] = c;
                break;
            case "--session-gap":
                var g = Val();
                s.SessionGapMinutes = int.TryParse(g, out var m) ? m : throw new UsageException($"argument --session-gap: invalid number: '{g}'");
                break;
            default: rest.Add(a); break;
        }
    }
    s.Validate();
    if (save) { s.Save(); Console.WriteLine($"Analysis settings saved to {AnalysisSettings.DefaultPath}"); }
    return (s, pdf, noPdf, rest.ToArray());
}

static CollectionOptions Parse(string[] argv)
{
    var o = new CollectionOptions();
    var seen = new HashSet<string>();
    for (var i = 0; i < argv.Length; i++)
    {
        var a = argv[i];
        string Val() => i + 1 < argv.Length ? argv[++i] : throw new UsageException($"argument {a}: expected one argument");
        seen.Add(a);
        switch (a)
        {
            case "--computer": o.Computer = Val(); break;
            case "--share": o.Share = Val(); break;
            case "--root": o.Root = Val(); break;
            case "--user": o.Users = Val().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(); break;
            case "--all-users": o.AllUsers = true; break;
            case "--days":
                var d = Val();
                o.Days = double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                    ? n : throw new UsageException($"argument --days: invalid number: '{d}'");
                break;
            case "--all-history": o.AllHistory = true; break;
            case "--from": o.From = Val(); break;
            case "--to": o.To = Val(); break;
            case "--terms": o.Terms = Lists.Split(Val()); break;
            case "--exclude-domains": o.ExcludeDomains = Lists.Split(Val()); break;
            case "--case": o.CaseId = Val(); break;
            case "--examiner": o.Examiner = Val(); break;
            case "--authorization": o.Authorization = Val(); break;
            case "--subject": o.Subject = Val(); break;
            case "--purpose": o.Purpose = Val(); break;
            case "--out": o.OutDir = Val(); break;
            case "--event-logs": o.EventLogFiles = Val().Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(); break;
            case "--no-event-logs": o.ReadEventLogs = false; break;
            case "--no-download-check": o.CheckDownloads = false; break;
            default: throw new UsageException($"unrecognized argument: {a}");
        }
    }
    if (seen.Contains("--user") == seen.Contains("--all-users"))
        throw new UsageException("one of the arguments --user --all-users is required");
    if (new[] { "--days", "--all-history", "--from" }.Count(seen.Contains) != 1)
        throw new UsageException("one of the arguments --from --days --all-history is required");
    foreach (var req in new[] { "--subject", "--examiner", "--authorization" })
        if (!seen.Contains(req)) throw new UsageException($"the following argument is required: {req}");
    return o;
}

static string[] Interactive()
{
    Console.WriteLine($"HistScope {Engine.Version} - guided mode (press Enter to accept [defaults])\n");
    string Ask(string prompt, string def = "", bool required = false)
    {
        while (true)
        {
            Console.Write($"{prompt}{(def.Length > 0 ? $" [{def}]" : "")}: ");
            var v = (Console.ReadLine() ?? "").Trim();
            if (v.Length == 0) v = def;
            if (v.Length > 0 || !required) return v;
            Console.WriteLine("  This field is required.");
        }
    }
    var a = new List<string>();
    var comp = Ask("Computer name (blank = this computer)");
    if (comp.Length > 0) a.AddRange(["--computer", comp]);
    var users = Ask("Windows profile folder(s) to examine, comma-separated (or * for all)", required: true);
    a.AddRange(users == "*" ? ["--all-users"] : ["--user", users]);
    var period = Ask("History to pull: number of days, 'all', or a start date YYYY-MM-DD", "30");
    if (period.Equals("all", StringComparison.OrdinalIgnoreCase)) a.Add("--all-history");
    else if (double.TryParse(period, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) a.AddRange(["--days", period]);
    else a.AddRange(["--from", period, "--to", Ask("Review period end, inclusive (YYYY-MM-DD)", DateTime.Today.ToString("yyyy-MM-dd"))]);
    a.AddRange(["--subject", Ask("Employee under review (name as it should appear)", required: true)]);
    a.AddRange(["--examiner", Ask("Examiner name", Environment.UserName)]);
    a.AddRange(["--authorization", Ask("Authorized by (name, title, reference/date)", required: true)]);
    a.AddRange(["--purpose", Ask("Purpose / allegation scope (neutral wording)")]);
    var t = Ask("Scope terms to flag, comma-separated (optional)");
    if (t.Length > 0) a.AddRange(["--terms", t]);
    var x = Ask("Domains to withhold for privacy, comma-separated or @file (optional)");
    if (x.Length > 0) a.AddRange(["--exclude-domains", x]);
    a.AddRange(["--out", Ask("Output folder", "HistScope Cases")]);
    return a.ToArray();
}

sealed class UsageException(string message) : Exception(message);
