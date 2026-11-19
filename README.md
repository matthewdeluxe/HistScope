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
| **Authorization gate** | Case ID, examiner and "authorized by" are required, and the examiner must confirm the scope before the Start button turns on. All of these appear in the report. |
| **Data minimization** | Collection is limited to selected profiles and a time window. Optional privacy exclusions (health portals, legal counsel, EAP, union, banking) withhold matching records and report only how many were withheld. |
| **Context, not accusations** | Each visit is classified from the browser's own codes as *User action* (typed, bookmark, form), *Undetermined* (links, reloads), *Redirect* or *Automatic* (embedded frames, start-up), so a pop-up or ad redirect isn't mistaken for deliberate browsing. |
| **Synced-device detection** | Chromium visits that were synced from another device (e.g. the employee's personal phone) are labelled. They did not happen on the examined computer. |
| **Attribution** | Each record shows the Windows account, browser profile name and signed-in browser account. |
| **Scope terms** | Terms are highlighted, never used to filter, so reviewers always see the surrounding activity. |
| **Reviewer-safe report** | URLs are plain text, not links, so nobody revisits a site by accident. The report includes a "How to read this report" section, method, limitations, a per-day activity table, a domain summary, an evidence manifest, and signature lines. It prints cleanly. |
| **Offline images** | Can point at the `Users` folder of a mounted forensic image instead of a live machine. |

## Requirements

- **Admin workstation:** Windows 10 1809+ / Windows 11 x64, **Python 3.9+** (standard library only). The app finds it through the `py` launcher or `python` on PATH.
- **Remote targets:** local admin rights on the target, the `C$` admin share, and File and Printer Sharing allowed through its firewall. Nothing gets installed on the target.
- **Local collection of other users' profiles:** run as administrator.

## Using the app

1. Leave **Network computer** selected, type the computer name, and press Enter (or click *Connect and list user profiles*).
2. Select the profile(s) covered by the authorization. A lone profile is selected for you.
3. Choose **History to pull**: last 24 hours, 7/30/90 days, 12 months, all available history, or a custom range.
4. Fill in the case details, check the authorization box, and click **Start collection**.
5. When it finishes, use **Open report** or **Open case folder**.

Output goes to `Documents\HistScope Cases\<case>\collection-<timestamp>\`:

```
HistScope_Report_<case>.html   self-contained report (search, filter, sort, print)
visits.csv / downloads.csv     exports for Excel
records.json                   machine-readable export
evidence\                      read-only copies of the source databases
evidence_manifest.json         source paths, sizes, timestamps, SHA-256
audit_log.txt                  timestamped chain-of-custody log
report_hashes.txt              SHA-256 of every output file
```

## Command line

The engine (`histscope.py`) runs on its own too. Run it with no arguments for guided prompts.

```bash
python histscope.py --computer TJONES --user tjones --days 30 --case HR-2026-014 --examiner "M. Schmitz" --authorization "J. Doe, HR Director, ticket 5521"
```

| Option | Meaning |
|---|---|
| `--computer NAME` / `--root PATH` | Remote computer (via `\\NAME\C$\Users`) or a Users folder on a mounted image. Omit both for this computer. |
| `--user a,b` / `--all-users` | Profiles to examine |
| `--days N` / `--all-history` / `--from DATE [--to DATE]` | Amount of history |
| `--terms a,b` | Terms to highlight |
| `--exclude-domains a,b` or `@file.txt` | Domains to withhold for privacy |
| `--subject`, `--purpose`, `--out` | Report details and output folder |

## Building

```bash
pwsh -File build.ps1
```

This publishes a self-contained build (about 224 MB, no .NET or Windows App SDK install needed) to `dist\HistScope\`.
Copy that folder to the admin workstation and run `HistScope.exe`. Needs the .NET 9 SDK.

To regenerate the icon: `pwsh -File HistScope.App/Assets/make-icon.ps1`.

## Testing

`tests/make_fixture.py` builds fake Chrome, Edge and Firefox profiles (including a synced visit, redirects, a
download, and Firefox data left in the WAL) so you can test without touching real browsing data:

```bash
python tests/make_fixture.py test-data/Users 30
```

While that keeps the Firefox database open for 30 seconds, run in another terminal:

```bash
python histscope.py --root test-data/Users --user jdoe --all-history --case TEST --examiner Test --authorization Test --out test-data/cases
```

## Limitations

These are also stated in every report:

- Private/InPrivate/Incognito browsing, cleared history, and other devices aren't captured.
- A record shows what the browser stored, not who was at the keyboard or why a page loaded.
- Firefox doesn't record whether a visit came from Sync.
- Chromium visit durations include time a tab sat in the background.
- Times come from the target's clock and are shown in the examiner's time zone.

Use only under your organization's acceptable-use policy and with documented authorization. Check monitoring and
privacy obligations with legal counsel for each jurisdiction where you have employees.
