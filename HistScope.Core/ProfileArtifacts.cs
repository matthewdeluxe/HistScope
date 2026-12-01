using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace HistScope.Core;

/// <summary>Reads the profile settings and secondary databases that help interpret browser history:
/// start-up behaviour, extensions, the last time history was cleared, site engagement and media playback.</summary>
internal static class ProfileArtifacts
{
    // ------------------------------------------------------------------ Chromium
    /// <summary>Copies Preferences / Secure Preferences and the extensions' manifests into the evidence folder and
    /// reads them. Returns notes for the audit log.</summary>
    public static void ReadChromium(CaseContext cx, string profileDir, string destRel, ProfileExtras x, Func<string, bool> excluded)
    {
        var prefs = new List<JsonElement>();
        foreach (var name in new[] { "Preferences", "Secure Preferences" })
        {
            var src = Path.Combine(profileDir, name);
            if (!File.Exists(src)) continue;
            var rec = cx.CopyWithHash(src, Path.Combine(cx.Evidence, destRel, name));
            if (rec.Error is not null) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(cx.Evidence, destRel, name)));
                prefs.Add(doc.RootElement.Clone());
            }
            catch (JsonException e) { x.Notes.Add($"{name} could not be read: {e.Message}"); }
        }

        JsonElement? Find(params string[] path)
        {
            foreach (var p in prefs)
                if (Get(p, path) is { } v) return v;
            return null;
        }

        // History cleared by the user ("Clear browsing data").
        if (Find("browser", "last_clear_browsing_data_time") is { } lc && ToLong(lc) is { } lcv && lcv > 0)
            x.LastClearedUtc = Util.FromMicros(lcv, Util.WebKitEpoch);

        // Start-up behaviour: 1 = continue where you left off, 4 = open specific pages, 5 = new tab page.
        if (Find("session", "restore_on_startup") is { } ros && ToLong(ros) is { } r)
            x.StartupSetting = r switch
            {
                1 => "Reopens the tabs from the previous session",
                4 => "Opens specific pages",
                5 => "Opens the New Tab page",
                _ => $"Setting {r}",
            };
        else x.StartupSetting = "Browser default (New Tab page)";
        if (Find("session", "startup_urls") is { ValueKind: JsonValueKind.Array } su)
            x.StartupUrls = su.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToList();

        // Site engagement (how much the user interacted with each site) and media engagement (playbacks).
        var engagement = new Dictionary<string, EngagementEntry>(StringComparer.OrdinalIgnoreCase);
        EngagementEntry Entry(string pattern)
        {
            var dom = Util.DomainOf(pattern.Split(',')[0]);
            if (!engagement.TryGetValue(dom, out var e)) engagement[dom] = e = new EngagementEntry { Domain = dom };
            return e;
        }
        if (Find("profile", "content_settings", "exceptions", "site_engagement") is { ValueKind: JsonValueKind.Object } se)
            foreach (var p in se.EnumerateObject())
            {
                if (Get(p.Value, "setting") is not { ValueKind: JsonValueKind.Object } s) continue;
                var e = Entry(p.Name);
                if (Get(s, "rawScore") is { } rs && ToDouble(rs) is { } score) e.Score = Math.Round(Math.Min(100, score), 1);
                if (Get(s, "lastEngagementTime") is { } le && ToDouble(le) is { } let && let > 0)
                    e.LastUtc = Max(e.LastUtc, Util.FromMicros((long)let, Util.WebKitEpoch));
            }
        if (Find("profile", "content_settings", "exceptions", "media_engagement") is { ValueKind: JsonValueKind.Object } me)
            foreach (var p in me.EnumerateObject())
            {
                if (Get(p.Value, "setting") is not { ValueKind: JsonValueKind.Object } s) continue;
                if (Get(s, "mediaPlaybacks") is not { } mp || ToLong(mp) is not { } n || n <= 0) continue;
                var e = Entry(p.Name);
                e.MediaPlaybacks = (int)n;
                if (Get(s, "lastMediaPlaybackTime") is { } lm && ToDouble(lm) is { } lmt && lmt > 0)
                    e.LastUtc = Max(e.LastUtc, Util.FromMicros((long)lmt, Util.WebKitEpoch));
            }
        x.Engagement = engagement.Values.Where(e => e.Domain.Length > 0 && !excluded(e.Domain))
            .OrderByDescending(e => e.Score ?? 0).ThenByDescending(e => e.MediaPlaybacks ?? 0).Take(40).ToList();

        // Extensions: settings from the preferences, names from each extension's manifest.
        var settings = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var p in prefs)
            if (Get(p, "extensions", "settings") is { ValueKind: JsonValueKind.Object } es)
                foreach (var e in es.EnumerateObject()) settings.TryAdd(e.Name, e.Value);
        var extRoot = Path.Combine(profileDir, "Extensions");
        foreach (var (id, s) in settings)
        {
            var location = Get(s, "location") is { } loc ? ToLong(loc) : null;
            if (location is 5 or 10) continue;                    // built into the browser
            var info = new ExtensionInfo
            {
                Id = id,
                Source = location switch
                {
                    1 => Get(s, "from_webstore") is { ValueKind: JsonValueKind.True } ? "Browser store" : "Installed by user",
                    2 or 3 or 6 => "Installed by other software",
                    4 or 8 => "Loaded from a folder (developer mode)",
                    7 or 9 => "Installed by organization policy",
                    _ => "Unknown",
                },
                InstalledUtc = Get(s, "install_time") is { } it && ToLong(it) is { } itv && itv > 0 ? Util.FromMicros(itv, Util.WebKitEpoch) : null,
            };
            if (Get(s, "state") is { } st && ToLong(st) is { } stv) info.Enabled = stv == 1;
            else if (Get(s, "disable_reasons") is { } dr) info.Enabled = dr.ValueKind == JsonValueKind.Array ? dr.GetArrayLength() == 0 : ToLong(dr) is 0 or null;
            else info.Enabled = true;

            // Manifest: from the preferences (unpacked extensions) or from Extensions\<id>\<version>\manifest.json.
            JsonElement? manifest = Get(s, "manifest") is { ValueKind: JsonValueKind.Object } m ? m : null;
            string? manifestDir = null;
            var idDir = Path.Combine(extRoot, id);
            if (Directory.Exists(idDir))
            {
                manifestDir = Directory.GetDirectories(idDir).OrderByDescending(d => d, StringComparer.Ordinal)
                                       .FirstOrDefault(d => File.Exists(Path.Combine(d, "manifest.json")));
                if (manifestDir is not null)
                {
                    var dst = Path.Combine(cx.Evidence, destRel, "Extensions", id, "manifest.json");
                    var rec = cx.CopyWithHash(Path.Combine(manifestDir, "manifest.json"), dst);
                    if (rec.Error is null)
                        try { using var doc = JsonDocument.Parse(File.ReadAllText(dst)); manifest = doc.RootElement.Clone(); }
                        catch (JsonException) { }
                }
            }
            if (manifest is { } mf)
            {
                info.Name = Str(mf, "name");
                info.Version = Str(mf, "version");
                if (info.Name.StartsWith("__MSG_", StringComparison.Ordinal) && manifestDir is not null)
                    info.Name = LocalizedName(manifestDir, Str(mf, "default_locale"), info.Name) ?? info.Name;
                info.AllSites = AllSites(mf);
                if (Get(mf, "theme") is not null) continue;               // themes don't run code
            }
            if (info.Name.Length == 0) info.Name = "(name not recorded)";
            x.Extensions.Add(info);
        }
        x.Extensions = x.Extensions.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool AllSites(JsonElement manifest)
    {
        static bool Broad(string p) => p is "<all_urls>" or "*://*/*" or "http://*/*" or "https://*/*";
        foreach (var key in new[] { "permissions", "host_permissions", "optional_host_permissions" })
            if (Get(manifest, key) is { ValueKind: JsonValueKind.Array } a
                && a.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.String && Broad(e.GetString()!)))
                return true;
        if (Get(manifest, "content_scripts") is { ValueKind: JsonValueKind.Array } cs)
            foreach (var c in cs.EnumerateArray())
                if (Get(c, "matches") is { ValueKind: JsonValueKind.Array } m
                    && m.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.String && Broad(e.GetString()!)))
                    return true;
        return false;
    }

    private static string? LocalizedName(string dir, string locale, string msg)
    {
        var key = msg[6..].TrimEnd('_');
        foreach (var loc in new[] { locale, "en", "en_US" }.Where(l => l.Length > 0))
        {
            var f = Path.Combine(dir, "_locales", loc, "messages.json");
            if (!File.Exists(f)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                foreach (var p in doc.RootElement.EnumerateObject())
                    if (p.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && Get(p.Value, "message") is { ValueKind: JsonValueKind.String } v)
                        return v.GetString();
            }
            catch (Exception e) when (e is JsonException or IOException) { }
        }
        return null;
    }

    /// <summary>Chromium's Media History database: how long audio/video played on each page.</summary>
    public static void ReadMediaHistory(string workDb, DateTime start, DateTime end, ProfileExtras x, Func<string, bool> excluded)
    {
        using var con = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = workDb, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString());
        con.Open();
        using var check = con.CreateCommand();
        check.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name='playback'";
        if (check.ExecuteScalar() is null) { x.MediaHistoryStatus = "Present, but has no playback table"; return; }
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT url, watch_time_s, has_video, has_audio, last_updated_time_s FROM playback";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(4)) continue;
            var secs = Convert.ToDouble(r.GetValue(4), CultureInfo.InvariantCulture);
            // Stored as seconds since 1601 (Windows epoch); fall back to Unix seconds if that's out of range.
            var when = Util.WebKitEpoch.AddSeconds(secs);
            if (when.Year < 2000) when = Util.UnixEpoch.AddSeconds(secs);
            if (when < start || when >= end) continue;
            var url = r.IsDBNull(0) ? "" : r.GetString(0);
            var dom = Util.DomainOf(url);
            if (excluded(dom)) continue;
            x.Media.Add(new MediaPlayback
            {
                Url = url, Domain = dom, WatchSeconds = r.IsDBNull(1) ? 0 : Convert.ToDouble(r.GetValue(1), CultureInfo.InvariantCulture),
                Video = !r.IsDBNull(2) && Convert.ToInt64(r.GetValue(2), CultureInfo.InvariantCulture) != 0,
                Audio = !r.IsDBNull(3) && Convert.ToInt64(r.GetValue(3), CultureInfo.InvariantCulture) != 0,
                LastUtc = when,
            });
        }
        x.Media = x.Media.OrderBy(m => m.LastUtc).ToList();
        x.MediaHistoryStatus = $"Read: {x.Media.Count} playback record(s) in the review period";
    }

    // ------------------------------------------------------------------ Gecko
    public static void ReadGecko(CaseContext cx, string profileDir, string destRel, ProfileExtras x)
    {
        var prefsSrc = Path.Combine(profileDir, "prefs.js");
        x.StartupSetting = "Browser default (home page)";
        if (File.Exists(prefsSrc) && cx.CopyWithHash(prefsSrc, Path.Combine(cx.Evidence, destRel, "prefs.js")).Error is null)
        {
            var text = File.ReadAllText(Path.Combine(cx.Evidence, destRel, "prefs.js"));
            string? Pref(string name)
            {
                var m = Regex.Match(text, $@"user_pref\(""{Regex.Escape(name)}"",\s*(""(?<s>(?:[^""\\]|\\.)*)""|(?<v>[^)]+))\);");
                return m.Success ? (m.Groups["s"].Success ? Regex.Unescape(m.Groups["s"].Value) : m.Groups["v"].Value.Trim()) : null;
            }
            x.StartupSetting = Pref("browser.startup.page") switch
            {
                "3" => "Reopens the tabs from the previous session",
                "0" => "Opens a blank page",
                "1" => "Opens the home page",
                null => x.StartupSetting,
                var v => $"Setting {v}",
            };
            if (Pref("browser.startup.homepage") is { Length: > 0 } hp && !hp.StartsWith("about:", StringComparison.Ordinal))
                x.StartupUrls = hp.Split('|').ToList();
            if (Pref("privacy.sanitize.sanitizeOnShutdown") == "true")
                x.Notes.Add("Firefox is set to clear data when it closes (privacy.sanitize.sanitizeOnShutdown).");
            if (Pref("places.history.enabled") == "false")
                x.Notes.Add("Firefox is set not to remember history (places.history.enabled = false).");
        }

        var extSrc = Path.Combine(profileDir, "extensions.json");
        if (File.Exists(extSrc) && cx.CopyWithHash(extSrc, Path.Combine(cx.Evidence, destRel, "extensions.json")).Error is null)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(cx.Evidence, destRel, "extensions.json")));
                if (Get(doc.RootElement, "addons") is { ValueKind: JsonValueKind.Array } addons)
                    foreach (var a in addons.EnumerateArray())
                    {
                        if (Str(a, "type") != "extension") continue;
                        var location = Str(a, "location");
                        if (location is "app-builtin" or "app-system-defaults" or "app-system-addons" or "app-builtin-addons") continue;
                        var name = Get(a, "defaultLocale") is { } dl ? Str(dl, "name") : "";
                        x.Extensions.Add(new ExtensionInfo
                        {
                            Id = Str(a, "id"), Name = name.Length > 0 ? name : Str(a, "id"), Version = Str(a, "version"),
                            Enabled = Get(a, "active") is { } ac ? ac.ValueKind == JsonValueKind.True : null,
                            InstalledUtc = Get(a, "installDate") is { } d && ToLong(d) is { } ms && ms > 0 ? Util.UnixEpoch.AddMilliseconds(ms) : null,
                            Source = location switch
                            {
                                "app-profile" => "Installed by user",
                                "app-system-share" or "app-system-local" or "winreg-app-user" or "winreg-app-global" => "Installed by other software",
                                "app-temporary" => "Loaded temporarily (developer mode)",
                                _ => location,
                            },
                            AllSites = Get(a, "userPermissions") is { } up && Get(up, "origins") is { ValueKind: JsonValueKind.Array } o
                                       && o.EnumerateArray().Any(e => e.GetString() is "<all_urls>" or "*://*/*"),
                        });
                    }
                x.Extensions = x.Extensions.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (JsonException e) { x.Notes.Add($"extensions.json could not be read: {e.Message}"); }
        }
    }

    // ------------------------------------------------------------------ JSON helpers
    private static JsonElement? Get(JsonElement e, params string[] path)
    {
        foreach (var p in path)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out var next)) return null;
            e = next;
        }
        return e;
    }

    private static string Str(JsonElement e, string name) =>
        Get(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() ?? "" : "";

    private static long? ToLong(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.TryGetInt64(out var l) ? l : (long)e.GetDouble(),
        JsonValueKind.String => long.TryParse(e.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null,
        _ => null,
    };

    private static double? ToDouble(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.String => double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
        _ => null,
    };

    private static DateTime? Max(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a > b ? a : b;
}
