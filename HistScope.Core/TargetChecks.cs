using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace HistScope.Core;

/// <summary>Checks made against the target at collection time: its clock, the downloaded files, and the tool itself.</summary>
internal static class TargetChecks
{
    // ------------------------------------------------------------------ clock
    [StructLayout(LayoutKind.Sequential)]
    private struct TimeOfDayInfo
    {
        public uint Elapsedt, Msecs, Hours, Mins, Secs, Hunds;
        public int Timezone;
        public uint Tinterval, Day, Month, Year, Weekday;
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetRemoteTOD(string server, out IntPtr buffer);

    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);

    public static ClockCheck Clock(CollectionOptions o, string usersRoot)
    {
        if (!string.IsNullOrWhiteSpace(o.Root))
            return new ClockCheck
            {
                Method = "Not available for a disk image or folder",
                Note = "The target's clock could not be compared with the examiner's. Times are as recorded by the target.",
            };
        if (!usersRoot.StartsWith(@"\\", StringComparison.Ordinal))
            return new ClockCheck
            {
                Method = "Collected on the computer itself", ExaminerUtc = DateTime.UtcNow, TargetUtc = DateTime.UtcNow, OffsetSeconds = 0,
                TargetUtcOffsetMinutes = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes,
                Note = "The target and the examiner's workstation are the same computer, so they share a clock.",
            };
        if (!OperatingSystem.IsWindows()) return new ClockCheck { Method = "Not checked" };
        var server = @"\\" + usersRoot[2..].Split('\\')[0];
        return RemoteClock(server);
    }

    [SupportedOSPlatform("windows")]
    private static ClockCheck RemoteClock(string server)
    {
        var before = DateTime.UtcNow;
        var rc = NetRemoteTOD(server, out var buf);
        var after = DateTime.UtcNow;
        if (rc != 0 || buf == IntPtr.Zero)
            return new ClockCheck
            {
                Method = $"Remote time query to {server} failed (error {rc})",
                Note = "The target's clock could not be compared with the examiner's. Times are as recorded by the target.",
            };
        try
        {
            var t = Marshal.PtrToStructure<TimeOfDayInfo>(buf);
            var target = new DateTime((int)t.Year, (int)t.Month, (int)t.Day, (int)t.Hours, (int)t.Mins, (int)t.Secs, DateTimeKind.Utc)
                         .AddMilliseconds(t.Hunds * 10);
            var examiner = before + (after - before) / 2;
            var offset = Math.Round((target - examiner).TotalSeconds, 1);
            var c = new ClockCheck
            {
                Method = $"Remote time query (NetRemoteTOD) to {server}", TargetUtc = target, ExaminerUtc = examiner, OffsetSeconds = offset,
                TargetUtcOffsetMinutes = t.Timezone == -1 ? null : -t.Timezone,
            };
            var examinerZone = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes;
            c.Note = Math.Abs(offset) <= 60
                ? $"The target's clock was within {Math.Max(1, Math.Abs(offset)):0} second(s) of the examiner's when collected."
                : $"The target's clock was {(offset > 0 ? "ahead of" : "behind")} the examiner's by {Util.Span(TimeSpan.FromSeconds(Math.Abs(offset)))} when collected. " +
                  "Recorded times have not been adjusted; if the clock was also wrong during the review period, events happened at different real times.";
            if (c.TargetUtcOffsetMinutes is { } z && z != examinerZone)
                c.Note += $" The target was set to UTC{Util.Offset(z)} and the examiner's workstation to UTC{Util.Offset(examinerZone)}; this report shows the examiner's time.";
            return c;
        }
        finally { NetApiBufferFree(buf); }
    }

    // ------------------------------------------------------------------ downloads
    private const long HashLimit = 512L * 1024 * 1024;

    /// <summary>Maps a path as recorded on the target (C:\Users\...) to one the examiner can open.</summary>
    public static string? MapPath(CollectionOptions o, string usersRoot, string recorded)
    {
        if (recorded.Length < 3 || recorded[1] != ':' || !char.IsLetter(recorded[0])) return null;
        var letter = char.ToUpperInvariant(recorded[0]);
        var rest = recorded[2..].TrimStart('\\', '/');
        if (!string.IsNullOrWhiteSpace(o.Root))
        {
            if (letter != 'C') return null;
            var imageRoot = Path.GetDirectoryName(Path.GetFullPath(o.Root).TrimEnd('\\', '/'));
            return imageRoot is null ? null : Path.Combine(imageRoot, rest);
        }
        if (usersRoot.StartsWith(@"\\", StringComparison.Ordinal))
            return $@"\\{usersRoot[2..].Split('\\')[0]}\{letter}$\{rest}";
        return recorded;
    }

    public static void CheckDownloads(CaseContext cx, CollectionOptions o, string usersRoot, List<Download> downloads)
    {
        foreach (var d in downloads)
        {
            if (d.File.Length == 0) { d.FileNow = "Not checked (no path recorded)"; continue; }
            var path = MapPath(o, usersRoot, d.File);
            if (path is null) { d.FileNow = "Not checked (drive not available)"; continue; }
            try
            {
                if (!File.Exists(path)) { d.FileNow = "Not found"; continue; }
                var fi = new FileInfo(path);
                d.FileNow = "Present";
                d.SizeNow = fi.Length;
                d.Sha256 = fi.Length <= HashLimit ? Util.Sha256File(path) : "(not hashed: larger than 512 MB)";
                try
                {
                    // Mark of the Web: Windows records where a downloaded file came from in an alternate data stream.
                    foreach (var line in File.ReadAllLines(path + ":Zone.Identifier"))
                    {
                        var eq = line.IndexOf('=');
                        if (eq < 0) continue;
                        var (k, v) = (line[..eq].Trim(), line[(eq + 1)..].Trim());
                        if (k.Equals("ZoneId", StringComparison.OrdinalIgnoreCase))
                            d.ZoneId = v switch { "0" => "0 (this computer)", "1" => "1 (local intranet)", "2" => "2 (trusted sites)", "3" => "3 (internet)", "4" => "4 (restricted sites)", _ => v };
                        else if (k.Equals("HostUrl", StringComparison.OrdinalIgnoreCase)) d.ZoneHostUrl = v;
                        else if (k.Equals("ReferrerUrl", StringComparison.OrdinalIgnoreCase)) d.ZoneReferrer = v;
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { }
                cx.Log($"DOWNLOAD CHECK {d.Id} {path}: present, {fi.Length} bytes, sha256={d.Sha256}{(d.ZoneId.Length > 0 ? $", zone {d.ZoneId}" : "")}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                d.FileNow = $"Could not check: {e.Message}";
            }
        }
        var present = downloads.Count(d => d.FileNow == "Present");
        if (downloads.Count > 0) cx.Log($"DOWNLOAD CHECK {present} of {downloads.Count} downloaded file(s) still present on the target (contents not copied)");
    }

    // ------------------------------------------------------------------ the tool
    public static ToolInfo Tool()
    {
        var t = new ToolInfo();
        try
        {
            t.Executable = Environment.ProcessPath ?? "";
            if (t.Executable.Length > 0) t.Sha256 = Util.Sha256File(t.Executable);
            var core = typeof(Engine).Assembly.Location;
            t.EngineSha256 = core.Length > 0 ? Util.Sha256File(core) : "(engine is inside the executable)";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return t;
    }
}
