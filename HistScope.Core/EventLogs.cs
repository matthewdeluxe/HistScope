using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using System.Xml.Linq;

namespace HistScope.Core;

internal enum SysKind { Logon, Logoff, LogoffAll, Lock, Unlock, ScreenSaverOn, ScreenSaverOff, Startup, Shutdown, Sleep, Resume, TimeChange }

internal sealed record SysEvent(DateTime Utc, SysKind Kind, string User, string LogonId, string Log, int EventId, string Detail = "");

/// <summary>Reads sign-in, lock, sleep and start-up events from the target's Windows event logs, so each visit can be
/// placed against what the workstation was doing at the time.</summary>
[SupportedOSPlatform("windows")]
internal static class EventLogs
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/win/2004/08/events/event";
    private static readonly int[] SecurityIds = [4624, 4634, 4647, 4800, 4801, 4802, 4803, 4608, 1100, 4616];
    private static readonly int[] SystemIds = [6005, 6006, 12, 13, 42, 107, 1];

    public sealed record Result(List<SysEvent> Events, EventLogSummary Summary);

    public static Result Collect(CaseContext cx, CollectionOptions o, string usersRoot, DateTime start, DateTime end)
    {
        var summary = new EventLogSummary();
        var events = new List<SysEvent>();
        if (!o.ReadEventLogs && o.EventLogFiles.Count == 0) return new Result(events, summary);

        var from = start <= Util.UnixEpoch.AddDays(2) ? start : start.AddDays(-2);   // a little earlier, to know the state at the start
        var to = end;
        DateTime? secFirst = null, secLast = null;
        var securityRead = false;

        void Take(EventLogSource src, List<SysEvent> evs, bool isSecurity, DateTime? first, DateTime? last)
        {
            src.Events = evs.Count;
            src.EarliestUtc = first;
            src.LatestUtc = last;
            summary.Sources.Add(src);
            events.AddRange(evs);
            if (!isSecurity) return;
            securityRead = true;
            if (first is { } f && (secFirst is null || f < secFirst)) secFirst = f;
            if (last is { } l && (secLast is null || l > secLast)) secLast = l;
        }

        // ---- the target's own logs
        if (o.ReadEventLogs)
        {
            var (logsDir, computer) = LogsDir(o, usersRoot);
            var imageWithoutLogs = !string.IsNullOrWhiteSpace(o.Root) && !Directory.Exists(logsDir);
            if (imageWithoutLogs && o.EventLogFiles.Count > 0) cx.Log($"EVENTLOG {logsDir} not present; using the exported logs supplied");
            foreach (var (log, ids) in imageWithoutLogs && o.EventLogFiles.Count > 0 ? [] : new[] { ("Security", SecurityIds), ("System", SystemIds) })
            {
                var src = new EventLogSource { Name = $"{log}.evtx" };
                var file = Path.Combine(logsDir, log + ".evtx");
                var dst = Path.Combine(cx.Evidence, "eventlogs", log + ".evtx");
                string? copyError = null;
                if (File.Exists(file))
                {
                    var rec = cx.CopyWithHash(file, dst, quiet: true);
                    if (rec.Error is null)
                    {
                        try
                        {
                            src.Method = $"Copied from {file} and read from the evidence copy";
                            var (evs, first, last) = ReadFile(dst, PathType.FilePath, null, ids, from, to, log);
                            Take(src, evs, log == "Security", first, last);
                            cx.Log($"EVENTLOG {log}: {evs.Count} relevant event(s), log covers {Show(first)} to {Show(last)}");
                            continue;
                        }
                        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or IOException)
                        { copyError = e.Message; }
                    }
                    else copyError = rec.Error;
                }
                else copyError = Directory.Exists(logsDir) ? $"{file} not found" : $"{logsDir} not reachable";

                // Live query (remote event log service, or this computer) when the file couldn't be copied.
                if (usersRoot.Length > 0 && string.IsNullOrWhiteSpace(o.Root))
                {
                    try
                    {
                        using var session = computer is null ? new EventLogSession() : new EventLogSession(computer);
                        var (evs, first, last) = ReadFile(log, PathType.LogName, session, ids, from, to, log, saveTo: Path.Combine(cx.Evidence, "eventlogs", $"{log}-query.xml"));
                        src.Method = $"Queried live from the {log} log{(computer is null ? "" : $" on {computer}")} (file copy failed: {copyError}); the events read were saved as evidence";
                        cx.AddGenerated($"Live query of the {log} event log{(computer is null ? "" : $" on {computer}")}", Path.Combine(cx.Evidence, "eventlogs", $"{log}-query.xml"));
                        Take(src, evs, log == "Security", first, last);
                        cx.Log($"EVENTLOG {log}: live query, {evs.Count} relevant event(s), log covers {Show(first)} to {Show(last)}");
                        continue;
                    }
                    catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or IOException or InvalidOperationException)
                    {
                        copyError = $"{copyError}; live query failed: {e.Message}";
                    }
                }
                src.Method = "Not read";
                src.Error = copyError ?? "Not available";
                summary.Sources.Add(src);
                cx.Log($"EVENTLOG {log} not read: {src.Error}");
            }
        }

        // ---- exported logs supplied by the examiner
        foreach (var path in o.EventLogFiles.Where(p => p.Trim().Length > 0))
        {
            var name = Path.GetFileName(path);
            var src = new EventLogSource { Name = name, Method = $"Imported from {path}" };
            var dst = Path.Combine(cx.Evidence, "eventlogs", "imported", Util.SafeName(name));
            var rec = cx.CopyWithHash(path, dst, quiet: true);
            if (rec.Error is not null) { src.Error = rec.Error; summary.Sources.Add(src); continue; }
            try
            {
                List<SysEvent> evs; DateTime? first, last;
                if (path.EndsWith(".evtx", StringComparison.OrdinalIgnoreCase))
                {
                    var a = ReadFile(dst, PathType.FilePath, null, [.. SecurityIds, .. SystemIds], from, to, name);
                    (evs, first, last) = a;
                }
                else (evs, first, last) = ReadXml(File.ReadAllText(dst), from, to, name);
                var hasSecurity = evs.Any(e => e.Log == "Security");
                Take(src, evs, hasSecurity, first, last);
                cx.Log($"EVENTLOG imported {name}: {evs.Count} relevant event(s), covers {Show(first)} to {Show(last)}");
            }
            catch (Exception e) when (e is EventLogException or System.Xml.XmlException or UnauthorizedAccessException or IOException)
            {
                src.Error = e.Message;
                summary.Sources.Add(src);
                cx.Errors.Add($"Could not read exported event log {path}: {e.Message}");
                cx.Log($"ERROR reading exported event log {path}: {e.Message}");
            }
        }

        events = events.DistinctBy(e => (e.Utc, e.Kind, e.User, e.LogonId, e.EventId)).OrderBy(e => e.Utc).ToList();
        summary.Events = events.Count;
        summary.LockEventsRecorded = events.Any(e => e.Kind is SysKind.Lock || e.EventId == 4801);
        summary.CoverageStartUtc = secFirst;
        summary.CoverageEndUtc = secLast;
        summary.Status = securityRead ? "Read" : summary.Sources.Any(s => s.Error.Length == 0) ? "Partly read" : "Not available";
        if (!securityRead)
            summary.Note = "Sign-in and lock events could not be read, so the workstation state at the time of each visit is unknown.";
        else if (!summary.LockEventsRecorded)
            summary.Note = "No lock or unlock events were found. Windows records them only when 'Audit Other Logon/Logoff Events' is enabled, " +
                           "so periods when the workstation was locked can't be identified.";
        return new Result(events, summary);
    }

    private static string Show(DateTime? d) => d is { } x ? Util.Iso(x) + "Z" : "(none)";

    private static (string Dir, string? Computer) LogsDir(CollectionOptions o, string usersRoot)
    {
        if (!string.IsNullOrWhiteSpace(o.Root))
        {
            var parent = Path.GetDirectoryName(Path.GetFullPath(o.Root).TrimEnd('\\', '/')) ?? o.Root;
            return (Path.Combine(parent, "Windows", "System32", "winevt", "Logs"), null);
        }
        if (usersRoot.StartsWith(@"\\", StringComparison.Ordinal))
        {
            var c = usersRoot[2..].Split('\\')[0];
            return ($@"\\{c}\{o.Share}\Windows\System32\winevt\Logs", c);
        }
        return (Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "winevt", "Logs"), null);
    }

    private static string XPath(IEnumerable<int> ids, DateTime from, DateTime to) =>
        $"*[System[({string.Join(" or ", ids.Select(i => $"EventID={i}"))}) and " +
        $"TimeCreated[@SystemTime>='{from.ToString("yyyy-MM-ddTHH:mm:ss.000Z", CultureInfo.InvariantCulture)}' and " +
        $"@SystemTime<='{to.ToString("yyyy-MM-ddTHH:mm:ss.000Z", CultureInfo.InvariantCulture)}']]]";

    private static (List<SysEvent>, DateTime?, DateTime?) ReadFile(string path, PathType type, EventLogSession? session,
        int[] ids, DateTime from, DateTime to, string logName, string? saveTo = null)
    {
        // Oldest and newest record in the whole log: how far back the log reaches.
        DateTime? first = Edge(path, type, session, reverse: false), last = Edge(path, type, session, reverse: true);
        var q = Query(path, type, XPath(ids, from, to), session, reverse: false);
        var list = new List<SysEvent>();
        StringBuilder? saved = saveTo is null ? null : new StringBuilder("<Events>\n");
        using (var reader = new EventLogReader(q))
        {
            for (var rec = reader.ReadEvent(); rec is not null; rec = reader.ReadEvent())
                using (rec)
                {
                    var xml = rec.ToXml();
                    saved?.Append(xml).Append('\n');
                    if (Parse(XElement.Parse(xml), logName) is { } e) list.Add(e);
                }
        }
        if (saveTo is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(saveTo)!);
            File.WriteAllText(saveTo, saved!.Append("</Events>\n").ToString(), new UTF8Encoding(false));
        }
        return (list, first, last);
    }

    private static DateTime? Edge(string path, PathType type, EventLogSession? session, bool reverse)
    {
        using var reader = new EventLogReader(Query(path, type, null, session, reverse));
        using var rec = reader.ReadEvent();
        return rec?.TimeCreated?.ToUniversalTime();
    }

    /// <summary>Builds a query. The session is set only when there is one: an explicit null session (rather than the
    /// default local session) makes EventLogReader throw a NullReferenceException.</summary>
    private static EventLogQuery Query(string path, PathType type, string? xpath, EventLogSession? session, bool reverse)
    {
        var q = xpath is null ? new EventLogQuery(path, type) : new EventLogQuery(path, type, xpath);
        if (session is not null) q.Session = session;
        q.ReverseDirection = reverse;
        return q;
    }

    /// <summary>Events exported as XML (wevtutil qe /f:xml, or Event Viewer "Save as XML"): a sequence of &lt;Event&gt; elements.</summary>
    public static (List<SysEvent>, DateTime?, DateTime?) ReadXml(string text, DateTime from, DateTime to, string logName)
    {
        text = text.Trim();
        if (text.StartsWith("<?xml", StringComparison.Ordinal)) text = text[(text.IndexOf("?>", StringComparison.Ordinal) + 2)..];
        var root = XElement.Parse($"<Root>{text}</Root>");
        var list = new List<SysEvent>();
        DateTime? first = null, last = null;
        foreach (var ev in root.Descendants(Ns + "Event"))
        {
            var when = When(ev);
            if (when is { } w) { if (first is null || w < first) first = w; if (last is null || w > last) last = w; }
            if (when is null || when < from || when > to) continue;
            if (Parse(ev, logName) is { } e) list.Add(e);
        }
        return (list, first, last);
    }

    private static DateTime? When(XElement ev)
    {
        var t = ev.Element(Ns + "System")?.Element(Ns + "TimeCreated")?.Attribute("SystemTime")?.Value;
        return t is not null && DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d : null;
    }

    private static readonly string[] ServiceAccounts = ["SYSTEM", "LOCAL SERVICE", "NETWORK SERVICE", "ANONYMOUS LOGON"];

    private static SysEvent? Parse(XElement ev, string logName)
    {
        var sys = ev.Element(Ns + "System");
        if (sys is null || When(ev) is not { } utc) return null;
        if (!int.TryParse(sys.Element(Ns + "EventID")?.Value, out var id)) return null;
        var provider = sys.Element(Ns + "Provider")?.Attribute("Name")?.Value ?? "";
        var channel = sys.Element(Ns + "Channel")?.Value ?? logName;
        var data = ev.Element(Ns + "EventData")?.Elements(Ns + "Data")
                     .Where(d => d.Attribute("Name") is not null)
                     .GroupBy(d => d.Attribute("Name")!.Value).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase)
                   ?? [];
        string D(string k) => data.TryGetValue(k, out var v) ? v : "";
        var user = D("TargetUserName");
        var logonId = D("TargetLogonId");
        var log = channel.Equals("Security", StringComparison.OrdinalIgnoreCase) ? "Security" : channel;
        bool Person() => user.Length > 0 && !user.EndsWith('$') && !user.StartsWith("DWM-", StringComparison.OrdinalIgnoreCase)
                         && !user.StartsWith("UMFD-", StringComparison.OrdinalIgnoreCase) && !ServiceAccounts.Contains(user, StringComparer.OrdinalIgnoreCase);
        var security = provider.Equals("Microsoft-Windows-Security-Auditing", StringComparison.OrdinalIgnoreCase);
        var eventlog = provider.Equals("Microsoft-Windows-Eventlog", StringComparison.OrdinalIgnoreCase) || provider.Equals("EventLog", StringComparison.OrdinalIgnoreCase);

        SysEvent E(SysKind k, string detail = "") => new(utc, k, user, logonId, log, id, detail);
        switch (id)
        {
            case 4624 when security && Person():
                return D("LogonType") switch
                {
                    "2" or "10" or "11" => E(SysKind.Logon, $"logon type {D("LogonType")}"),
                    "7" => E(SysKind.Unlock, "unlock (logon type 7)"),
                    _ => null,
                };
            case 4634 when security && Person():
                return D("LogonType") is "2" or "10" or "11" ? E(SysKind.Logoff) : null;
            case 4647 when security && Person(): return E(SysKind.LogoffAll);
            case 4800 when security && Person(): return E(SysKind.Lock);
            case 4801 when security && Person(): return E(SysKind.Unlock);
            case 4802 when security && Person(): return E(SysKind.ScreenSaverOn);
            case 4803 when security && Person(): return E(SysKind.ScreenSaverOff);
            case 4608 when security: return E(SysKind.Startup);
            case 1100 when eventlog: return E(SysKind.Shutdown);
            case 4616 when security:
                return E(SysKind.TimeChange, $"from {D("PreviousTime")} to {D("NewTime")} by {D("SubjectUserName")} ({D("ProcessName")})");
            case 6005 when eventlog: return E(SysKind.Startup);
            case 6006 when eventlog: return E(SysKind.Shutdown);
            case 12 when provider.Equals("Microsoft-Windows-Kernel-General", StringComparison.OrdinalIgnoreCase): return E(SysKind.Startup);
            case 13 when provider.Equals("Microsoft-Windows-Kernel-General", StringComparison.OrdinalIgnoreCase): return E(SysKind.Shutdown);
            case 42 when provider.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase): return E(SysKind.Sleep);
            case 107 when provider.Equals("Microsoft-Windows-Kernel-Power", StringComparison.OrdinalIgnoreCase): return E(SysKind.Resume);
            case 1 when provider.Equals("Microsoft-Windows-Power-Troubleshooter", StringComparison.OrdinalIgnoreCase): return E(SysKind.Resume);
        }
        return null;
    }
}
