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
""";

try
{
    var argv = args.Length == 0 ? Interactive() : args;
    if (argv.Contains("-h") || argv.Contains("--help")) { Console.WriteLine(Usage); return 0; }
    if (argv.Contains("--version")) { Console.WriteLine($"histscope {Engine.Version}"); return 0; }

    var o = Parse(argv);
    var result = Engine.Run(o, Console.WriteLine);
    Console.WriteLine($"\nReference: {result.Reference}");
    Console.WriteLine($"Report: {result.ReportPath}");
    return 0;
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
