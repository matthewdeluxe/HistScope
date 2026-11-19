# HistScope

Browser history collection and **impartial** reporting for authorized workplace investigations.

Type a workstation name (e.g. `TJONES`), pick how much history to pull, and HistScope copies each browser's
history database over the admin share, hashes it, and produces a self-contained HTML report written for HR and
legal reviewers, plus CSV/JSON exports and a chain-of-custody audit log.

![icon](HistScope.App/Assets/histscope-256.png)

## What it reads

| Family | Browsers | Data |
|---|---|---|
| Chromium | Chrome, Edge, Brave, Vivaldi, Opera, Opera GX, Yandex, Chromium | Visits, navigation type, sync origin, downloads, profile name, signed-in account |
| Gecko | Firefox, LibreWolf, Waterfox | Visits, navigation type, downloads |

All profiles of each browser are found (`Default`, `Profile 1`, ...), including data still in SQLite
write-ahead logs that a plain file copy of the main database would miss.

## Beyond BrowsingHistoryView

| Area | What HistScope adds |
|---|---|
| **Evidence handling** | Stream-copies each database while hashing (SHA-256), re-hashes the copy to verify it, and re-hashes the source to flag files that changed during collection (browser open). Evidence copies are stored read-only. Parsing runs on throwaway working copies only. |
| **Audit trail** | `audit_log.txt` records every step with a UTC timestamp: who ran it, from which workstation, under what authorization, and the hashes. `report_hashes.txt` lets anyone confirm later that the report and exports haven't been altered. |
| **Authorization gate** | The employee under review, the examiner and "authorized by" are required, and the examiner must confirm the scope before the Start button turns on. Each collection gets a reference number (e.g. `HS-20261119-081502`) automatically. All of these appear in the report. |
| **Data minimization** | Collection is limited to selected profiles and a time window. Optional privacy exclusions (health portals, legal counsel, EAP, union, banking) withhold matching records and report only how many were withheld. |
| **Context, not accusations** | Each visit is classified from the browser's own codes as *User action* (typed, bookmark, form), *Undetermined* (links, reloads), *Redirect* or *Automatic* (embedded frames, start-up), so a pop-up or ad redirect isn't mistaken for deliberate browsing. |
| **Synced-device detection** | Chromium visits that were synced from another device (e.g. the employee's personal phone) are labelled. They did not happen on the examined computer. |
| **Attribution** | Each record shows the Windows account, browser profile name and signed-in browser account. |
| **Scope terms** | Terms are highlighted, never used to filter, so reviewers always see the surrounding activity. |
| **Reviewer-safe report** | URLs are plain text, not links, so nobody revisits a site by accident. The report includes a "How to read this report" section, method, limitations, a per-day activity table, a domain summary, an evidence manifest, and signature lines. It prints cleanly. |
| **Offline images** | Can point at the `Users` folder of a mounted forensic image instead of a live machine. |

## Requirements

- **Admin workstation:** Windows 10 1809+ / Windows 11 (x64 or ARM64). Nothing else to install: the app and the
  command-line tool are self-contained, with .NET, the Windows App SDK and SQLite all bundled.
- **Remote targets:** local admin rights on the target, the `C$` admin share, and File and Printer Sharing allowed through its firewall. Nothing gets installed on the target.
- **Local collection of other users' profiles:** run as administrator.

## Using the app

1. Leave **Network computer** selected, type the computer name, and press Enter (or click *Connect and list user profiles*).
2. Select the profile(s) covered by the authorization. A lone profile is selected for you.
3. Choose **History to pull**: last 24 hours, 7/30/90 days, 12 months, all available history, or a custom range.
4. Fill in the review details (employee, examiner, who authorized it), check the authorization box, and click
   **Start collection**.
5. When it finishes, the app shows the collection's reference number. Use **Open report** or **Open case folder**.

Output goes to `Documents\HistScope Cases\<employee>\collection-<timestamp>\`, so repeat reviews of the same person
stay together:

```
HistScope_Report_<reference>.html   self-contained report (search, filter, sort, print)
visits.csv / downloads.csv     exports for Excel
records.json                   machine-readable export
evidence\                      read-only copies of the source databases
evidence_manifest.json         source paths, sizes, timestamps, SHA-256
audit_log.txt                  timestamped chain-of-custody log
report_hashes.txt              SHA-256 of every output file
```

## Command line

`histscope.exe` uses the same engine as the app and produces identical case folders. Run it with no arguments for
guided prompts, or script it:

```bash
histscope.exe --computer TJONES --user tjones --days 30 --subject "Tom Jones" --examiner "M. Schmitz" --authorization "J. Doe, HR Director, email 2026-11-18"
```

| Option | Meaning |
|---|---|
| `--computer NAME` / `--root PATH` | Remote computer (via `\\NAME\C$\Users`) or a Users folder on a mounted image. Omit both for this computer. |
| `--user a,b` / `--all-users` | Profiles to examine |
| `--days N` / `--all-history` / `--from DATE [--to DATE]` | Amount of history |
| `--terms a,b` | Terms to highlight |
| `--exclude-domains a,b` or `@file.txt` | Domains to withhold for privacy |
| `--subject`, `--examiner`, `--authorization` | Required review details |
| `--case REF` | Optional reference (e.g. an HR ticket) instead of the automatic one; also groups output under that name |
| `--purpose`, `--out` | Neutral purpose statement and output folder |

## Project layout

| Folder | What it is |
|---|---|
| `HistScope.Core` | The engine: browser discovery, evidence acquisition and hashing, Chromium/Gecko parsers, scoping, CSV/JSON export, HTML report (`ReportTemplate.html`) |
| `HistScope.App` | WinUI 3 app. Calls the engine in-process on a background thread and streams its audit log into the window |
| `HistScope.Cli` | `histscope.exe` command line |
| `tests` | Test-data generator |

## Building

Needs the .NET 9 SDK.

```bash
pwsh -File build.ps1
```

This produces:

- `dist\HistScope\`: the app (a self-contained folder, about 230 MB). Copy the whole folder and run `HistScope.exe`.
- `dist\histscope-cli\histscope.exe`: the command line as one self-contained file, about 36 MB.

Use `-Platform ARM64` for ARM devices. To regenerate the icon: `pwsh -File HistScope.App/Assets/make-icon.ps1`.

## Testing

`tests/make_fixture.py` builds fake Chrome, Edge and Firefox profiles (including a synced visit, redirects, a
download, and Firefox data left in the WAL) so you can test without touching real browsing data. It's a
development helper only. Neither the app nor the CLI needs Python.

```bash
python tests/make_fixture.py test-data/Users 30
```

While that keeps the Firefox database open for 30 seconds, run in another terminal:

```bash
dist\histscope-cli\histscope.exe --root test-data/Users --user jdoe --all-history --subject "Test Subject" --examiner Test --authorization Test --out test-data/cases
```

In the app, choose **Disk image / folder** and point it at `test-data\Users`.

Version 2.0 replaced the original Python engine (in git history at the first commit) with the C# one. On the test
data, both produce byte-identical CSV exports and identical evidence hashes, report data and audit trails.

## Limitations

These are also stated in every report:

- Private/InPrivate/Incognito browsing, cleared history, and other devices aren't captured.
- A record shows what the browser stored, not who was at the keyboard or why a page loaded.
- Firefox doesn't record whether a visit came from Sync.
- Chromium visit durations include time a tab sat in the background.
- Times come from the target's clock and are shown in the examiner's time zone.

Use only under your organization's acceptable-use policy and with documented authorization. Check monitoring and
privacy obligations with legal counsel for each jurisdiction where you have employees.
