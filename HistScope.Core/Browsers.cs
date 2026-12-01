using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HistScope.Core;

/// <summary>Browser locations, profile discovery, and history-database parsers.</summary>
internal static class Browsers
{
    public static readonly (string Name, string RelPath)[] Chromium =
    [
        ("Google Chrome", @"AppData\Local\Google\Chrome\User Data"),
        ("Microsoft Edge", @"AppData\Local\Microsoft\Edge\User Data"),
        ("Brave", @"AppData\Local\BraveSoftware\Brave-Browser\User Data"),
        ("Vivaldi", @"AppData\Local\Vivaldi\User Data"),
        ("Chromium", @"AppData\Local\Chromium\User Data"),
        ("Yandex", @"AppData\Local\Yandex\YandexBrowser\User Data"),
        ("Opera", @"AppData\Roaming\Opera Software\Opera Stable"),
        ("Opera GX", @"AppData\Roaming\Opera Software\Opera GX Stable"),
    ];

    public static readonly (string Name, string RelPath)[] Gecko =
    [
        ("Mozilla Firefox", @"AppData\Roaming\Mozilla\Firefox"),
        ("LibreWolf", @"AppData\Roaming\librewolf"),
        ("Waterfox", @"AppData\Roaming\Waterfox"),
    ];

    // Chromium page-transition core types -> (description, initiation category)
    private static readonly Dictionary<uint, (string, string)> CrCore = new()
    {
        [0] = ("Link", "Undetermined"),
        [1] = ("Typed in address bar", "User action"),
        [2] = ("Bookmark", "User action"),
        [3] = ("Embedded frame (automatic)", "Automatic"),
        [4] = ("Embedded frame (clicked)", "User action"),
        [5] = ("Address-bar suggestion", "User action"),
        [6] = ("Start-up / opened by another app", "Automatic"),
        [7] = ("Form submission", "User action"),
        [8] = ("Reload / session restore", "Undetermined"),
        [9] = ("Search keyword", "User action"),
        [10] = ("Search keyword (generated)", "Automatic"),
    };
    private const uint CrForwardBack = 0x01000000, CrClientRedirect = 0x40000000, CrServerRedirect = 0x80000000;
    private static readonly Dictionary<long, string> CrSource = new()
    {
        [0] = "Synced from another device", [2] = "Added by extension",
        [3] = "Imported (Firefox)", [4] = "Imported (IE)", [5] = "Imported (Safari)",
    };
    private static readonly Dictionary<long, string> CrDlState = new()
    {
        [0] = "In progress", [1] = "Complete", [2] = "Cancelled", [3] = "Interrupted", [4] = "Interrupted",
    };
    private static readonly Dictionary<long, (string, string)> FfType = new()
    {
        [1] = ("Link", "Undetermined"),
        [2] = ("Typed in address bar", "User action"),
        [3] = ("Bookmark", "User action"),
        [4] = ("Embedded content", "Automatic"),
        [5] = ("Permanent redirect", "Redirect"),
        [6] = ("Temporary redirect", "Redirect"),
        [7] = ("Download", "Undetermined"),
        [8] = ("Link inside frame", "Undetermined"),
        [9] = ("Reload", "Undetermined"),
    };

    public static readonly string[] InitOrder = ["User action", "Undetermined", "Redirect", "Automatic"];

    // ------------------------------------------------------------ discovery
    public record Profile(string Dir, string Name, string SignedIn);

    public static IEnumerable<Profile> ChromiumProfiles(string baseDir)
    {
        var info = new Dictionary<string, (string name, string user)>(StringComparer.Ordinal);
        var ls = Path.Combine(baseDir, "Local State");
        if (File.Exists(ls))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ls));
                if (doc.RootElement.TryGetProperty("profile", out var p) && p.TryGetProperty("info_cache", out var cache)
                    && cache.ValueKind == JsonValueKind.Object)
                    foreach (var e in cache.EnumerateObject())
                        info[e.Name] = (Prop(e.Value, "name"), Prop(e.Value, "user_name"));
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
        }
        var candidates = new List<string> { baseDir };
        candidates.AddRange(Directory.GetDirectories(baseDir).Order(StringComparer.OrdinalIgnoreCase));
        foreach (var d in candidates)
        {
            if (!File.Exists(Path.Combine(d, "History"))) continue;
            var dirName = Path.GetFileName(d);
            var meta = d != baseDir && info.TryGetValue(dirName, out var m) ? m : ("", "");
            yield return new Profile(d, meta.Item1 is { Length: > 0 } n ? n : dirName, meta.Item2);
        }
    }

    private static string Prop(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    public static IEnumerable<Profile> GeckoProfiles(string baseDir)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var ini = Path.Combine(baseDir, "profiles.ini");
        if (File.Exists(ini))
        {
            try
            {
                string? path = null, name = null;
                void Flush() { if (path is not null) names[path.Replace('\\', '/').TrimEnd('/').Split('/')[^1]] = name ?? ""; path = name = null; }
                foreach (var raw in File.ReadAllLines(ini))
                {
                    var line = raw.Trim();
                    if (line.StartsWith('[')) { Flush(); continue; }
                    var eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    var k = line[..eq].Trim();
                    var v = line[(eq + 1)..].Trim();
                    if (k.Equals("Path", StringComparison.OrdinalIgnoreCase)) path = v;
                    else if (k.Equals("Name", StringComparison.OrdinalIgnoreCase)) name = v;
                }
                Flush();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var profRoot = Path.Combine(baseDir, "Profiles");
        if (!Directory.Exists(profRoot)) yield break;
        foreach (var d in Directory.GetDirectories(profRoot).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(Path.Combine(d, "places.sqlite"))) continue;
            var dn = Path.GetFileName(d);
            yield return new Profile(d, names.TryGetValue(dn, out var n) && n.Length > 0 ? n : dn, "");
        }
    }

    // ------------------------------------------------------------ parsers
    private static SqliteConnection Open(string db)
    {
        var con = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = db, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        con.Open();
        return con;
    }

    private static bool TableExists(SqliteConnection con, string name)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$n";
        cmd.Parameters.AddWithValue("$n", name);
        return cmd.ExecuteScalar() is not null;
    }

    private static HashSet<string> Columns(SqliteConnection con, string table)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        using var cmd = con.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({table})";
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(1));
        return set;
    }

    private static string S(SqliteDataReader r, int i) => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), Util.Inv) ?? "";
    private static long L(SqliteDataReader r, int i) => r.IsDBNull(i) ? 0 : r.GetValue(i) is long l ? l : Convert.ToInt64(r.GetValue(i), Util.Inv);
    private static long? LN(SqliteDataReader r, int i) => r.IsDBNull(i) ? null : L(r, i);

    private static SqliteDataReader Query(SqliteConnection con, string sql, long a, long b)
    {
        var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("$a", a);
        cmd.Parameters.AddWithValue("$b", b);
        return cmd.ExecuteReader();
    }

    public sealed record Parsed(List<Visit> Visits, List<Download> Downloads, DateTime? Earliest, DateTime? Latest, long Count, int TypedSearches);

    private const uint CrHomePage = 0x04000000, CrFromApi = 0x08000000;
    private static readonly Dictionary<long, string> CrDanger = new()
    {
        [1] = "Dangerous file type", [2] = "Dangerous site", [3] = "Dangerous content", [4] = "Possibly dangerous content",
        [5] = "Uncommon file", [6] = "Warned; user chose to keep it", [7] = "Dangerous host", [8] = "Possibly unwanted software",
    };

    public static Parsed ParseChromium(string db, DateTime start, DateTime end, RecordContext ctx, string sourceKey)
    {
        var visits = new List<Visit>();
        var downloads = new List<Download>();
        using var con = Open(db);
        long a = Util.ToMicros(start, Util.WebKitEpoch), b = Util.ToMicros(end, Util.WebKitEpoch);

        var vc = Columns(con, "visits");
        var dur = vc.Contains("visit_duration") ? "v.visit_duration" : "0";
        var orig = vc.Contains("originator_cache_guid") ? "v.originator_cache_guid" : "''";
        var src = TableExists(con, "visit_source") ? "(SELECT s.source FROM visit_source s WHERE s.id=v.id)" : "NULL";
        var from = vc.Contains("from_visit") ? "v.from_visit" : "0";
        var fromUrl = vc.Contains("from_visit") ? "(SELECT fu.url FROM visits fv JOIN urls fu ON fu.id=fv.url WHERE fv.id=v.from_visit)" : "''";
        var opener = vc.Contains("opener_visit") ? "(SELECT ou.url FROM visits ov JOIN urls ou ON ou.id=ov.url WHERE ov.id=v.opener_visit)" : "''";
        var extRef = vc.Contains("external_referrer_url") ? "v.external_referrer_url" : "''";
        var hasTerms = TableExists(con, "keyword_search_terms");
        var term = hasTerms ? "(SELECT k.term FROM keyword_search_terms k WHERE k.url_id=u.id LIMIT 1)" : "''";
        var q = $"SELECT u.url, u.title, v.visit_time, v.transition, {dur}, {orig}, {src}, u.visit_count, u.typed_count, " +
                $"v.id, {from}, {fromUrl}, {opener}, {extRef}, {term} " +
                "FROM visits v JOIN urls u ON u.id=v.url WHERE v.visit_time>=$a AND v.visit_time<$b ORDER BY v.visit_time";
        using (var r = Query(con, q, a, b))
        {
            while (r.Read())
            {
                if (Util.FromMicros(L(r, 2), Util.WebKitEpoch) is not { } when) continue;
                var tr = (uint)(L(r, 3) & 0xFFFFFFFF);
                var (nav, init) = CrCore.TryGetValue(tr & 0xFF, out var c) ? c : ($"Type {tr & 0xFF}", "Undetermined");
                if ((tr & (CrClientRedirect | CrServerRedirect)) != 0) { nav += " -> redirect"; init = "Redirect"; }
                if ((tr & CrForwardBack) != 0) nav += " (back/forward)";
                var source = LN(r, 6);
                var origin = source is { } sv && CrSource.TryGetValue(sv, out var o) ? o
                           : S(r, 5).Length > 0 ? "Synced from another device" : "This device";
                visits.Add(new Visit
                {
                    Ctx = ctx, When = when, Url = S(r, 0), Title = S(r, 1), Nav = nav, Init = init, Origin = origin,
                    Duration = Math.Round(L(r, 4) / 1e6, 1, MidpointRounding.ToEven), VisitCount = L(r, 7), TypedCount = L(r, 8),
                    SourceKey = sourceKey, NativeId = L(r, 9), FromNativeId = L(r, 10), FromUrl = S(r, 11), OpenerUrl = S(r, 12),
                    ExternalReferrer = S(r, 13), TypedSearch = S(r, 14),
                    FromOtherApp = (tr & CrFromApi) != 0, HomePage = (tr & CrHomePage) != 0, CoreTransition = tr & 0xFF,
                });
            }
        }

        if (TableExists(con, "downloads"))
        {
            var dc = Columns(con, "downloads");
            var mime = dc.Contains("mime_type") ? "d.mime_type" : "''";
            var tab = dc.Contains("tab_url") ? "d.tab_url" : "''";
            var opened = dc.Contains("opened") ? "d.opened" : "NULL";
            var danger = dc.Contains("danger_type") ? "d.danger_type" : "NULL";
            var chain = TableExists(con, "downloads_url_chains")
                ? "(SELECT c.url FROM downloads_url_chains c WHERE c.id=d.id ORDER BY c.chain_index DESC LIMIT 1)" : "''";
            var dq = $"SELECT d.target_path, d.start_time, d.received_bytes, d.total_bytes, d.state, {mime}, {tab}, " +
                     $"d.referrer, {chain}, {opened}, {danger} FROM downloads d WHERE d.start_time>=$a AND d.start_time<$b ORDER BY d.start_time";
            using var r = Query(con, dq, a, b);
            while (r.Read())
            {
                if (Util.FromMicros(L(r, 1), Util.WebKitEpoch) is not { } when) continue;
                var total = L(r, 3);
                var tabUrl = S(r, 6);
                var state = LN(r, 4);
                downloads.Add(new Download
                {
                    Ctx = ctx, When = when, File = S(r, 0), Url = S(r, 8),
                    Page = tabUrl.Length > 0 ? tabUrl : S(r, 7),
                    Size = total != 0 ? total : L(r, 2),
                    State = state is { } st && CrDlState.TryGetValue(st, out var sn) ? sn : (state?.ToString(Util.Inv) ?? "None"),
                    Mime = S(r, 5),
                    Opened = LN(r, 9) is { } op ? op != 0 : null,
                    Danger = LN(r, 10) is { } dg && CrDanger.TryGetValue(dg, out var dn) ? dn : "",
                });
            }
        }

        var (first, last, count) = Extent(con, "SELECT MIN(visit_time), MAX(visit_time), COUNT(*) FROM visits WHERE visit_time>0", Util.WebKitEpoch);
        var typed = 0;
        if (hasTerms)
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM keyword_search_terms";
            typed = Convert.ToInt32(cmd.ExecuteScalar(), Util.Inv);
        }
        return new Parsed(visits, downloads, first, last, count, typed);
    }

    private static (DateTime?, DateTime?, long) Extent(SqliteConnection con, string sql, DateTime epoch)
    {
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        if (!r.Read() || r.IsDBNull(0)) return (null, null, 0);
        return (Util.FromMicros(L(r, 0), epoch), Util.FromMicros(L(r, 1), epoch), L(r, 2));
    }

    public static Parsed ParseGecko(string db, DateTime start, DateTime end, RecordContext ctx, string sourceKey)
    {
        var visits = new List<Visit>();
        var downloads = new List<Download>();
        using var con = Open(db);
        long a = Util.ToMicros(start, Util.UnixEpoch), b = Util.ToMicros(end, Util.UnixEpoch);

        const string q = "SELECT p.url, p.title, v.visit_date, v.visit_type, p.visit_count, p.typed, v.id, v.from_visit, " +
                         "(SELECT fp.url FROM moz_historyvisits fv JOIN moz_places fp ON fp.id=fv.place_id WHERE fv.id=v.from_visit) " +
                         "FROM moz_historyvisits v JOIN moz_places p ON p.id=v.place_id " +
                         "WHERE v.visit_date>=$a AND v.visit_date<$b ORDER BY v.visit_date";
        using (var r = Query(con, q, a, b))
        {
            while (r.Read())
            {
                if (Util.FromMicros(L(r, 2), Util.UnixEpoch) is not { } when) continue;
                var vt = L(r, 3);
                var (nav, init) = FfType.TryGetValue(vt, out var t) ? t : ($"Type {vt}", "Undetermined");
                visits.Add(new Visit
                {
                    Ctx = ctx, When = when, Url = S(r, 0), Title = S(r, 1), Nav = nav, Init = init,
                    Origin = "Not recorded by browser", Duration = 0, VisitCount = L(r, 4), TypedCount = L(r, 5),
                    SourceKey = sourceKey, NativeId = L(r, 6), FromNativeId = L(r, 7), FromUrl = S(r, 8),
                    CoreTransition = vt switch { 1 or 8 => 0, 2 => 1, 3 => 2, 4 => 3, 9 => 8, _ => 99 },
                });
            }
        }

        if (TableExists(con, "moz_annos") && TableExists(con, "moz_anno_attributes"))
        {
            const string dq = "SELECT p.url, a.content, a.dateAdded FROM moz_annos a " +
                              "JOIN moz_anno_attributes n ON n.id=a.anno_attribute_id JOIN moz_places p ON p.id=a.place_id " +
                              "WHERE n.name='downloads/destinationFileURI' AND a.dateAdded>=$a AND a.dateAdded<$b ORDER BY a.dateAdded";
            using var r = Query(con, dq, a, b);
            while (r.Read())
            {
                if (Util.FromMicros(L(r, 2), Util.UnixEpoch) is not { } when) continue;
                var f = Uri.UnescapeDataString(S(r, 1));
                if (f.StartsWith("file:///", StringComparison.Ordinal)) f = f[8..].Replace('/', '\\');
                downloads.Add(new Download { Ctx = ctx, When = when, File = f, Url = S(r, 0), State = "Recorded" });
            }
        }
        var (first, last, count) = Extent(con, "SELECT MIN(visit_date), MAX(visit_date), COUNT(*) FROM moz_historyvisits WHERE visit_date>0", Util.UnixEpoch);
        return new Parsed(visits, downloads, first, last, count, 0);
    }
}
