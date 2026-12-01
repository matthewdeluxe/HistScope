using System.Globalization;
using System.Text;

namespace HistScope.Core;

/// <summary>One request in a web filter / proxy / firewall log.</summary>
public sealed record NetEntry(DateTime Utc, string Domain, string User, string Category, string Action);

/// <summary>Imports web filter and proxy logs (CSV/TSV with a header row, or W3C extended format) so browser history
/// can be checked against network records kept by a separate system.</summary>
public static class NetworkLog
{
    private static readonly string[] TimeCols = ["timestamp", "datetime", "eventtime", "time", "logtime", "receivetime", "generatedtime", "starttime", "date", "_time", "ts"];
    private static readonly string[] HostCols = ["hostname", "host", "urlhostname", "desthost", "destinationhost", "dhost", "serverhost", "sitename", "domain", "fqdn",
                                                 "cshost", "rhost", "dest", "destination", "url", "requesturl", "fullurl", "uri", "csuri", "requesturi"];
    private static readonly string[] UserCols = ["user", "username", "login", "srcuser", "sourceuser", "csusername", "userid", "useremail", "userprincipalname", "suser"];
    private static readonly string[] CategoryCols = ["category", "urlcategory", "categories", "cscategories", "urlcat", "webcategory"];
    private static readonly string[] ActionCols = ["action", "disposition", "result", "scfilterresult", "verdict", "saction"];

    /// <summary>Copies a log into the collection (imports\network), records its hash in the audit log and the review notes.</summary>
    public static NetworkLogRef Import(LoadedCase c, string path, bool timesAreUtc, string userFilter)
    {
        var (entries, format) = Parse(path, timesAreUtc, userFilter);
        if (entries.Count == 0)
            throw new HistScopeException("No usable rows were found. The log needs a header row with a time column and a host, domain or URL column " +
                                         "(CSV, TSV, or W3C extended format with a #Fields line).");
        var dir = Path.Combine(c.Folder, "imports", "network");
        Directory.CreateDirectory(dir);
        var name = Util.SafeName(Path.GetFileName(path));
        var dest = Path.Combine(dir, name);
        for (var n = 2; File.Exists(dest); n++) dest = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)}_{n}{Path.GetExtension(name)}");
        File.Copy(path, dest);
        File.SetAttributes(dest, File.GetAttributes(dest) | FileAttributes.ReadOnly);
        var r = new NetworkLogRef
        {
            File = Path.GetRelativePath(c.Folder, dest), OriginalPath = Path.GetFullPath(path), Sha256 = Util.Sha256File(dest), Format = format,
            TimesAreUtc = timesAreUtc, UserFilter = userFilter.Trim(), Rows = entries.Count,
            FirstUtc = entries.Min(e => e.Utc), LastUtc = entries.Max(e => e.Utc), AddedUtc = DateTime.UtcNow,
        };
        if (Util.Sha256File(path) != r.Sha256) throw new HistScopeException("The copied log did not match the original. Try again.");
        c.Notes.NetworkLogs.Add(r);
        c.SaveNotes();
        c.Audit($"NETWORK LOG imported {r.OriginalPath} -> {r.File} sha256={r.Sha256} format={format} rows={r.Rows} " +
                $"times={(timesAreUtc ? "UTC" : "local")} user_filter='{r.UserFilter}'");
        return r;
    }

    public static List<NetEntry> Load(LoadedCase c, NetworkLogRef r) =>
        Parse(Path.Combine(c.Folder, r.File), r.TimesAreUtc, r.UserFilter).Entries;

    public static (List<NetEntry> Entries, string Format) Parse(string path, bool timesAreUtc, string userFilter)
    {
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        var list = new List<NetEntry>();
        string[]? header = null;
        char delim = ',';
        var format = "CSV";
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line.Length == 0) continue;
            if (line.StartsWith("#Fields:", StringComparison.OrdinalIgnoreCase))
            {
                header = line[8..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Norm).ToArray();
                delim = ' ';
                format = "W3C extended";
                continue;
            }
            if (line.StartsWith('#')) continue;
            if (header is null)
            {
                delim = new[] { ',', '\t', ';', '|' }.OrderByDescending(d => line.Count(ch => ch == d)).First();
                format = delim switch { '\t' => "TSV", ';' => "CSV (semicolon)", '|' => "Pipe-delimited", _ => "CSV" };
                header = Split(line, delim).Select(Norm).ToArray();
                continue;
            }
            var f = Split(line, delim);
            string Col(string[] names)
            {
                foreach (var n in names)
                {
                    var i = Array.IndexOf(header, n);
                    if (i >= 0 && i < f.Count && f[i] is { Length: > 0 } v && v != "-") return v;
                }
                return "";
            }
            var dateCol = Array.IndexOf(header, "date");
            var timeCol = Array.IndexOf(header, "time");
            var when = dateCol >= 0 && timeCol >= 0 && dateCol < f.Count && timeCol < f.Count
                ? ParseTime($"{f[dateCol]} {f[timeCol]}", timesAreUtc)
                : ParseTime(Col(TimeCols), timesAreUtc);
            if (when is null) continue;
            var host = Col(HostCols);
            if (host.Length == 0 && Col(["csuristem"]) is { Length: > 0 }) host = Col(["cshost", "rhost", "shost"]);
            var dom = host.Contains("://", StringComparison.Ordinal) ? Util.DomainOf(host) : Util.DomainOf("http://" + host.Split('/')[0]);
            if (dom.Length == 0) continue;
            var user = Col(UserCols);
            if (userFilter.Trim().Length > 0 && !user.Contains(userFilter.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            list.Add(new NetEntry(when.Value, dom, user, Col(CategoryCols), Col(ActionCols)));
        }
        return (list.OrderBy(e => e.Utc).ToList(), format);
    }

    private static string Norm(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()) is { Length: > 0 } n ? n : s;

    private static List<string> Split(string line, char delim)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else sb.Append(ch);
            }
            else if (ch == '"') quoted = true;
            else if (ch == delim) { result.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(ch);
        }
        result.Add(sb.ToString().Trim());
        return result;
    }

    private static DateTime? ParseTime(string s, bool utc)
    {
        s = s.Trim().Trim('[', ']');
        if (s.Length == 0) return null;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n > 1e8)
            return n > 1e11 ? Util.UnixEpoch.AddMilliseconds(n) : Util.UnixEpoch.AddSeconds(n);
        var style = utc ? DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal : DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal;
        if (DateTime.TryParseExact(s, ["dd/MMM/yyyy:HH:mm:ss zzz", "dd/MMM/yyyy:HH:mm:ss"], CultureInfo.InvariantCulture, style, out var d)) return d;
        if (DateTime.TryParse(s, CultureInfo.InvariantCulture, style, out d)) return d;
        return null;
    }
}
