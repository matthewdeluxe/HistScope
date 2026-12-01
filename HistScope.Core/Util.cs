using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace HistScope.Core;

internal static class Util
{
    public static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static readonly DateTime WebKitEpoch = new(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    public static readonly DateTime UnixEpoch = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static long ToMicros(DateTime utc, DateTime epoch) => (utc - epoch).Ticks / 10;

    /// <summary>Converts a stored microsecond timestamp; null when out of range (corrupt value).</summary>
    public static DateTime? FromMicros(long us, DateTime epoch)
    {
        try { return epoch.AddTicks(checked(us * 10)); }
        catch (Exception e) when (e is ArgumentOutOfRangeException or OverflowException) { return null; }
    }

    public static string Iso(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm:ss", Inv);

    public static string LocalStr(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz", Inv);

    public static DateTime ToLocal(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime();

    public static string LocalTzName()
    {
        var tz = TimeZoneInfo.Local;
        return tz.IsDaylightSavingTime(DateTime.Now) ? tz.DaylightName : tz.StandardName;
    }

    /// <summary>Parses "YYYY-MM-DD[ HH:MM[:SS]]" as this computer's local time and returns UTC.
    /// A date-only value with <paramref name="end"/> set means the end of that day.</summary>
    public static DateTime ParseWhen(string s, bool end = false)
    {
        s = s.Trim();
        foreach (var fmt in new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd" })
        {
            if (!DateTime.TryParseExact(s, fmt, Inv, DateTimeStyles.None, out var d)) continue;
            if (end && fmt == "yyyy-MM-dd") d = d.AddDays(1);
            return DateTime.SpecifyKind(d, DateTimeKind.Local).ToUniversalTime();
        }
        throw new HistScopeException($"Could not parse date/time '{s}'. Use YYYY-MM-DD or 'YYYY-MM-DD HH:MM'.");
    }

    public static string SafeName(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_');
        var r = sb.ToString().Trim('_');
        return r.Length == 0 ? "x" : r;
    }

    /// <summary>A readable folder name: keeps spaces and most punctuation, replaces only what Windows forbids.</summary>
    public static string SafeFolder(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var r = new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return r.Length == 0 ? "Unnamed" : r;
    }

    public static string Sha256File(string path)
    {
        using var f = OpenShared(path);
        return Convert.ToHexStringLower(SHA256.HashData(f));
    }

    /// <summary>Opens for reading without blocking (or being blocked by) a browser that has the file open.</summary>
    public static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);

    /// <summary>Host of a URL, lower-cased, without a leading "www." (mirrors Python urlsplit().hostname).</summary>
    public static string DomainOf(string url)
    {
        var i = url.IndexOf("://", StringComparison.Ordinal);
        if (i <= 0) return "";
        var rest = url[(i + 3)..];
        var end = rest.IndexOfAny(['/', '?', '#']);
        var netloc = end < 0 ? rest : rest[..end];
        var at = netloc.LastIndexOf('@');
        var host = at >= 0 ? netloc[(at + 1)..] : netloc;
        if (host.StartsWith('['))
        {
            var close = host.IndexOf(']');
            host = close > 0 ? host[1..close] : host[1..];
        }
        else
        {
            var colon = host.IndexOf(':');
            if (colon >= 0) host = host[..colon];
        }
        host = host.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    public static bool DomainMatches(string dom, IEnumerable<string> rules) =>
        rules.Any(r => dom == r || dom.EndsWith("." + r, StringComparison.Ordinal));

    public static List<string> SplitList(string? s) => Lists.Split(s);

    /// <summary>HTML-escapes like Python html.escape(quote=True).</summary>
    public static string Esc(object? v)
    {
        var s = v switch { null => "", bool b => b ? "True" : "False", _ => Convert.ToString(v, Inv) ?? "" };
        return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#x27;");
    }

    public static string N0(long n) => n.ToString("N0", Inv);
    public static string Dur(double d) => d.ToString("0.0", Inv);

    /// <summary>A readable length of time: "45 s", "12 min", "3 h 05 min", "2 days 4 h".</summary>
    public static string Span(TimeSpan t) =>
        t.TotalSeconds < 60 ? $"{Math.Round(t.TotalSeconds):0} s"
        : t.TotalHours < 1 ? $"{Math.Round(t.TotalMinutes):0} min"
        : t.TotalDays < 1 ? $"{(int)t.TotalHours} h {t.Minutes:00} min"
        : $"{(int)t.TotalDays} day{((int)t.TotalDays == 1 ? "" : "s")} {t.Hours} h";

    /// <summary>"+05:30" style offset from minutes.</summary>
    public static string Offset(int minutes) => $"{(minutes < 0 ? "-" : "+")}{Math.Abs(minutes) / 60:00}:{Math.Abs(minutes) % 60:00}";
}

public static class Lists
{
    /// <summary>Splits a comma/newline list (or "@file" to read one), lower-cased, ignoring blanks and #comments.</summary>
    public static List<string> Split(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return [];
        if (s.StartsWith('@')) s = File.ReadAllText(s[1..], Encoding.UTF8);
        return s.Split([',', '\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Where(x => !x.StartsWith('#')).Select(x => x.ToLowerInvariant()).ToList();
    }
}
