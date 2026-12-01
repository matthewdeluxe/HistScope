namespace HistScope.Core;

/// <summary>Fixed rules that place each visit in context: what the workstation was doing, how the page was reached,
/// whether it looks automatic, and how strongly the record supports a deliberate action by the account holder.</summary>
public static class Interpretation
{
    // ---- workstation states
    public const string SignedInUnlocked = "Signed in and unlocked";
    public const string SignedInLockUnknown = "Signed in (lock state not recorded)";
    public const string Locked = "Workstation locked";
    public const string ScreenSaver = "Screen saver on";
    public const string NotSignedIn = "Account not signed in";
    public const string Asleep = "Computer asleep";
    public const string Off = "Computer off";
    public const string OnUserUnknown = "Computer on (sign-in not recorded)";
    public const string StateUnknown = "Sign-in state unknown";
    public const string OutsideCoverage = "Unknown (outside event log coverage)";
    public const string NotAvailable = "Unknown (event logs not read)";
    public const string NotChecked = "Not checked";

    public static readonly string[] StateOrder =
        [SignedInUnlocked, SignedInLockUnknown, OnUserUnknown, Locked, ScreenSaver, NotSignedIn, Asleep, Off, StateUnknown, OutsideCoverage, NotAvailable, NotChecked];

    /// <summary>States in which a visit is unlikely to be a deliberate action at the keyboard.</summary>
    public static bool IsAdverse(string state) => state is Locked or ScreenSaver or NotSignedIn or Asleep or Off;
    public static bool IsKnown(string state) => state is SignedInUnlocked or SignedInLockUnknown or OnUserUnknown || IsAdverse(state);

    // ---- evidence strength
    public const string Strong = "Strong";
    public const string Moderate = "Moderate";
    public const string Weak = "Weak";
    public static readonly string[] StrengthOrder = [Strong, Moderate, Weak];

    public static readonly (string Level, string Meaning)[] StrengthScale =
    [
        (Strong, "The browser recorded a direct action: an address typed, a bookmark, a search or a form submitted, with nothing recorded that points the other way."),
        (Moderate, "A link, reload or page opened from another application. Consistent with a person clicking, but pages can also open these ways without a deliberate choice."),
        (Weak, "Redirects, automatically loaded or repeating pages, visits synced from another device, and anything recorded while the workstation was locked, asleep or not signed in."),
    ];

    /// <summary>Rates one visit. The reason is a plain-language sentence printed with the rating.</summary>
    public static (string Strength, string Reason) Rate(string init, string nav, string origin, string presence, string automation, bool fromOtherApp)
    {
        if (origin.StartsWith("Synced", StringComparison.Ordinal))
            return (Weak, "Synced from another device signed in to the same browser account; it did not take place on this computer.");
        if (origin is not ("This device" or "Not recorded by browser" or ""))
            return (Weak, $"{origin}; not a page visit made in this browser.");
        if (IsAdverse(presence))
            return (Weak, presence switch
            {
                Locked => "Recorded while the workstation was locked.",
                ScreenSaver => "Recorded while the screen saver was on (no keyboard or mouse use for some time).",
                Asleep => "Recorded while the computer was asleep; usually a page reloading as the computer slept or woke.",
                Off => "Recorded while the computer was shut down; check the computer's clock.",
                _ => "Recorded while the account had no sign-in session on this computer; check for clock or sync issues.",
            });
        if (init == "Redirect") return (Weak, "Redirect: another page sent the browser here.");
        if (init == "Automatic") return (Weak, "Loaded automatically (embedded content, or opened at start-up).");
        if (automation.Length > 0) return (Weak, automation + ".");
        var unlocked = presence == SignedInUnlocked ? " The workstation was signed in and unlocked." : "";
        if (init == "User action") return (Strong, $"{Trim(nav)}: a direct user action.{unlocked}");
        if (fromOtherApp) return (Moderate, $"Opened from another application, such as a link in an email or chat.{unlocked}");
        return (Moderate, $"{Trim(nav)}: may have been clicked, or opened by the page itself.{unlocked}");
        static string Trim(string n) => n.Length > 0 ? n : "Navigation not recorded";
    }

    // ------------------------------------------------------------------ workstation state over time
    internal static bool UserMatches(string user, string folder)
    {
        if (user.Length == 0) return false;
        var local = user.Contains('@') ? user[..user.IndexOf('@')] : user;
        foreach (var u in new[] { user, local })
            if (folder.Equals(u, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(u + ".", StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>Builds the workstation state for each account across the period the event logs cover.</summary>
    internal static List<PresenceInterval> BuildPresence(List<SysEvent> events, List<string> accounts, EventLogSummary s)
    {
        var result = new List<PresenceInterval>();
        var userKnown = s.CoverageStartUtc is not null;
        var cover = s.Sources.Where(x => x.EarliestUtc is not null && x.Error.Length == 0).ToList();
        DateTime? covStart = s.CoverageStartUtc ?? cover.Select(x => x.EarliestUtc).Min();
        DateTime? covEnd = s.CoverageEndUtc ?? cover.Select(x => x.LatestUtc).Max();
        if (covStart is null || covEnd is null || covEnd <= covStart) return result;

        static bool Machine(SysEvent e) => e.Kind is SysKind.Startup or SysKind.Shutdown or SysKind.Sleep or SysKind.Resume;
        foreach (var acct in accounts)
        {
            var evs = events.Where(e => Machine(e) || (e.Kind != SysKind.TimeChange && UserMatches(e.User, acct)))
                            .Where(e => e.Utc >= covStart && e.Utc <= covEnd).ToList();
            foreach (var u in evs.Where(e => !Machine(e)).Select(e => e.User).Distinct(StringComparer.OrdinalIgnoreCase))
                if (!s.MatchedAccounts.Contains($"{u} -> {acct}")) s.MatchedAccounts.Add($"{u} -> {acct}");

            bool off = false, asleep = false, saver = false;
            bool? signedIn = null, locked = null;
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // The state before the first event, inferred from that event.
            if (evs.FirstOrDefault(e => !Machine(e) || e.Kind == SysKind.Startup) is { } first)
                switch (first.Kind)
                {
                    case SysKind.Logon or SysKind.Startup: signedIn = false; break;
                    case SysKind.Unlock: signedIn = true; locked = true; break;
                    case SysKind.Lock: signedIn = true; locked = false; break;
                    case SysKind.ScreenSaverOff: signedIn = true; saver = true; break;
                    default: signedIn = true; break;
                }

            string Label() =>
                off ? Off : asleep ? Asleep : !userKnown ? OnUserUnknown : signedIn is null ? StateUnknown : signedIn == false ? NotSignedIn
                : locked == true ? Locked : saver ? ScreenSaver : s.LockEventsRecorded ? SignedInUnlocked : SignedInLockUnknown;

            var t = covStart.Value;
            var label = Label();
            void Emit(DateTime until)
            {
                if (until <= t) return;
                if (result.Count > 0 && result[^1].Account == acct && result[^1].State == label && result[^1].EndUtc == t) result[^1].EndUtc = until;
                else result.Add(new PresenceInterval { Account = acct, StartUtc = t, EndUtc = until, State = label });
                t = until;
            }
            foreach (var e in evs)
            {
                Emit(e.Utc);
                switch (e.Kind)
                {
                    case SysKind.Logon: ids.Add(e.LogonId); signedIn = true; locked = false; saver = off = asleep = false; break;
                    case SysKind.Logoff:
                        if (ids.Remove(e.LogonId) && ids.Count == 0) { signedIn = false; locked = false; saver = false; }
                        break;
                    case SysKind.LogoffAll: ids.Clear(); signedIn = false; locked = false; saver = false; break;
                    case SysKind.Lock: signedIn = true; locked = true; break;
                    case SysKind.Unlock: signedIn = true; locked = false; saver = false; break;
                    case SysKind.ScreenSaverOn: saver = true; break;
                    case SysKind.ScreenSaverOff: saver = false; break;
                    case SysKind.Startup: off = asleep = saver = false; locked = false; ids.Clear(); if (userKnown) signedIn = false; break;
                    case SysKind.Shutdown: off = true; asleep = false; ids.Clear(); if (userKnown) signedIn = false; break;
                    case SysKind.Sleep: asleep = true; break;
                    case SysKind.Resume: asleep = false; off = false; break;
                }
                label = Label();
            }
            Emit(covEnd.Value);
        }
        return result;
    }

    /// <summary>The workstation state for an account at a moment.</summary>
    public static string StateAt(IReadOnlyList<PresenceInterval> intervals, string account, DateTime utc, string fallback)
    {
        var any = false;
        foreach (var p in intervals)
        {
            if (!p.Account.Equals(account, StringComparison.OrdinalIgnoreCase)) continue;
            any = true;
            if (utc >= p.StartUtc && utc < p.EndUtc) return p.State;
        }
        return any ? OutsideCoverage : fallback;
    }

    // ------------------------------------------------------------------ applied at collection
    internal static void Apply(List<Visit> visits, List<SourceInfo> sources, List<PresenceInterval> presence, EventLogSummary logs, List<string> exclude)
    {
        var fallback = logs.Status == "Not requested" ? NotChecked : NotAvailable;
        var byNative = visits.Where(v => v.NativeId != 0).GroupBy(v => (v.SourceKey, v.NativeId)).ToDictionary(g => g.Key, g => g.First());
        var extras = sources.ToDictionary(s => s.ProfileDir, s => s.Extras, StringComparer.OrdinalIgnoreCase);

        string Describe(string url)
        {
            var dom = Util.DomainOf(url);
            if (exclude.Count > 0 && Util.DomainMatches(dom, exclude)) return "a site withheld by a privacy exclusion rule";
            if (SearchExtractor.Find(dom, url) is { } s) return $"{s.Engine} search “{s.Query}”";
            return dom.Length > 0 ? dom : url.Split('?')[0];
        }

        foreach (var v in visits)
        {
            v.Presence = StateAt(presence, v.Ctx.Account, v.When, fallback);
            if (exclude.Count > 0)
            {
                if (v.FromUrl.Length > 0 && Util.DomainMatches(Util.DomainOf(v.FromUrl), exclude)) v.FromUrl = "[withheld by exclusion rule]";
                if (v.OpenerUrl.Length > 0 && Util.DomainMatches(Util.DomainOf(v.OpenerUrl), exclude)) v.OpenerUrl = "[withheld by exclusion rule]";
            }
            if (v.FromNativeId != 0 && byNative.TryGetValue((v.SourceKey, v.FromNativeId), out var parent)) v.FromId = parent.Id;
            var typedSearch = v.TypedSearch.Length > 0 && v.CoreTransition is 1 or 5 or 9 or 10;
            v.ArrivedVia =
                v.FromOtherApp ? "Opened from another application (e.g. an email or chat link)"
                : typedSearch ? $"Search typed in the address bar: “{v.TypedSearch}”"
                : v.OpenerUrl.StartsWith('[') ? "Opened in a new tab from a withheld site"
                : v.OpenerUrl.Length > 0 ? $"Opened in a new tab from {Describe(v.OpenerUrl)}"
                : v.FromUrl.StartsWith('[') ? "From a withheld site"
                : v.FromUrl.Length > 0 ? (v.Init == "Redirect" ? "Redirected from " : "From ") + Describe(v.FromUrl)
                : v.ExternalReferrer.Length > 0 ? $"Referred by {Describe(v.ExternalReferrer)}"
                : v.HomePage ? "Browser home page"
                : v.CoreTransition switch
                {
                    1 => "Typed in the address bar",
                    2 => "Bookmark",
                    5 => "Address-bar suggestion",
                    6 => "Opened at start-up or by another application",
                    7 => "Form submission (referring page not recorded)",
                    8 => "Reload or restored tab",
                    9 or 10 => "Search from the address bar",
                    3 or 4 => "Embedded in another page",
                    _ => "No referring page recorded",
                };
        }

        // ---- automatic and repeating visits
        foreach (var g in visits.GroupBy(v => (v.SourceKey, Url: v.Url.Split('#')[0])).Where(g => g.Count() >= 6))
        {
            var list = g.OrderBy(v => v.When).ToList();
            var gaps = list.Zip(list.Skip(1), (a, b) => (b.When - a.When).TotalSeconds).ToList();
            for (int i = 0; i < gaps.Count;)
            {
                int j = i;
                var baseGap = gaps[i];
                while (j < gaps.Count && gaps[j] is >= 45 and <= 3 * 3600 && Math.Abs(gaps[j] - baseGap) <= Math.Max(0.1 * baseGap, 20)) j++;
                if (j - i >= 5)
                {
                    var avg = gaps.Skip(i).Take(j - i).Average();
                    var every = avg >= 120 ? $"{Math.Round(avg / 60):0} minutes" : $"{Math.Round(avg):0} seconds";
                    for (int k = i; k <= j; k++)
                        if (list[k].Automation.Length == 0) list[k].Automation = $"Repeats about every {every}, which suggests an automatic refresh";
                    i = j;
                }
                else i++;
            }
        }
        foreach (var src in visits.GroupBy(v => v.SourceKey))
        {
            var list = src.OrderBy(v => v.When).ToList();
            extras.TryGetValue(src.Key, out var x);
            var restores = x?.StartupSetting.StartsWith("Reopens", StringComparison.Ordinal) == true;
            var startUrls = x?.StartupUrls.Select(u => u.TrimEnd('/')).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
            DateTime? burstStart = null;
            for (int i = 0; i < list.Count; i++)
            {
                var v = list[i];
                if (i == 0 || (v.When - list[i - 1].When).TotalMinutes >= 30) burstStart = v.When;   // first visit after a break
                var inBurst = burstStart is { } b && (v.When - b).TotalSeconds <= 90;
                if (v.Automation.Length > 0) continue;
                if (v.HomePage || v.CoreTransition == 6)
                    v.Automation = "Opened by the browser at start-up";
                else if (inBurst && startUrls.Contains(v.Url.TrimEnd('/')))
                    v.Automation = "One of the browser's start-up pages, opened when the browser started";
                else if (inBurst && restores && v.CoreTransition == 8)
                    v.Automation = "Reopened when the browser restored the previous session";
            }
        }

        foreach (var v in visits)
            (v.Strength, v.StrengthReason) = Rate(v.Init, v.Nav, v.Origin, v.Presence, v.Automation, v.FromOtherApp);
    }
}
