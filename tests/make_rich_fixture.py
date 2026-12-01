"""Builds a month of realistic, entirely fictional browsing for testing HistScope's analysis and reports.

Usage: python tests/make_rich_fixture.py <users-folder>

Creates profile 'tjones' with Chrome (with a few visits synced from a phone) and Edge, October 2026:
company systems on contoso.com, Microsoft 365, an HR portal, searches (typed in the address bar, recorded in
keyword_search_terms), links followed from search results, job sites, shopping, news, video, ad redirects, an
auto-refreshing dashboard, start-up pages, evening and weekend activity, and downloads (one still on disk with a
Windows download mark). Also writes, next to the users folder:
  events.xml   Windows sign-in / lock / logoff events (as exported by wevtutil) for --event-logs
  proxy.csv    a web proxy log for two users, for "Import network log"
Deterministic (fixed seed).
"""
import datetime as dt
import itertools
import json
import random
import sqlite3
import sys
from pathlib import Path
from urllib.parse import quote_plus

root = Path(sys.argv[1])
out = root.parent
rng = random.Random(42)
WK = dt.datetime(1601, 1, 1, tzinfo=dt.timezone.utc)
US = dt.timedelta(microseconds=1)
LINK, TYPED, BOOKMARK, AUTO_SUBFRAME, GENERATED, AUTO_TOPLEVEL, FORM, RELOAD, KEYWORD = 0, 1, 2, 3, 5, 6, 7, 8, 9
SERVER_REDIRECT = 0x80000000
FROM_API = 0x08000000
TZ = dt.datetime.now().astimezone().tzinfo

WORK = [("https://portal.contoso.com/news/q4-townhall", "Q4 Town Hall | Contoso Intranet", LINK),
        ("https://crm.contoso.com/accounts/4821", "Fabrikam Ltd - Account | Contoso CRM", LINK),
        ("https://crm.contoso.com/pipeline", "Pipeline | Contoso CRM", TYPED),
        ("https://contoso.sharepoint.com/sites/Sales/Shared%20Documents", "Sales - Documents", LINK),
        ("https://outlook.office.com/mail/", "Mail - Tom Jones - Outlook", BOOKMARK),
        ("https://teams.microsoft.com/v2/", "Microsoft Teams", BOOKMARK),
        ("https://contoso.myworkday.com/contoso/d/home.htmld", "Home - Workday", BOOKMARK),
        ("https://www.linkedin.com/feed/", "Feed | LinkedIn", TYPED)]
SEARCHES = [("google", "fabrikam annual report 2025", "https://www.fabrikam.example/investors/annual-report-2025", "Annual Report 2025 | Fabrikam"),
            ("google", "excel pivot table multiple columns", "https://support.microsoft.com/en-us/office/pivottable", "Create a PivotTable - Microsoft Support"),
            ("bing", "contoso expense policy mileage rate", "https://portal.contoso.com/policies/expenses", "Expense policy | Contoso Intranet"),
            ("google", "senior account manager jobs chicago", "https://www.indeed.com/viewjob?jk=8a7d9", "Senior Account Manager - Northwind Traders | Indeed"),
            ("google", "how to request fmla leave", "https://www.dol.gov/agencies/whd/fmla", "Family and Medical Leave Act | U.S. Department of Labor"),
            ("google", "weather chicago", None, None),
            ("google", "best laptop backpack", "https://www.amazon.com/s?k=laptop+backpack", "Amazon.com : laptop backpack"),
            ("bing", "salesforce vs dynamics 365", "https://www.g2.com/compare/salesforce-vs-dynamics-365", "Salesforce vs Dynamics 365 | G2"),
            ("google", "glassdoor contoso reviews", "https://www.glassdoor.com/Reviews/Contoso-Reviews-E12345.htm", "Contoso Reviews | Glassdoor"),
            ("google", "pto payout illinois law", "https://www.illinois.gov/idol/laws-rules/fls/wage-payment.html", "Wage Payment and Collection Act")]
PERSONAL = [("https://www.cnn.com/", "CNN - Breaking News", TYPED), ("https://www.amazon.com/s?k=laptop+backpack", "Amazon.com : laptop backpack", LINK),
            ("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "Video - YouTube", LINK), ("https://www.espn.com/nfl/", "NFL on ESPN", TYPED),
            ("https://www.chase.com/", "Credit Card, Mortgage, Banking | Chase.com", BOOKMARK),
            ("https://www.indeed.com/jobs?q=senior+account+manager&l=Chicago", "Senior Account Manager Jobs in Chicago | Indeed", LINK),
            ("https://www.glassdoor.com/Reviews/Contoso-Reviews-E12345.htm", "Contoso Reviews | Glassdoor", LINK),
            ("https://www.reddit.com/r/sales/", "r/sales", TYPED)]
ADS = [("https://ad.doubleclick.net/ddm/trackclk/N1234", ""), ("https://www.googleadservices.com/pagead/aclk?sa=L", "")]
DASHBOARD = ("https://crm.contoso.com/dashboard/live", "Live Sales Dashboard | Contoso CRM")
STARTUP = ("https://portal.contoso.com/", "Contoso Intranet - Home")


class Rows(list):
    """Visits for one browser profile: (url, title, when, transition, duration, synced, from_index, opener_index, term)."""

    def add(self, when, url, title, tr, dur=0, synced=False, frm=None, opener=None, term=None):
        self.append([url, title, when, tr, dur, synced, frm, opener, term])
        return len(self) - 1


def search_url(engine, q):
    return (f"https://www.google.com/search?q={quote_plus(q)}&sourceid=chrome" if engine == "google"
            else f"https://www.bing.com/search?q={quote_plus(q)}&form=QBLH")


def utc(d, h, m, s=0):
    return dt.datetime(d.year, d.month, d.day, h, m, s, tzinfo=TZ).astimezone(dt.timezone.utc)


events = []   # (utc, event_id, data dict, provider, channel)
logon_seq = itertools.count(0x3E7A10, 0x111)


def signin(start, end, lock=None):
    lid = f"0x{next(logon_seq):x}"
    events.append((start, 4624, {"TargetUserName": "tjones", "TargetDomainName": "CONTOSO", "TargetLogonId": lid, "LogonType": "2"}))
    if lock:
        a, b = lock
        events.append((a, 4800, {"TargetUserName": "tjones", "TargetDomainName": "CONTOSO", "TargetLogonId": lid, "SessionId": "1"}))
        events.append((b, 4801, {"TargetUserName": "tjones", "TargetDomainName": "CONTOSO", "TargetLogonId": lid, "SessionId": "1"}))
    events.append((end, 4647, {"TargetUserName": "tjones", "TargetDomainName": "CONTOSO", "TargetLogonId": lid}))


def build_rows():
    chrome, edge = Rows(), Rows()
    s_iter = itertools.cycle(SEARCHES)
    for day in range(1, 32):
        d = dt.date(2026, 10, day)
        workday = d.weekday() < 5
        if workday:
            t = utc(d, 8, rng.randint(0, 20))
            end = utc(d, 17, rng.randint(0, 30))
            lunch = (utc(d, 12, 0), utc(d, 12, 45))
            signin(t - dt.timedelta(minutes=6), end + dt.timedelta(minutes=5), lunch)
            chrome.add(t - dt.timedelta(seconds=50), *STARTUP, AUTO_TOPLEVEL, 30)   # start-up page
            while t < end:
                if lunch[0] <= t < lunch[1]:
                    t = lunch[1] + dt.timedelta(minutes=rng.randint(1, 6))
                    continue
                r = rng.random()
                if r < 0.60:
                    url, title, tr = rng.choice(WORK)
                    if "outlook" in url and rng.random() < 0.3:
                        tr = LINK | FROM_API            # link opened from the Outlook desktop app
                    (edge if "office" in url or "teams" in url else chrome).add(t, url, title, tr, rng.randint(20, 900))
                elif r < 0.74:
                    eng, q, dest, dtitle = next(s_iter)
                    i = chrome.add(t, search_url(eng, q), f"{q} - {'Google Search' if eng == 'google' else 'Search'}", GENERATED,
                                   rng.randint(5, 60), term=q)
                    if dest:
                        chrome.add(t + dt.timedelta(seconds=35), dest, dtitle, LINK, rng.randint(30, 300), frm=i)
                    else:
                        chrome.add(t + dt.timedelta(seconds=40), search_url(eng, q) + "&start=10", f"{q} - Google Search", LINK, 10, frm=i)
                elif r < 0.86:
                    url, title, tr = rng.choice(PERSONAL)
                    chrome.add(t, url, title, tr, rng.randint(15, 400))
                else:
                    url, title = rng.choice(ADS)
                    i = chrome.add(t, url, title, LINK | SERVER_REDIRECT)
                    chrome.add(t + dt.timedelta(seconds=1), "https://tpc.googlesyndication.com/sodar/x.html", "", AUTO_SUBFRAME, frm=i)
                t += dt.timedelta(minutes=rng.choice([1, 2, 3, 4, 6, 9, 14, 22, 41, 75]))
            # Tuesdays and Thursdays: a live dashboard left open, refreshing itself every 5 minutes, through lunch.
            if d.weekday() in (1, 3):
                rt = utc(d, 11, 30)
                while rt < utc(d, 13, 30):
                    chrome.add(rt, *DASHBOARD, RELOAD, 300)
                    rt += dt.timedelta(minutes=5)
        # Evenings and weekends: some personal browsing on the laptop, a few visits synced from a phone.
        if rng.random() < (0.35 if workday else 0.7):
            t = utc(d, rng.choice([19, 20, 21, 22]), rng.randint(0, 50))
            begin = t
            prev = None
            for _ in range(rng.randint(3, 9)):
                url, title, tr = rng.choice(PERSONAL)
                synced = rng.random() < 0.3
                k = chrome.add(t, url, title, tr, rng.randint(15, 300), synced=synced,
                               opener=prev if (prev is not None and not synced and rng.random() < 0.3) else None)
                prev = None if synced else k
                t += dt.timedelta(minutes=rng.randint(1, 12))
            signin(begin - dt.timedelta(minutes=3), t + dt.timedelta(minutes=10))
    return chrome, edge


def write_chromium(profile_dir, rows, downloads=(), local_state=None, prefs=None):
    profile_dir.mkdir(parents=True, exist_ok=True)
    con = sqlite3.connect(profile_dir / "History")
    con.executescript("""CREATE TABLE urls(id INTEGER PRIMARY KEY,url TEXT,title TEXT,visit_count INT,typed_count INT,last_visit_time INT,hidden INT);
    CREATE TABLE visits(id INTEGER PRIMARY KEY,url INT,visit_time INT,from_visit INT,transition INT,segment_id INT,visit_duration INT,
                        opener_visit INT,originator_cache_guid TEXT);
    CREATE TABLE visit_source(id INTEGER PRIMARY KEY,source INT);
    CREATE TABLE keyword_search_terms(keyword_id INT,url_id INT,term TEXT,normalized_term TEXT);
    CREATE TABLE downloads(id INTEGER PRIMARY KEY,guid TEXT,current_path TEXT,target_path TEXT,start_time INT,received_bytes INT,total_bytes INT,state INT,danger_type INT,interrupt_reason INT,end_time INT,opened INT,referrer TEXT,tab_url TEXT,mime_type TEXT);
    CREATE TABLE downloads_url_chains(id INT,chain_index INT,url TEXT);""")
    url_ids = {}
    order = sorted(range(len(rows)), key=lambda k: rows[k][2])
    visit_id = {k: i for i, k in enumerate(order, 1)}
    for k in order:
        url, title, when, tr, dur, synced, frm, opener, term = rows[k]
        if url not in url_ids:
            url_ids[url] = len(url_ids) + 1
            con.execute("INSERT INTO urls VALUES(?,?,?,0,0,0,0)", (url_ids[url], url, title))
            if term:
                con.execute("INSERT INTO keyword_search_terms VALUES(2,?,?,?)", (url_ids[url], term, term.lower()))
        con.execute("INSERT INTO visits VALUES(?,?,?,?,?,0,?,?,?)",
                    (visit_id[k], url_ids[url], (when - WK) // US, visit_id[frm] if frm is not None else 0, tr, dur * 1_000_000,
                     visit_id[opener] if opener is not None else 0, "phone-7f3a" if synced else ""))
    for i, (path, url, when, size, opened) in enumerate(downloads, 1):
        con.execute("INSERT INTO downloads VALUES(?,?,?,?,?,?,?,1,0,0,0,?,?,?,?)",
                    (i, "g", path, path, (when - WK) // US, size, size, opened, "", "https://portal.contoso.com/", "application/octet-stream"))
        con.execute("INSERT INTO downloads_url_chains VALUES(?,0,?)", (i, url))
    con.commit()
    con.close()
    if local_state:
        (profile_dir.parent / "Local State").write_text(json.dumps(local_state))
    if prefs:
        (profile_dir / "Preferences").write_text(json.dumps(prefs))


def wk(d):
    return str((d - WK) // US)


chrome, edge = build_rows()
u = root / "tjones"
dl = [(r"C:\Users\tjones\Downloads\Q4_Pipeline_Export.xlsx", "https://crm.contoso.com/export/pipeline.xlsx",
       dt.datetime(2026, 10, 27, 16, 41, tzinfo=TZ).astimezone(dt.timezone.utc), 284_113, 1),
      (r"C:\Users\tjones\Downloads\Resume_TJones_2026.docx", "https://drive.google.com/uc?id=1abc&export=download",
       dt.datetime(2026, 10, 14, 12, 52, tzinfo=TZ).astimezone(dt.timezone.utc), 48_220, 0)]
chrome_dir = u / "AppData/Local/Google/Chrome/User Data/Default"
cleared = dt.datetime(2026, 9, 2, 18, 5, tzinfo=dt.timezone.utc)
write_chromium(chrome_dir, chrome, dl,
               {"profile": {"info_cache": {"Default": {"name": "Personal", "user_name": "tom.jones.1987@gmail.example"}}}},
               {"browser": {"last_clear_browsing_data_time": wk(cleared)},
                "session": {"restore_on_startup": 4, "startup_urls": [STARTUP[0]]},
                "profile": {"content_settings": {"exceptions": {
                    "site_engagement": {
                        "https://www.indeed.com:443,*": {"setting": {"rawScore": 34.2, "lastEngagementTime": float(wk(dt.datetime(2026, 10, 29, 18, 0, tzinfo=dt.timezone.utc)))}},
                        "https://crm.contoso.com:443,*": {"setting": {"rawScore": 71.5, "lastEngagementTime": float(wk(dt.datetime(2026, 10, 30, 21, 0, tzinfo=dt.timezone.utc)))}},
                        "https://www.youtube.com:443,*": {"setting": {"rawScore": 12.0, "lastEngagementTime": float(wk(dt.datetime(2026, 10, 25, 2, 0, tzinfo=dt.timezone.utc)))}}},
                    "media_engagement": {
                        "https://www.youtube.com:443,*": {"setting": {"mediaPlaybacks": 9, "visits": 22, "lastMediaPlaybackTime": float(wk(dt.datetime(2026, 10, 25, 2, 10, tzinfo=dt.timezone.utc)))}}}}}},
                "extensions": {"settings": {
                    "aapbdbdomjkkjkaonfhkkikfgjllcleb": {"state": 1, "location": 1, "from_webstore": True, "install_time": wk(dt.datetime(2026, 3, 4, 15, 0, tzinfo=dt.timezone.utc))},
                    "mhjfbmdgcfjbbpaeojofohoefgiehjai": {"state": 1, "location": 5}}}})
ext = chrome_dir / "Extensions/aapbdbdomjkkjkaonfhkkikfgjllcleb/2.0.16_0"
ext.mkdir(parents=True, exist_ok=True)
(ext / "manifest.json").write_text(json.dumps({"name": "Tab Auto Refresh", "version": "2.0.16", "manifest_version": 3,
                                               "permissions": ["tabs", "storage"], "host_permissions": ["<all_urls>"]}))
media = sqlite3.connect(chrome_dir / "Media History")
media.executescript("CREATE TABLE playback(id INTEGER PRIMARY KEY,url TEXT,watch_time_s REAL,has_video INT,has_audio INT,last_updated_time_s REAL);")
for when, secs in [(dt.datetime(2026, 10, 6, 20, 14, tzinfo=TZ), 212), (dt.datetime(2026, 10, 15, 13, 10, tzinfo=TZ), 1460),
                   (dt.datetime(2026, 10, 24, 21, 30, tzinfo=TZ), 2730)]:
    media.execute("INSERT INTO playback(url,watch_time_s,has_video,has_audio,last_updated_time_s) VALUES(?,?,1,1,?)",
                  ("https://www.youtube.com/watch?v=dQw4w9WgXcQ", secs, (when.astimezone(dt.timezone.utc) - WK).total_seconds()))
media.commit()
media.close()

write_chromium(u / "AppData/Local/Microsoft/Edge/User Data/Default", edge, (),
               {"profile": {"info_cache": {"Default": {"name": "Work", "user_name": "tjones@contoso.example"}}}},
               {"session": {"restore_on_startup": 1}})

# One download is still on disk, with the mark Windows adds to downloaded files.
dl_dir = u / "Downloads"
dl_dir.mkdir(parents=True, exist_ok=True)
resume = dl_dir / "Resume_TJones_2026.docx"
resume.write_bytes(b"PK\x03\x04 fictional resume for testing " * 40)
try:
    with open(str(resume) + ":Zone.Identifier", "w") as f:
        f.write("[ZoneTransfer]\nZoneId=3\nReferrerUrl=https://drive.google.com/\nHostUrl=https://drive.google.com/uc?id=1abc&export=download\n")
except OSError:
    pass   # not NTFS

# ---- Windows events (wevtutil qe Security /f:xml style)
NS = "http://schemas.microsoft.com/win/2004/08/events/event"
with open(out / "events.xml", "w", encoding="utf-8") as f:
    for when, eid, data in sorted(events, key=lambda e: e[0]):
        fields = "".join(f'<Data Name="{k}">{v}</Data>' for k, v in data.items())
        f.write(f'<Event xmlns="{NS}"><System><Provider Name="Microsoft-Windows-Security-Auditing"/><EventID>{eid}</EventID>'
                f'<TimeCreated SystemTime="{when.strftime("%Y-%m-%dT%H:%M:%S.000Z")}"/><Channel>Security</Channel>'
                f'<Computer>TJONES.contoso.example</Computer></System><EventData>{fields}</EventData></Event>\n')

# ---- proxy log: most of tjones' visits, plus sites with no browser history, plus another user
with open(out / "proxy.csv", "w", encoding="utf-8") as f:
    f.write("timestamp,user,url,category,action\n")
    rows = []
    for url, title, when, tr, dur, synced, *_ in chrome + edge:
        if synced or rng.random() < 0.15:
            continue
        rows.append((when + dt.timedelta(seconds=rng.randint(-20, 20)), "CONTOSO\\tjones", url, "", "allowed"))
    for day in (8, 15, 22):
        t = utc(dt.date(2026, 10, day), 13, 5)
        for i in range(6):
            rows.append((t + dt.timedelta(minutes=4 * i), "CONTOSO\\tjones", "https://www.twitch.tv/directory", "Streaming Media", "allowed"))
    for day in range(1, 32):
        rows.append((utc(dt.date(2026, 10, day), 9, 0), "CONTOSO\\tjones", "https://download.windowsupdate.com/c/msdownload", "Software Updates", "allowed"))
        rows.append((utc(dt.date(2026, 10, day), 10, 0), "CONTOSO\\mjones", "https://www.espn.com/", "Sports", "allowed"))
    for when, user, url, cat, act in sorted(rows):
        f.write(f"{when.strftime('%Y-%m-%dT%H:%M:%SZ')},{user},{url},{cat},{act}\n")

print(f"tjones: {len(chrome)} Chrome visits, {len(edge)} Edge visits, {len(dl)} downloads, {len(events)} events; "
      f"wrote {out / 'events.xml'} and {out / 'proxy.csv'}")
