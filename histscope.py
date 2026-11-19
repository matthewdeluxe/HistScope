#!/usr/bin/env python3
"""
HistScope - browser history collection and impartial reporting for
authorized workplace investigations.

Collects history from Chromium-family browsers (Chrome, Edge, Brave, Vivaldi,
Opera, Opera GX, Yandex, Chromium) and Gecko browsers (Firefox, LibreWolf,
Waterfox) on the local computer, a remote computer over the admin share, or a
mounted disk image. Source databases are copied and hashed first; all parsing
happens on throwaway working copies, never on the original files.

Standard library only. Run with no arguments for guided (interactive) mode.
"""
import argparse
import configparser
import csv
import datetime as dt
import getpass
import hashlib
import html
import json
import os
import platform
import shutil
import socket
import sqlite3
import stat
import sys
from pathlib import Path
from urllib.parse import urlsplit, unquote

VERSION = "1.0.0"
UTC = dt.timezone.utc
WEBKIT_EPOCH = dt.datetime(1601, 1, 1, tzinfo=UTC)
UNIX_EPOCH = dt.datetime(1970, 1, 1, tzinfo=UTC)
US = dt.timedelta(microseconds=1)
SKIP_PROFILES = {"public", "default", "default user", "all users", "defaultapppool"}

CHROMIUM_BROWSERS = [
    ("Google Chrome", r"AppData\Local\Google\Chrome\User Data"),
    ("Microsoft Edge", r"AppData\Local\Microsoft\Edge\User Data"),
    ("Brave", r"AppData\Local\BraveSoftware\Brave-Browser\User Data"),
    ("Vivaldi", r"AppData\Local\Vivaldi\User Data"),
    ("Chromium", r"AppData\Local\Chromium\User Data"),
    ("Yandex", r"AppData\Local\Yandex\YandexBrowser\User Data"),
    ("Opera", r"AppData\Roaming\Opera Software\Opera Stable"),
    ("Opera GX", r"AppData\Roaming\Opera Software\Opera GX Stable"),
]
GECKO_BROWSERS = [
    ("Mozilla Firefox", r"AppData\Roaming\Mozilla\Firefox"),
    ("LibreWolf", r"AppData\Roaming\librewolf"),
    ("Waterfox", r"AppData\Roaming\Waterfox"),
]

# Chromium page-transition core types -> (description, initiation category)
CR_CORE = {
    0: ("Link", "Undetermined"),
    1: ("Typed in address bar", "User action"),
    2: ("Bookmark", "User action"),
    3: ("Embedded frame (automatic)", "Automatic"),
    4: ("Embedded frame (clicked)", "User action"),
    5: ("Address-bar suggestion", "User action"),
    6: ("Start-up / opened by another app", "Automatic"),
    7: ("Form submission", "User action"),
    8: ("Reload / session restore", "Undetermined"),
    9: ("Search keyword", "User action"),
    10: ("Search keyword (generated)", "Automatic"),
}
CR_FORWARD_BACK = 0x01000000
CR_CLIENT_REDIRECT = 0x40000000
CR_SERVER_REDIRECT = 0x80000000
CR_SOURCE = {0: "Synced from another device", 2: "Added by extension",
             3: "Imported (Firefox)", 4: "Imported (IE)", 5: "Imported (Safari)"}
CR_DL_STATE = {0: "In progress", 1: "Complete", 2: "Cancelled", 3: "Interrupted", 4: "Interrupted"}

FF_TYPE = {
    1: ("Link", "Undetermined"),
    2: ("Typed in address bar", "User action"),
    3: ("Bookmark", "User action"),
    4: ("Embedded content", "Automatic"),
    5: ("Permanent redirect", "Redirect"),
    6: ("Temporary redirect", "Redirect"),
    7: ("Download", "Undetermined"),
    8: ("Link inside frame", "Undetermined"),
    9: ("Reload", "Undetermined"),
}

INIT_ORDER = ["User action", "Undetermined", "Redirect", "Automatic"]


# ----------------------------------------------------------------- helpers
def now_utc():
    return dt.datetime.now(UTC)


def iso(d):
    return d.strftime("%Y-%m-%d %H:%M:%S") if d else ""


def local_str(d):
    if not d:
        return ""
    l = d.astimezone()
    return l.strftime("%Y-%m-%d %H:%M:%S ") + l.strftime("%z")[:3] + ":" + l.strftime("%z")[3:]


def safe_name(s):
    return "".join(c if c.isalnum() or c in "-_." else "_" for c in s).strip("_") or "x"


def sha256_file(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def rel(path_str):
    return Path(*path_str.split("\\"))


def domain_of(url):
    try:
        host = urlsplit(url).hostname or ""
    except ValueError:
        host = ""
    host = host.lower()
    return host[4:] if host.startswith("www.") else host


def domain_matches(dom, rules):
    return any(dom == r or dom.endswith("." + r) for r in rules)


def table_exists(con, name):
    return con.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", (name,)).fetchone() is not None


def columns(con, table):
    return {r[1] for r in con.execute(f"PRAGMA table_info({table})")}


def parse_when(s, end=False):
    s = s.strip()
    for fmt in ("%Y-%m-%d %H:%M:%S", "%Y-%m-%d %H:%M", "%Y-%m-%d"):
        try:
            d = dt.datetime.strptime(s, fmt)
        except ValueError:
            continue
        if end and fmt == "%Y-%m-%d":
            d += dt.timedelta(days=1)  # date-only end is inclusive of that whole day
        return d.astimezone(UTC)      # naive -> interpreted as this computer's local time
    raise SystemExit(f"Could not parse date/time '{s}'. Use YYYY-MM-DD or 'YYYY-MM-DD HH:MM'.")


def split_list(s):
    if not s:
        return []
    if s.startswith("@"):
        s = Path(s[1:]).read_text(encoding="utf-8").replace("\n", ",")
    return [x.strip().lower() for x in s.split(",") if x.strip() and not x.strip().startswith("#")]


# ----------------------------------------------------------------- case & audit
class Case:
    def __init__(self, out_dir, case_id):
        stamp = dt.datetime.now().strftime("%Y%m%d-%H%M%S")
        self.dir = Path(out_dir) / safe_name(case_id) / f"collection-{stamp}"
        self.evidence = self.dir / "evidence"
        self.working = self.dir / "_working"
        self.evidence.mkdir(parents=True, exist_ok=False)
        self.working.mkdir()
        self.audit_path = self.dir / "audit_log.txt"
        self.manifest = []
        self.errors = []

    def log(self, msg):
        line = f"{now_utc().strftime('%Y-%m-%dT%H:%M:%SZ')}\t{msg}"
        with open(self.audit_path, "a", encoding="utf-8") as f:
            f.write(line + "\n")
        print(line)


def copy_with_hash(case, src, dst):
    """Stream-copy src->dst while hashing, verify the copy, and re-hash the source
    to detect a live (changing) file. Evidence copies are made read-only."""
    rec = {"source": str(src), "evidence_copy": str(dst.relative_to(case.dir))}
    try:
        st = src.stat()
        rec["size"] = st.st_size
        rec["source_modified_utc"] = iso(dt.datetime.fromtimestamp(st.st_mtime, UTC))
        dst.parent.mkdir(parents=True, exist_ok=True)
        h = hashlib.sha256()
        with open(src, "rb") as f, open(dst, "wb") as g:
            for chunk in iter(lambda: f.read(1 << 20), b""):
                h.update(chunk)
                g.write(chunk)
        rec["sha256"] = h.hexdigest()
        rec["copy_verified"] = sha256_file(dst) == rec["sha256"]
        try:
            rec["source_unchanged"] = sha256_file(src) == rec["sha256"]
        except OSError:
            rec["source_unchanged"] = None
        os.chmod(dst, stat.S_IREAD)
        note = "" if rec["source_unchanged"] else " (source changed after copy - browser likely open)"
        case.log(f"ACQUIRED {src} sha256={rec['sha256']} verified={rec['copy_verified']}{note}")
    except OSError as e:
        rec["error"] = f"{type(e).__name__}: {e}"
        case.errors.append(f"Could not copy {src}: {rec['error']}")
        case.log(f"ERROR copying {src}: {rec['error']}")
    case.manifest.append(rec)
    return rec


def acquire_db(case, src_main, dest_rel):
    """Acquire a SQLite DB plus its -wal/-journal companions. Returns path to a
    disposable working copy (or None if the main file could not be copied)."""
    ev_dir = case.evidence / dest_rel
    copied = []
    for suffix in ("", "-wal", "-journal"):
        s = Path(str(src_main) + suffix)
        if s.exists():
            rec = copy_with_hash(case, s, ev_dir / s.name)
            if "error" not in rec:
                copied.append(ev_dir / s.name)
            elif suffix == "":
                return None
    if not copied:
        return None
    work_dir = case.working / dest_rel
    work_dir.mkdir(parents=True, exist_ok=True)
    for f in copied:
        shutil.copyfile(f, work_dir / f.name)
    return work_dir / src_main.name


# ----------------------------------------------------------------- discovery
def chromium_profiles(base):
    """Yield (profile_dir, display_name, signed_in_account)."""
    info = {}
    ls = base / "Local State"
    if ls.exists():
        try:
            info = json.loads(ls.read_text(encoding="utf-8", errors="replace")).get("profile", {}).get("info_cache", {})
        except (ValueError, OSError):
            info = {}
    candidates = [base] + sorted(p for p in base.iterdir() if p.is_dir())
    for d in candidates:
        if (d / "History").is_file():
            meta = info.get(d.name, {}) if d != base else {}
            yield d, meta.get("name", "") or d.name, meta.get("user_name", "")


def gecko_profiles(base):
    names = {}
    ini = base / "profiles.ini"
    if ini.exists():
        cp = configparser.ConfigParser(interpolation=None)
        try:
            cp.read(ini, encoding="utf-8")
            for sec in cp.sections():
                if cp.has_option(sec, "Path"):
                    names[Path(*cp.get(sec, "Path").replace("\\", "/").split("/")).name.lower()] = cp.get(sec, "Name", fallback="")
        except configparser.Error:
            pass
    prof_root = base / "Profiles"
    if prof_root.is_dir():
        for d in sorted(prof_root.iterdir()):
            if (d / "places.sqlite").is_file():
                yield d, names.get(d.name.lower(), "") or d.name, ""


# ----------------------------------------------------------------- parsers
def parse_chromium(db, start, end, ctx):
    visits, downloads = [], []
    con = sqlite3.connect(str(db))
    try:
        vc = columns(con, "visits")
        dur = "v.visit_duration" if "visit_duration" in vc else "0"
        orig = "v.originator_cache_guid" if "originator_cache_guid" in vc else "''"
        src = "(SELECT s.source FROM visit_source s WHERE s.id=v.id)" if table_exists(con, "visit_source") else "NULL"
        q = (f"SELECT u.url, u.title, v.visit_time, v.transition, {dur}, {orig}, {src}, u.visit_count, u.typed_count "
             "FROM visits v JOIN urls u ON u.id=v.url WHERE v.visit_time>=? AND v.visit_time<? ORDER BY v.visit_time")
        for url, title, vt, tr, d, og, source, vcount, tcount in con.execute(
                q, ((start - WEBKIT_EPOCH) // US, (end - WEBKIT_EPOCH) // US)):
            tr = (tr or 0) & 0xFFFFFFFF
            nav, init = CR_CORE.get(tr & 0xFF, (f"Type {tr & 0xFF}", "Undetermined"))
            if tr & (CR_CLIENT_REDIRECT | CR_SERVER_REDIRECT):
                nav += " -> redirect"
                init = "Redirect"
            if tr & CR_FORWARD_BACK:
                nav += " (back/forward)"
            if source in CR_SOURCE:
                origin = CR_SOURCE[source]
            elif og:
                origin = "Synced from another device"
            else:
                origin = "This device"
            visits.append(dict(ctx, when=WEBKIT_EPOCH + dt.timedelta(microseconds=vt), url=url or "",
                               title=title or "", nav=nav, init=init, origin=origin,
                               dur=round((d or 0) / 1e6, 1), vcount=vcount or 0, tcount=tcount or 0))
        if table_exists(con, "downloads"):
            dc = columns(con, "downloads")
            mime = "d.mime_type" if "mime_type" in dc else "''"
            tab = "d.tab_url" if "tab_url" in dc else "''"
            chain = ("(SELECT c.url FROM downloads_url_chains c WHERE c.id=d.id ORDER BY c.chain_index DESC LIMIT 1)"
                     if table_exists(con, "downloads_url_chains") else "''")
            q = (f"SELECT d.target_path, d.start_time, d.received_bytes, d.total_bytes, d.state, {mime}, {tab}, "
                 f"d.referrer, {chain} FROM downloads d WHERE d.start_time>=? AND d.start_time<? ORDER BY d.start_time")
            for path, stt, rb, tb, state, mt, tu, ref, curl in con.execute(
                    q, ((start - WEBKIT_EPOCH) // US, (end - WEBKIT_EPOCH) // US)):
                downloads.append(dict(ctx, when=WEBKIT_EPOCH + dt.timedelta(microseconds=stt), file=path or "",
                                      url=curl or "", page=tu or ref or "", size=tb or rb or 0,
                                      state=CR_DL_STATE.get(state, str(state)), mime=mt or ""))
    finally:
        con.close()
    return visits, downloads


def parse_gecko(db, start, end, ctx):
    visits, downloads = [], []
    con = sqlite3.connect(str(db))
    try:
        q = ("SELECT p.url, p.title, v.visit_date, v.visit_type, p.visit_count, p.typed "
             "FROM moz_historyvisits v JOIN moz_places p ON p.id=v.place_id "
             "WHERE v.visit_date>=? AND v.visit_date<? ORDER BY v.visit_date")
        for url, title, vd, vt, vcount, typed in con.execute(q, ((start - UNIX_EPOCH) // US, (end - UNIX_EPOCH) // US)):
            nav, init = FF_TYPE.get(vt, (f"Type {vt}", "Undetermined"))
            visits.append(dict(ctx, when=UNIX_EPOCH + dt.timedelta(microseconds=vd), url=url or "", title=title or "",
                               nav=nav, init=init, origin="Not recorded by browser", dur=0.0,
                               vcount=vcount or 0, tcount=typed or 0))
        if table_exists(con, "moz_annos") and table_exists(con, "moz_anno_attributes"):
            q = ("SELECT p.url, a.content, a.dateAdded FROM moz_annos a "
                 "JOIN moz_anno_attributes n ON n.id=a.anno_attribute_id JOIN moz_places p ON p.id=a.place_id "
                 "WHERE n.name='downloads/destinationFileURI' AND a.dateAdded>=? AND a.dateAdded<? ORDER BY a.dateAdded")
            for url, content, added in con.execute(q, ((start - UNIX_EPOCH) // US, (end - UNIX_EPOCH) // US)):
                f = unquote(content or "")
                if f.startswith("file:///"):
                    f = f[8:].replace("/", "\\")
                downloads.append(dict(ctx, when=UNIX_EPOCH + dt.timedelta(microseconds=added), file=f, url=url or "",
                                      page="", size=0, state="Recorded", mime=""))
    finally:
        con.close()
    return visits, downloads


# ----------------------------------------------------------------- collection
def resolve_root(args):
    if args.root:
        return Path(args.root), "Disk image / folder: " + args.root
    local_names = {"", ".", "localhost", "127.0.0.1", socket.gethostname().lower()}
    if not args.computer or args.computer.lower() in local_names:
        drive = os.environ.get("SystemDrive", "C:")
        return Path(drive + "\\Users"), f"Local computer ({socket.gethostname()})"
    return Path(f"\\\\{args.computer}\\{args.share}\\Users"), f"Remote computer {args.computer} (\\\\{args.computer}\\{args.share})"


def collect(args, case, start, end):
    root, target_desc = resolve_root(args)
    case.log(f"TARGET {target_desc} -> {root}")
    if not root.is_dir():
        raise SystemExit(f"Cannot reach {root}. For a remote computer you need local admin rights on it, the admin "
                         f"share enabled, and file sharing allowed through its firewall.")
    wanted = set(split_list(args.user)) if args.user else None
    accounts = []
    for d in sorted(root.iterdir()):
        if not d.is_dir() or d.name.lower() in SKIP_PROFILES:
            continue
        if wanted is not None and d.name.lower() not in wanted:
            continue
        accounts.append(d)
    if wanted:
        missing = wanted - {a.name.lower() for a in accounts}
        for m in sorted(missing):
            case.errors.append(f"User profile folder '{m}' not found under {root}")
            case.log(f"WARNING user profile '{m}' not found")
    visits, downloads, sources = [], [], []
    for acct in accounts:
        case.log(f"SCAN account {acct.name}")
        found = []
        for browser, relpath in CHROMIUM_BROWSERS:
            base = acct / rel(relpath)
            if base.is_dir():
                for prof, pname, signed in chromium_profiles(base):
                    found.append(("chromium", browser, prof, prof / "History", pname, signed))
        for browser, relpath in GECKO_BROWSERS:
            base = acct / rel(relpath)
            if base.is_dir():
                for prof, pname, signed in gecko_profiles(base):
                    found.append(("gecko", browser, prof, prof / "places.sqlite", pname, signed))
        for kind, browser, prof, dbfile, pname, signed in found:
            dest_rel = Path(safe_name(acct.name), safe_name(browser), safe_name(prof.name))
            work = acquire_db(case, dbfile, dest_rel)
            src = dict(account=acct.name, browser=browser, profile=pname, profile_dir=str(prof),
                       signed_in=signed, visits=0, downloads=0, status="OK")
            if work is None:
                src["status"] = "Not acquired (see errors)"
                sources.append(src)
                continue
            ctx = dict(account=acct.name, browser=browser, profile=pname, signed_in=signed)
            try:
                v, dl = (parse_chromium if kind == "chromium" else parse_gecko)(work, start, end, ctx)
            except sqlite3.DatabaseError as e:
                case.errors.append(f"Could not parse {dbfile}: {e}")
                case.log(f"ERROR parsing {dbfile}: {e}")
                src["status"] = f"Parse error: {e}"
                sources.append(src)
                continue
            src["visits"], src["downloads"] = len(v), len(dl)
            case.log(f"PARSED {browser} / {pname} ({acct.name}): {len(v)} visits, {len(dl)} downloads in scope")
            visits += v
            downloads += dl
            sources.append(src)
        if not found:
            case.log(f"No supported browser profiles found for {acct.name}")
    shutil.rmtree(case.working, ignore_errors=True)
    case.log("Working copies deleted; evidence copies retained read-only")
    return visits, downloads, sources, target_desc, [a.name for a in accounts]


def apply_scope(visits, downloads, terms, exclude):
    excluded = 0
    kept = []
    for v in visits:
        v["domain"] = domain_of(v["url"])
        if exclude and domain_matches(v["domain"], exclude):
            excluded += 1
            continue
        hay = (v["url"] + " " + v["title"]).lower()
        v["match"] = [t for t in terms if t in hay]
        kept.append(v)
    kept_dl = []
    for d in downloads:
        d["domain"] = domain_of(d["url"])
        if exclude and (domain_matches(d["domain"], exclude) or domain_matches(domain_of(d["page"]), exclude)):
            excluded += 1
            continue
        hay = (d["url"] + " " + d["file"] + " " + d["page"]).lower()
        d["match"] = [t for t in terms if t in hay]
        kept_dl.append(d)
    kept.sort(key=lambda r: r["when"])
    kept_dl.sort(key=lambda r: r["when"])
    for i, v in enumerate(kept, 1):
        v["id"] = f"V{i:06d}"
    for i, d in enumerate(kept_dl, 1):
        d["id"] = f"D{i:05d}"
    return kept, kept_dl, excluded


# ----------------------------------------------------------------- outputs
def write_csv_json(case, visits, downloads):
    vcols = ["id", "local_time", "utc_time", "account", "browser", "profile", "signed_in", "domain", "url", "title",
             "nav", "init", "origin", "dur", "vcount", "tcount", "match"]
    with open(case.dir / "visits.csv", "w", newline="", encoding="utf-8-sig") as f:
        w = csv.writer(f)
        w.writerow(["Record", "Local time", "UTC time", "Windows account", "Browser", "Profile", "Signed-in account",
                    "Domain", "URL", "Title", "Navigation (as recorded)", "Initiation", "Origin", "Duration (s)",
                    "URL total visits", "URL typed count", "Scope terms matched"])
        for v in visits:
            w.writerow([v["id"], local_str(v["when"]), iso(v["when"]), v["account"], v["browser"], v["profile"],
                        v["signed_in"], v["domain"], v["url"], v["title"], v["nav"], v["init"], v["origin"],
                        v["dur"], v["vcount"], v["tcount"], "; ".join(v["match"])])
    with open(case.dir / "downloads.csv", "w", newline="", encoding="utf-8-sig") as f:
        w = csv.writer(f)
        w.writerow(["Record", "Local time", "UTC time", "Windows account", "Browser", "Profile", "Saved as",
                    "Download URL", "From page", "Size (bytes)", "State", "MIME type", "Scope terms matched"])
        for d in downloads:
            w.writerow([d["id"], local_str(d["when"]), iso(d["when"]), d["account"], d["browser"], d["profile"],
                        d["file"], d["url"], d["page"], d["size"], d["state"], d["mime"], "; ".join(d["match"])])
    ser = lambda r: {**{k: v for k, v in r.items() if k != "when"}, "utc_time": iso(r["when"]), "local_time": local_str(r["when"])}
    (case.dir / "records.json").write_text(json.dumps(
        {"visits": [ser(v) for v in visits], "downloads": [ser(d) for d in downloads]}, indent=1), encoding="utf-8")
    del vcols


def esc(s):
    return html.escape(str(s if s is not None else ""))


def table(headers, rows, cls=""):
    h = "".join(f"<th>{esc(x)}</th>" for x in headers)
    b = "".join("<tr>" + "".join(f"<td>{c}</td>" for c in r) + "</tr>" for r in rows)
    return f'<table class="{cls}"><thead><tr>{h}</tr></thead><tbody>{b}</tbody></table>'


def build_report(case, args, meta, visits, downloads, sources, excluded):
    tzname = dt.datetime.now().astimezone().tzname()
    counts = {k: 0 for k in INIT_ORDER}
    for v in visits:
        counts[v["init"]] = counts.get(v["init"], 0) + 1
    synced = sum(1 for v in visits if v["origin"].startswith("Synced"))
    matched = sum(1 for v in visits if v["match"])
    domains = {}
    for v in visits:
        d = domains.setdefault(v["domain"] or "(none)", {"n": 0, "u": 0, "first": v["when"], "last": v["when"], "dur": 0.0})
        d["n"] += 1
        d["u"] += v["init"] == "User action"
        d["last"] = v["when"]
        d["dur"] += v["dur"]
    days = {}
    for v in visits:
        k = v["when"].astimezone().strftime("%Y-%m-%d (%a)")
        d = days.setdefault(k, {"n": 0, "u": 0, "first": v["when"], "last": v["when"]})
        d["n"] += 1
        d["u"] += v["init"] == "User action"
        d["last"] = v["when"]

    case_rows = [
        ("Case / matter ID", args.case), ("Subject of review", args.subject or "(not specified)"),
        ("Authorization", args.authorization), ("Stated purpose", args.purpose or "(not specified)"),
        ("Examiner", args.examiner), ("Target", meta["target"]),
        ("Windows accounts examined", ", ".join(meta["accounts"]) or "(none found)"),
        ("Review period (local)", (f"{args.period_label}: " if args.period_label else "") +
         ("all records" if args.all_history else f"{local_str(meta['start'])} to {local_str(meta['end'])} (end exclusive)")),
        ("Scope terms flagged", ", ".join(meta["terms"]) or "(none)"),
        ("Privacy exclusion rules", (", ".join(meta["exclude"]) + f" - {excluded} record(s) withheld") if meta["exclude"] else "(none)"),
        ("Collected", f"{local_str(meta['collected'])} by {meta['operator']} on {meta['workstation']}"),
        ("Times shown in", f"Examiner workstation time zone ({tzname}); UTC also given"),
        ("Tool", f"HistScope {VERSION}, Python {platform.python_version()}"),
    ]
    case_html = "".join(f"<tr><th>{esc(k)}</th><td>{esc(v)}</td></tr>" for k, v in case_rows)

    stat_cards = [("Visits in scope", len(visits)), ("Unique domains", len(domains)),
                  ("Recorded as user action", counts.get("User action", 0)),
                  ("Undetermined", counts.get("Undetermined", 0)),
                  ("Redirect / automatic", counts.get("Redirect", 0) + counts.get("Automatic", 0)),
                  ("Synced from other devices", synced), ("Downloads", len(downloads)),
                  ("Matching scope terms", matched)]
    cards = "".join(f'<div class="card"><div class="n">{n:,}</div><div class="l">{esc(l)}</div></div>' for l, n in stat_cards)

    src_tbl = table(["Account", "Browser", "Profile", "Signed-in account", "Visits", "Downloads", "Status"],
                    [[esc(s["account"]), esc(s["browser"]), esc(s["profile"]), esc(s["signed_in"] or "-"),
                      f'{s["visits"]:,}', f'{s["downloads"]:,}', esc(s["status"])] for s in sources]) if sources else "<p>No browser profiles found.</p>"

    day_tbl = table(["Date (local)", "Visits", "User action", "First", "Last"],
                    [[esc(k), f'{d["n"]:,}', f'{d["u"]:,}', esc(d["first"].astimezone().strftime("%H:%M:%S")),
                      esc(d["last"].astimezone().strftime("%H:%M:%S"))] for k, d in sorted(days.items())], "num")
    dom_tbl = table(["Domain", "Visits", "User action", "First seen (local)", "Last seen (local)", "Recorded duration (s)"],
                    [[esc(k), f'{d["n"]:,}', f'{d["u"]:,}', esc(local_str(d["first"])), esc(local_str(d["last"])),
                      f'{d["dur"]:,.0f}'] for k, d in sorted(domains.items(), key=lambda x: -x[1]["n"])], "num sortable")
    dl_tbl = table(["Record", "Local time", "Account", "Browser / profile", "Saved as", "Download URL", "From page", "Size", "State", "Scope term"],
                   [[esc(d["id"]), esc(local_str(d["when"])), esc(d["account"]), esc(f'{d["browser"]} / {d["profile"]}'),
                     esc(d["file"]), f'<span class="url">{esc(d["url"])}</span>', f'<span class="url">{esc(d["page"])}</span>',
                     f'{d["size"]:,}' if d["size"] else "-", esc(d["state"]), esc(", ".join(d["match"]))] for d in downloads]) if downloads else "<p>No downloads recorded in the review period.</p>"

    man_tbl = table(["Source file", "Evidence copy", "Size", "Source modified (UTC)", "SHA-256", "Copy verified", "Source stable"],
                    [[esc(m["source"]), esc(m["evidence_copy"]), f'{m.get("size", 0):,}', esc(m.get("source_modified_utc", "")),
                      f'<code>{esc(m.get("sha256", m.get("error", "")))}</code>', esc(m.get("copy_verified", "-")),
                      esc({True: "Yes", False: "No - changed (live)", None: "Unknown"}.get(m.get("source_unchanged"), "-"))]
                     for m in case.manifest])
    errs = "".join(f"<li>{esc(e)}</li>" for e in case.errors) or "<li>None.</li>"

    data = [{"id": v["id"], "t": local_str(v["when"]), "u": iso(v["when"]), "a": v["account"],
             "b": f'{v["browser"]} / {v["profile"]}', "ti": v["title"], "url": v["url"], "d": v["domain"],
             "nav": v["nav"], "i": v["init"], "o": v["origin"], "du": v["dur"], "m": ", ".join(v["match"])} for v in visits]
    data_json = json.dumps(data, ensure_ascii=False).replace("</", "<\\/")
    browsers = sorted({r["b"] for r in data})
    opt = lambda vals: "".join(f"<option>{esc(x)}</option>" for x in vals)

    rep = (TEMPLATE
           .replace("{{TITLE}}", esc(f"Browser History Review - {args.case}"))
           .replace("{{CASE}}", esc(args.case))
           .replace("{{CASE_TABLE}}", case_html)
           .replace("{{CARDS}}", cards)
           .replace("{{SOURCES}}", src_tbl)
           .replace("{{DAYS}}", day_tbl)
           .replace("{{DOMAINS}}", dom_tbl)
           .replace("{{DOWNLOADS}}", dl_tbl)
           .replace("{{MANIFEST}}", man_tbl)
           .replace("{{ERRORS}}", errs)
           .replace("{{BROWSER_OPTS}}", opt(browsers))
           .replace("{{INIT_OPTS}}", opt(INIT_ORDER))
           .replace("{{ORIGIN_OPTS}}", opt(sorted({r["o"] for r in data})))
           .replace("{{EXAMINER}}", esc(args.examiner))
           .replace("{{GENERATED}}", esc(local_str(now_utc())))
           .replace("{{VERSION}}", VERSION)
           .replace("{{DATA}}", data_json))
    path = case.dir / f"HistScope_Report_{safe_name(args.case)}.html"
    path.write_text(rep, encoding="utf-8")
    return path


TEMPLATE = r"""<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>{{TITLE}}</title>
<style>
:root{--ink:#1d2430;--muted:#5b6575;--line:#d9dee6;--bg:#fff;--soft:#f4f6f9;--accent:#2f5d8a;--flag:#fff4cc}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.5 "Segoe UI",system-ui,sans-serif}
.wrap{max-width:1400px;margin:0 auto;padding:24px 16px 64px}
header{border-bottom:3px solid var(--accent);padding-bottom:12px;margin-bottom:8px}
h1{font-size:22px;margin:0}h2{font-size:17px;margin:32px 0 8px;padding-bottom:4px;border-bottom:1px solid var(--line)}
.conf{color:#8a1c1c;font-weight:600;letter-spacing:.04em;font-size:12px;text-transform:uppercase}
.muted{color:var(--muted)}table{border-collapse:collapse;width:100%;margin:8px 0}
th,td{border:1px solid var(--line);padding:5px 8px;text-align:left;vertical-align:top}
thead th{background:var(--soft);font-weight:600;position:sticky;top:0}
table.kv th{width:240px;background:var(--soft)}table.num td:not(:first-child){font-variant-numeric:tabular-nums}
.cards{display:grid;grid-template-columns:repeat(auto-fill,minmax(160px,1fr));gap:10px;margin:12px 0}
.card{border:1px solid var(--line);border-radius:6px;padding:10px 12px;background:var(--soft)}
.card .n{font-size:22px;font-weight:600}.card .l{color:var(--muted);font-size:12px}
.url{word-break:break-all;font-family:Consolas,monospace;font-size:12px}code{font-size:11px;word-break:break-all}
.note{background:var(--soft);border-left:4px solid var(--accent);padding:10px 14px;margin:10px 0}
.note li{margin:4px 0}.controls{display:flex;flex-wrap:wrap;gap:8px;align-items:center;margin:8px 0}
.controls input[type=search]{flex:1 1 260px;padding:6px 8px;border:1px solid var(--line);border-radius:4px}
.controls select,.controls button{padding:6px 8px;border:1px solid var(--line);border-radius:4px;background:#fff}
.controls button{cursor:pointer}tr.flag td{background:var(--flag)}
th.sort{cursor:pointer;user-select:none}th.sort:after{content:" \2195";color:#aab}
.scroll{overflow-x:auto}.pager{display:flex;gap:8px;align-items:center;margin:8px 0}
.sig{display:grid;grid-template-columns:repeat(auto-fit,minmax(280px,1fr));gap:24px;margin-top:16px}
.sig div{border-top:1px solid var(--ink);padding-top:4px;margin-top:48px}
footer{margin-top:40px;color:var(--muted);font-size:12px}
@media print{.controls,.pager,.noprint{display:none!important}.wrap{max-width:none;padding:0}thead th{position:static}
 h2{break-after:avoid}tr{break-inside:avoid}body{font-size:10px}}
</style></head><body><div class="wrap">
<header><div class="conf">Confidential - prepared for an authorized workplace investigation</div>
<h1>Browser History Review</h1><div class="muted">Case {{CASE}} &middot; generated {{GENERATED}} &middot; HistScope {{VERSION}}</div></header>

<h2>1. Case information</h2>
<table class="kv"><tbody>{{CASE_TABLE}}</tbody></table>

<h2>2. Summary of records</h2>
<div class="cards">{{CARDS}}</div>
<div class="scroll">{{SOURCES}}</div>

<h2>3. How to read this report</h2>
<div class="note"><p><b>This report states what the browser databases recorded. It does not draw conclusions about intent,
conduct, or whether any policy was violated.</b> Those determinations belong to the reviewing parties, ideally after the
employee has had an opportunity to explain the activity.</p>
<ul>
<li><b>A record is not proof of deliberate viewing.</b> Pages can load through redirects, pop-ups, advertisements,
embedded content, link previews, restored sessions, or scripts. The <i>Initiation</i> column reflects the browser's own
classification: <i>User action</i> (typed, bookmark, form, search), <i>Undetermined</i> (links and reloads, which may be
clicked or script-driven), <i>Redirect</i> and <i>Automatic</i>.</li>
<li><b>Attribution.</b> Records show which Windows account and browser profile they were stored in, not which person was
at the keyboard. Consider shared or unlocked computers, shared credentials, and remote-access sessions.</li>
<li><b>Synced visits.</b> Visits marked <i>Synced from another device</i> were made on a different device signed into the
same browser account (for example a personal phone) and were not made on this computer. Firefox does not record this
distinction, so its origin is shown as <i>Not recorded</i>.</li>
<li><b>Completeness.</b> Private/InPrivate/Incognito browsing, cleared history, browsers not supported by this tool, and
activity on other devices are not captured. Absence of a record does not mean absence of activity.</li>
<li><b>Time.</b> Times come from the target computer's clock at the time of the visit and are shown in the examiner's
time zone. If the target was in a different time zone or its clock was wrong, adjust accordingly.</li>
<li><b>Duration</b> values (Chromium only) measure how long a tab stayed on a page, including time the tab sat in the
background. Treat them as an upper bound, not time spent reading.</li>
<li><b>Titles</b> are the most recent title the browser stored for that URL and may differ from what was shown at the
time of the visit.</li>
<li><b>Scope-term highlighting</b> is a navigation aid. Highlighted rows are not findings, and non-highlighted rows are not
cleared; all in-scope records are included so activity can be seen in context.</li>
<li>URLs are deliberately shown as plain text, not links, so reviewers do not revisit sites or alter the record.</li>
</ul></div>

<h2>4. Activity by day</h2>
<div class="scroll">{{DAYS}}</div>

<h2>5. Domains visited</h2>
<p class="muted noprint">Click a column heading to sort.</p>
<div class="scroll">{{DOMAINS}}</div>

<h2>6. Visit records</h2>
<div class="controls">
<input type="search" id="q" placeholder="Search URL, title or domain...">
<select id="fb"><option value="">All browsers / profiles</option>{{BROWSER_OPTS}}</select>
<select id="fi"><option value="">All initiation types</option>{{INIT_OPTS}}</select>
<select id="fo"><option value="">All origins</option>{{ORIGIN_OPTS}}</select>
<label><input type="checkbox" id="fm"> Scope-term matches only</label>
<button id="pr">Print filtered records</button>
</div>
<div class="muted" id="cnt"></div>
<div class="scroll"><table id="vt"><thead><tr>
<th class="sort" data-k="id">Record</th><th class="sort" data-k="u">Local time</th><th class="sort" data-k="a">Account</th>
<th class="sort" data-k="b">Browser / profile</th><th class="sort" data-k="ti">Title</th><th class="sort" data-k="url">URL</th>
<th class="sort" data-k="nav">Navigation (as recorded)</th><th class="sort" data-k="i">Initiation</th>
<th class="sort" data-k="o">Origin</th><th class="sort" data-k="du">Duration (s)</th><th class="sort" data-k="m">Scope term</th>
</tr></thead><tbody></tbody></table></div>
<div class="pager"><button id="prev">&larr; Previous</button><span id="pg"></span><button id="next">Next &rarr;</button></div>

<h2>7. Downloads</h2>
<div class="scroll">{{DOWNLOADS}}</div>

<h2>8. Evidence manifest</h2>
<p>Each source database was stream-copied and hashed (SHA-256) before analysis; the copy was re-hashed to verify it and
the source re-hashed to detect changes during collection. Evidence copies are stored read-only in the <code>evidence</code>
folder of this collection. Analysis used disposable working copies that were deleted afterwards. Every step is recorded
with a UTC timestamp in <code>audit_log.txt</code>; hashes of this report and the exports are in <code>report_hashes.txt</code>.</p>
<div class="scroll">{{MANIFEST}}</div>
<p><b>Collection errors and warnings:</b></p><ul>{{ERRORS}}</ul>

<h2>9. Method</h2>
<ol>
<li>The examiner entered the case ID, authorization, review period, and accounts before collection began.</li>
<li>Supported browser profiles were located under the selected Windows accounts only.</li>
<li>History databases (with write-ahead logs and journals, which hold recent unsaved records) were copied and hashed.</li>
<li>Only visits and downloads dated inside the review period were extracted. Records outside the period were not read
into the report. Records matching privacy exclusion rules, if any, were withheld and only their count is shown.</li>
<li>Browser-recorded fields were reported without alteration. The <i>Initiation</i> and <i>Origin</i> columns are direct
translations of the browser's stored codes.</li>
</ol>

<h2>10. Examiner attestation</h2>
<p>I collected and prepared this report using the method above. To the best of my knowledge it accurately represents the
data recorded on the target system for the stated period and scope, and I have not added interpretations or conclusions.</p>
<div class="sig"><div>Examiner: {{EXAMINER}} &mdash; signature / date</div><div>Reviewed by (HR / Legal) &mdash; signature / date</div></div>
<footer>HistScope {{VERSION}}. Report contains confidential personal information; distribute only to those with a need to know.</footer>
</div>
<script type="application/json" id="data">{{DATA}}</script>
<script>
(function(){
var D=JSON.parse(document.getElementById('data').textContent),PS=200,page=0,sk='u',sd=1,rows=D,all=false;
var $=function(i){return document.getElementById(i)},tb=document.querySelector('#vt tbody');
var keys=['id','t','a','b','ti','url','nav','i','o','du','m'];
function filt(){var q=$('q').value.toLowerCase(),b=$('fb').value,i=$('fi').value,o=$('fo').value,m=$('fm').checked;
 rows=D.filter(function(r){return(!b||r.b===b)&&(!i||r.i===i)&&(!o||r.o===o)&&(!m||r.m)&&
  (!q||(r.url+' '+r.ti+' '+r.d).toLowerCase().indexOf(q)>=0)});
 rows.sort(function(x,y){var a=x[sk],c=y[sk];return(a<c?-1:a>c?1:0)*sd});page=0;draw()}
function draw(){tb.textContent='';var n=Math.max(1,Math.ceil(rows.length/PS));if(page>=n)page=n-1;
 var s=all?rows:rows.slice(page*PS,page*PS+PS),f=document.createDocumentFragment();
 s.forEach(function(r){var tr=document.createElement('tr');if(r.m)tr.className='flag';
  keys.forEach(function(k){var td=document.createElement('td');td.textContent=k==='du'?(r.du?r.du:''):r[k];
   if(k==='url')td.className='url';if(k==='t')td.title='UTC '+r.u;tr.appendChild(td)});f.appendChild(tr)});
 tb.appendChild(f);$('cnt').textContent=rows.length.toLocaleString()+' of '+D.length.toLocaleString()+' records shown by current filters';
 $('pg').textContent='Page '+(page+1)+' of '+n;$('prev').disabled=page===0;$('next').disabled=page>=n-1}
['q','fb','fi','fo','fm'].forEach(function(i){$(i).addEventListener('input',filt)});
$('prev').onclick=function(){page--;draw()};$('next').onclick=function(){page++;draw()};
document.querySelectorAll('#vt th.sort').forEach(function(th){th.onclick=function(){var k=th.dataset.k==='u'?'u':th.dataset.k;
 if(sk===k)sd=-sd;else{sk=k;sd=1}filt()}});
$('pr').onclick=function(){all=true;draw();window.print();all=false;draw()};
document.querySelectorAll('table.sortable').forEach(function(t){t.querySelectorAll('th').forEach(function(th,ci){
 th.classList.add('sort');var dir=1;th.onclick=function(){var b=t.tBodies[0],r=[].slice.call(b.rows);dir=-dir;
 r.sort(function(x,y){var a=x.cells[ci].textContent,c=y.cells[ci].textContent,na=parseFloat(a.replace(/,/g,'')),nc=parseFloat(c.replace(/,/g,''));
  if(!isNaN(na)&&!isNaN(nc)&&/^[\d,.]+$/.test(a))return(na-nc)*dir;return a.localeCompare(c)*dir});
 r.forEach(function(x){b.appendChild(x)})}})});
filt();
})();
</script></body></html>
"""


# ----------------------------------------------------------------- CLI
def interactive_argv():
    print(f"HistScope {VERSION} - guided mode (press Enter to accept [defaults])\n")

    def ask(prompt, default="", required=False):
        while True:
            v = input(f"{prompt}{f' [{default}]' if default else ''}: ").strip() or default
            if v or not required:
                return v
            print("  This field is required.")
    argv = []
    comp = ask("Computer name (blank = this computer)")
    if comp:
        argv += ["--computer", comp]
    users = ask("Windows profile folder(s) to examine, comma-separated (or * for all)", required=True)
    argv += ["--all-users"] if users == "*" else ["--user", users]
    period = ask("History to pull: number of days, 'all', or a start date YYYY-MM-DD", "30")
    if period.lower() == "all":
        argv += ["--all-history"]
    elif period.replace(".", "", 1).isdigit():
        argv += ["--days", period]
    else:
        argv += ["--from", period, "--to", ask("Review period end, inclusive (YYYY-MM-DD)", dt.date.today().isoformat())]
    argv += ["--case", ask("Case / matter ID", required=True)]
    argv += ["--subject", ask("Employee under review (name as it should appear)")]
    argv += ["--examiner", ask("Examiner name", getpass.getuser())]
    argv += ["--authorization", ask("Authorized by (name, title, reference/date)", required=True)]
    argv += ["--purpose", ask("Purpose / allegation scope (neutral wording)")]
    t = ask("Scope terms to flag, comma-separated (optional)")
    if t:
        argv += ["--terms", t]
    x = ask("Domains to withhold for privacy, comma-separated or @file (optional)")
    if x:
        argv += ["--exclude-domains", x]
    argv += ["--out", ask("Output folder", "HistScope Cases")]
    return argv


def main(argv=None):
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(errors="replace")
        except AttributeError:
            pass
    if argv is None:
        argv = sys.argv[1:] or interactive_argv()
    p = argparse.ArgumentParser(prog="histscope", description="Browser history collection and impartial reporting "
                                "for authorized workplace investigations.")
    t = p.add_argument_group("target")
    t.add_argument("--computer", help="Remote computer name or IP (read via \\\\NAME\\C$). Omit for this computer.")
    t.add_argument("--share", default="C$", help="Admin share holding the Users folder (default C$)")
    t.add_argument("--root", help="Read a Users folder directly instead, e.g. a mounted forensic image: E:\\Users")
    g = t.add_mutually_exclusive_group(required=True)
    g.add_argument("--user", help="Comma-separated Windows profile folder names to examine")
    g.add_argument("--all-users", action="store_true", help="Examine every profile on the target (use sparingly)")
    s = p.add_argument_group("scope")
    per = s.add_mutually_exclusive_group(required=True)
    per.add_argument("--from", dest="start", help="Start of review period, local time (YYYY-MM-DD[ HH:MM])")
    per.add_argument("--days", type=float, help="Pull the last N days of history (e.g. 1, 7, 30)")
    per.add_argument("--all-history", action="store_true", help="Pull all history the browsers still hold")
    s.add_argument("--to", dest="end", help="End of review period with --from; a date alone includes that whole day")
    s.add_argument("--terms", help="Comma-separated terms to highlight (never used to filter), or @file")
    s.add_argument("--exclude-domains", help="Domains to withhold for privacy (health, legal counsel, EAP, union...), or @file")
    c = p.add_argument_group("case")
    c.add_argument("--case", required=True, help="Case / matter ID")
    c.add_argument("--examiner", required=True, help="Name of the person running the collection")
    c.add_argument("--authorization", required=True, help="Who authorized it, e.g. 'J. Doe, HR Director, email 2026-11-18'")
    c.add_argument("--subject", default="", help="Employee under review, as it should appear in the report")
    c.add_argument("--purpose", default="", help="Neutral statement of what is being reviewed")
    p.add_argument("--out", default="HistScope Cases", help="Folder for case output (default: .\\HistScope Cases)")
    args = p.parse_args(argv)

    if args.all_history:
        start, end = UNIX_EPOCH, now_utc() + dt.timedelta(minutes=1)
        args.period_label = "All history held by the browsers"
    elif args.days:
        end = now_utc() + dt.timedelta(minutes=1)
        start = end - dt.timedelta(days=args.days, minutes=1)
        args.period_label = f"Last {args.days:g} day(s)"
    else:
        start = parse_when(args.start)
        end = parse_when(args.end, end=True) if args.end else now_utc() + dt.timedelta(minutes=1)
        args.period_label = ""
    if end <= start:
        raise SystemExit("The review period end must be after its start.")
    terms, exclude = split_list(args.terms), split_list(args.exclude_domains)

    case = Case(args.out, args.case)
    case.log(f"START HistScope {VERSION} case={args.case} examiner={args.examiner} operator={getpass.getuser()} "
             f"workstation={socket.gethostname()}")
    case.log(f"AUTHORIZATION {args.authorization}")
    case.log(f"SCOPE {iso(start)}Z to {iso(end)}Z users={'ALL' if args.all_users else args.user} "
             f"terms={terms} exclusions={len(exclude)} rule(s)")
    visits, downloads, sources, target, accounts = collect(args, case, start, end)
    visits, downloads, excluded = apply_scope(visits, downloads, terms, exclude)
    case.log(f"IN SCOPE {len(visits)} visits, {len(downloads)} downloads; {excluded} withheld by exclusion rules")

    write_csv_json(case, visits, downloads)
    (case.dir / "evidence_manifest.json").write_text(json.dumps(case.manifest, indent=1), encoding="utf-8")
    meta = dict(target=target, accounts=accounts, start=start, end=end, terms=terms, exclude=exclude,
                collected=now_utc(), operator=getpass.getuser(), workstation=socket.gethostname())
    report = build_report(case, args, meta, visits, downloads, sources, excluded)
    with open(case.dir / "report_hashes.txt", "w", encoding="utf-8") as f:
        for name in (report.name, "visits.csv", "downloads.csv", "records.json", "evidence_manifest.json"):
            h = sha256_file(case.dir / name)
            f.write(f"{h}  {name}\n")
            case.log(f"OUTPUT {name} sha256={h}")
    case.log("COMPLETE")
    print(f"\nReport: {report}")
    return report


if __name__ == "__main__":
    main()
