"""Builds a month of realistic, entirely fictional browsing for testing HistScope's analysis and PDF report.

Usage: python tests/make_rich_fixture.py <users-folder>

Creates profile 'tjones' with Chrome (with a few visits synced from a phone) and Edge, October 2026:
company systems on contoso.com, Microsoft 365, an HR portal, Google/Bing searches, job sites, shopping,
news, video, ad redirects, evening and weekend activity, and downloads. Deterministic (fixed seed).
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
rng = random.Random(42)
WK = dt.datetime(1601, 1, 1, tzinfo=dt.timezone.utc)
US = dt.timedelta(microseconds=1)
LINK, TYPED, BOOKMARK, AUTO_SUBFRAME, GENERATED, FORM, RELOAD = 0, 1, 2, 3, 5, 7, 8
SERVER_REDIRECT = 0x80000000

WORK = [("https://portal.contoso.com/", "Contoso Intranet - Home", BOOKMARK),
        ("https://portal.contoso.com/news/q4-townhall", "Q4 Town Hall | Contoso Intranet", LINK),
        ("https://crm.contoso.com/accounts/4821", "Fabrikam Ltd - Account | Contoso CRM", LINK),
        ("https://crm.contoso.com/pipeline", "Pipeline | Contoso CRM", TYPED),
        ("https://contoso.sharepoint.com/sites/Sales/Shared%20Documents", "Sales - Documents", LINK),
        ("https://outlook.office.com/mail/", "Mail - Tom Jones - Outlook", BOOKMARK),
        ("https://teams.microsoft.com/v2/", "Microsoft Teams", BOOKMARK),
        ("https://contoso.myworkday.com/contoso/d/home.htmld", "Home - Workday", BOOKMARK),
        ("https://www.linkedin.com/feed/", "Feed | LinkedIn", TYPED)]
SEARCHES = [("google", "fabrikam annual report 2025"), ("google", "excel pivot table multiple columns"),
            ("bing", "contoso expense policy mileage rate"), ("google", "senior account manager jobs chicago"),
            ("google", "how to request fmla leave"), ("google", "weather chicago"), ("google", "best laptop backpack"),
            ("bing", "salesforce vs dynamics 365"), ("google", "glassdoor contoso reviews"), ("google", "pto payout illinois law")]
PERSONAL = [("https://www.cnn.com/", "CNN - Breaking News", TYPED), ("https://www.amazon.com/s?k=laptop+backpack", "Amazon.com : laptop backpack", LINK),
            ("https://www.youtube.com/watch?v=dQw4w9WgXcQ", "Video - YouTube", LINK), ("https://www.espn.com/nfl/", "NFL on ESPN", TYPED),
            ("https://www.chase.com/", "Credit Card, Mortgage, Banking | Chase.com", BOOKMARK),
            ("https://www.indeed.com/jobs?q=senior+account+manager&l=Chicago", "Senior Account Manager Jobs in Chicago | Indeed", LINK),
            ("https://www.indeed.com/viewjob?jk=8a7d9", "Senior Account Manager - Northwind Traders | Indeed", LINK),
            ("https://www.glassdoor.com/Reviews/Contoso-Reviews-E12345.htm", "Contoso Reviews | Glassdoor", LINK),
            ("https://www.reddit.com/r/sales/", "r/sales", TYPED)]
ADS = [("https://ad.doubleclick.net/ddm/trackclk/N1234", ""), ("https://www.googleadservices.com/pagead/aclk?sa=L", "")]


def add(rows, when, url, title, tr, dur=0, synced=False):
    rows.append((url, title, when, tr, dur, synced))


def search_url(engine, q):
    return (f"https://www.google.com/search?q={quote_plus(q)}&sourceid=chrome" if engine == "google"
            else f"https://www.bing.com/search?q={quote_plus(q)}&form=QBLH")


def build_rows():
    chrome, edge = [], []
    tz = dt.datetime.now().astimezone().tzinfo
    s_iter = itertools.cycle(SEARCHES)
    for day in range(1, 32):
        d = dt.date(2026, 10, day)
        workday = d.weekday() < 5
        def at(h, m):
            return dt.datetime(d.year, d.month, d.day, h, m, tzinfo=tz).astimezone(dt.timezone.utc)
        if workday:
            t = at(8, rng.randint(0, 25))
            end = at(17, rng.randint(0, 30))
            while t < end:
                r = rng.random()
                if r < 0.62:
                    url, title, tr = rng.choice(WORK)
                    add(edge if "office" in url or "teams" in url else chrome, t, url, title, tr, rng.randint(20, 900))
                elif r < 0.74:
                    eng, q = next(s_iter)
                    add(chrome, t, search_url(eng, q), f"{q} - {'Google Search' if eng == 'google' else 'Search'}", GENERATED, rng.randint(5, 60))
                    add(chrome, t + dt.timedelta(seconds=40), search_url(eng, q) + "&start=10", f"{q} - Google Search", LINK, 10)
                elif r < 0.86:
                    url, title, tr = rng.choice(PERSONAL)
                    add(chrome, t, url, title, tr, rng.randint(15, 400))
                else:
                    url, title = rng.choice(ADS)
                    add(chrome, t, url, title, LINK | SERVER_REDIRECT)
                    add(chrome, t + dt.timedelta(seconds=1), "https://tpc.googlesyndication.com/sodar/x.html", "", AUTO_SUBFRAME)
                t += dt.timedelta(minutes=rng.choice([1, 2, 3, 4, 6, 9, 14, 22, 41, 75]))
        # Evenings and weekends: some personal browsing, a few visits synced from a phone.
        if rng.random() < (0.35 if workday else 0.7):
            t = at(rng.choice([19, 20, 21, 22]), rng.randint(0, 50))
            for _ in range(rng.randint(3, 9)):
                url, title, tr = rng.choice(PERSONAL)
                add(chrome, t, url, title, tr, rng.randint(15, 300), synced=rng.random() < 0.3)
                t += dt.timedelta(minutes=rng.randint(1, 12))
    return chrome, edge


def write_chromium(profile_dir, rows, downloads=(), local_state=None):
    profile_dir.mkdir(parents=True, exist_ok=True)
    con = sqlite3.connect(profile_dir / "History")
    con.executescript("""CREATE TABLE urls(id INTEGER PRIMARY KEY,url TEXT,title TEXT,visit_count INT,typed_count INT,last_visit_time INT,hidden INT);
    CREATE TABLE visits(id INTEGER PRIMARY KEY,url INT,visit_time INT,from_visit INT,transition INT,segment_id INT,visit_duration INT,originator_cache_guid TEXT);
    CREATE TABLE visit_source(id INTEGER PRIMARY KEY,source INT);
    CREATE TABLE downloads(id INTEGER PRIMARY KEY,guid TEXT,current_path TEXT,target_path TEXT,start_time INT,received_bytes INT,total_bytes INT,state INT,danger_type INT,interrupt_reason INT,end_time INT,opened INT,referrer TEXT,tab_url TEXT,mime_type TEXT);
    CREATE TABLE downloads_url_chains(id INT,chain_index INT,url TEXT);""")
    url_ids = {}
    for i, (url, title, when, tr, dur, synced) in enumerate(sorted(rows, key=lambda r: r[2]), 1):
        if url not in url_ids:
            url_ids[url] = len(url_ids) + 1
            con.execute("INSERT INTO urls VALUES(?,?,?,0,0,0,0)", (url_ids[url], url, title))
        con.execute("INSERT INTO visits VALUES(?,?,?,0,?,0,?,?)",
                    (i, url_ids[url], (when - WK) // US, tr, dur * 1_000_000, "phone-7f3a" if synced else ""))
    for i, (path, url, when, size) in enumerate(downloads, 1):
        con.execute("INSERT INTO downloads VALUES(?,?,?,?,?,?,?,1,0,0,0,0,?,?,?)",
                    (i, "g", path, path, (when - WK) // US, size, size, "", "https://portal.contoso.com/", "application/octet-stream"))
        con.execute("INSERT INTO downloads_url_chains VALUES(?,0,?)", (i, url))
    con.commit()
    con.close()
    if local_state:
        (profile_dir.parent / "Local State").write_text(json.dumps(local_state))


chrome, edge = build_rows()
u = root / "tjones"
tz = dt.datetime.now().astimezone().tzinfo
dl = [(r"C:\Users\tjones\Downloads\Q4_Pipeline_Export.xlsx", "https://crm.contoso.com/export/pipeline.xlsx",
       dt.datetime(2026, 10, 27, 16, 41, tzinfo=tz).astimezone(dt.timezone.utc), 284_113),
      (r"C:\Users\tjones\Downloads\Resume_TJones_2026.docx", "https://drive.google.com/uc?id=1abc&export=download",
       dt.datetime(2026, 10, 14, 12, 12, tzinfo=tz).astimezone(dt.timezone.utc), 48_220)]
write_chromium(u / "AppData/Local/Google/Chrome/User Data/Default", chrome, dl,
               {"profile": {"info_cache": {"Default": {"name": "Personal", "user_name": "tom.jones.1987@gmail.example"}}}})
write_chromium(u / "AppData/Local/Microsoft/Edge/User Data/Default", edge, (),
               {"profile": {"info_cache": {"Default": {"name": "Work", "user_name": "tjones@contoso.example"}}}})
print(f"tjones: {len(chrome)} Chrome visits, {len(edge)} Edge visits, {len(dl)} downloads")
