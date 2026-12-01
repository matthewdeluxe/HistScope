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
| **Workstation state** | Reads the target's Windows Security and System event logs (sign-in, sign-out, lock, unlock, screen saver, sleep, start-up) and records what the workstation was doing when each page loaded. A page recorded while the workstation was locked, asleep or signed out is very unlikely to be a deliberate visit. |
| **How pages were reached** | Follows the browser's own link between visits, so each record shows how the page was reached: typed, bookmark, a search typed in the address bar, a link from a named page or search, a new tab, a link opened from another application (e.g. Outlook), or a redirect. |
| **Evidence strength** | Every visit is rated **strong**, **moderate** or **weak** by fixed, published rules, with the reason printed beside it. |
| **Automatic activity** | Flags start-up pages, restored tabs and pages that reload at a regular interval (dashboards, webmail), and lists extensions with access to every site. |
| **Coverage and gaps** | Shows how far back each browser's history reaches, when browsing data was last cleared, days the account was signed in but no browsing was recorded, and sites seen in network logs but missing from the history. |
| **Clock and tool checks** | Compares the target's clock with the examiner's at collection, notes system-time changes, and records the SHA-256 of HistScope itself. |
| **Downloads** | Checks whether each downloaded file is still on the target and records its size, SHA-256 and Windows download mark (where it came from), without copying the file. |

## Requirements

- **Admin workstation:** Windows 10 1809+ / Windows 11 (x64 or ARM64). Nothing else to install: the app and the
  command-line tool are self-contained, with .NET, the Windows App SDK and SQLite all bundled.
- **Remote targets:** local admin rights on the target, the `C$` admin share, and File and Printer Sharing allowed through its firewall. Nothing gets installed on the target.
  To read its event logs, HistScope copies `Security.evtx` and `System.evtx` over the share; if Windows has them locked it queries them
  through the Remote Event Log Management service instead (allow it through the target's firewall) and saves what it read as evidence.
- **Lock and unlock times** are only logged when *Audit Other Logon/Logoff Events* is enabled on the target (Group Policy:
  Advanced Audit Policy > Logon/Logoff). Sign-in, sign-out, sleep and start-up are logged by default.
- **Local collection of other users' profiles:** run as administrator.

## Using the app

1. Leave **Network computer** selected, type the computer name, and press Enter (or click *Connect and list user profiles*).
2. Select the profile(s) covered by the authorization. A lone profile is selected for you.
3. Choose **History to pull**: last 24 hours, 7/30/90 days, 12 months, all available history, or a custom range.
4. Fill in the review details (employee, examiner, who authorized it), check the authorization box, and click
   **Start collection**.
5. When it finishes, the app shows the collection's reference number. Click **Review and create report**, or use
   **Open report** / **Open case folder**. To come back to a collection later, use **Review an earlier collection…**.

Output goes to `Documents\HistScope Cases\<employee>\collection-<timestamp>\`, so repeat reviews of the same person
stay together:

```
HistScope_Report_<reference>.html   records report: every record (search, filter, sort, print)
HistScope_Summary_<reference>.pdf   management summary report (created from the review window)
visits.csv / downloads.csv          exports for Excel (with arrived-via, workstation state and rating)
records.json, case.json             machine-readable records and collection details
observations.json                   the examiner's observations, redactions and imported network logs
analysis\                           searches, sessions, domains, per-visit categories, estimated time, automatic activity
imports\network\                    web filter / proxy logs imported during review (read-only, hashed)
evidence\                           read-only copies of the history databases, browser settings, extension
                                    manifests and Windows event logs
evidence_manifest.json              source paths, sizes, timestamps, SHA-256
audit_log.txt                       timestamped chain-of-custody log (collection, observations, reports)
report_hashes.txt, summary_hashes.txt   SHA-256 of every output file
```

## Review and summary report

The review window lists every visit with its evidence rating, and filters for direct user actions, search result pages,
scope-term matches, cited records, outside working hours, strong or weak evidence, visits while the workstation was
locked/asleep/signed out, automatic activity and redacted records. Selecting a record shows how the page was reached,
the workstation state and the reason for its rating.

- **Add observation**: write what the selected records show, and optionally the other explanations you considered. Each
  observation is saved immediately and recorded in the audit log.
- **Redact**: hide selected records' addresses and titles from the summary report (for example health information outside
  the review), with a reason. Times, counts and ratings stay; the evidence and the records report are not changed.
- **Import network log**: add a web filter or proxy log (CSV, TSV or W3C) so the history can be checked against records
  kept by a separate system. The file is copied into the collection and hashed.
- **Import category list** (analysis settings): a CSV of `domain,category` pairs, e.g. exported from your web filter.

**Create PDF report** produces a paginated, management-ready PDF, marked CONFIDENTIAL on every page:

1. Executive summary: calculated statements only, plus your optional summary, labelled as yours
2. How to read the ratings: the evidence-strength scale and workstation states
3. Scope and methodology: authorization, evidence and integrity, event logs, clock check, tool hash, redactions, network logs, limitations
4. Activity analysis: visits per day by evidence strength, a weekday × hour heatmap, working hours, workstation state, estimated active time (a range, with its method)
5. Activity by site category, with strong-evidence counts and estimated time; unknown sites are *Uncategorized*, never guessed
6. Most visited websites, with the browser's own site-engagement score
7. Searches, marking those confirmed as typed into the address bar
8. How pages were reached, and the pages most often followed from
9. Automatic and repeating activity, start-up settings and extensions
10. Coverage and gaps: history range per profile, when it was last cleared, days signed in with no history, sign-in time
11. Corroboration with network records (when a log was imported)
12. Media playback from the browser's media history
13. Notable activity: busiest days, largest sessions, company/HR systems, scope-term matches, downloads (still on disk? download mark)
14. Examiner's observations, each with its cited records, their ratings and workstation state, and the other explanations considered
15–17. Recommendations, conclusion and signature block (prepared by, reviewed by, HR approval)

HistScope calculates every figure and rating itself, by fixed rules that are printed in the report. The only narrative a
person writes is your summary, your observations and the explanations you considered.

### Evidence strength

| Rating | When |
|---|---|
| Strong | The browser recorded a direct action (typed address, bookmark, search, form) and nothing recorded points the other way. |
| Moderate | A link, reload or page opened from another application: consistent with a click, but pages also open these ways on their own. |
| Weak | Redirects, automatic or repeating loads, visits synced from another device, and anything recorded while the workstation was locked, asleep or signed out. |

The estimated active time counts each strong or moderate visit until the next one, capped at 1 minute (low) and 10
minutes (high), and stops at a lock, sleep or sign-out. It is shown as a range and is not a measurement.
No data leaves the machine: the PDF is printed by Microsoft Edge (built into Windows) running headless with a
throwaway profile. If your organization blocks headless Edge, the print-ready HTML is still saved and can be printed
to PDF from any browser.

**Analysis settings** (working hours and days, session gap, company domains, HR system domains) are in the review
window and are saved per examiner in `%APPDATA%\HistScope\analysis.json`. Set your company domains once, so access to
your own systems is identified. The built-in site categories are in
[`HistScope.Core/categories.json`](HistScope.Core/categories.json).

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
| `--pdf` | Also create the summary PDF right after collecting |
| `--event-logs a,b` | Event logs exported from the target (`.evtx`, or XML from `wevtutil qe Security /f:xml`), for when its logs can't be read directly |
| `--no-event-logs`, `--no-download-check` | Skip reading event logs, or checking downloaded files on the target |

To create or refresh the summary report for an existing collection, including observations made in the app:

```bash
histscope.exe summarize "Documents\HistScope Cases\Tom Jones\collection-20261119-083327" --company-domains contoso.com
```

Analysis options (`--work-hours 08:00-17:00`, `--workdays Mon-Fri`, `--company-domains`, `--hr-domains`,
`--category-list file.csv`, `--session-gap 30`) default to the saved settings. Add `--save-settings` to make them the
new defaults, or `--no-pdf` to create only the HTML version. `summarize` also accepts:

- `--network-log proxy.csv [--network-user tjones] [--network-log-local]` to import a web filter / proxy log (times are
  taken as UTC unless `--network-log-local` is given)
- `--redact V000012,V000040 --reason "Health information outside the review"` to redact records from the summary

## Project layout

| Folder | What it is |
|---|---|
| `HistScope.Core` | The engine: browser discovery, evidence acquisition and hashing, Chromium/Gecko parsers, scoping, CSV/JSON export, records report (`ReportTemplate.html`), analysis (`Analysis.cs`, `categories.json`), summary report and PDF (`SummaryReport.cs`, `PdfRenderer.cs`) |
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

For the summary report, `tests/make_rich_fixture.py` builds a month of fictional activity for a user `tjones`
(company systems on contoso.com, typed searches and the results followed from them, job sites, shopping, ad redirects,
an auto-refreshing dashboard left open through a locked lunch break, start-up pages, an extension, media history,
evenings and weekends, phone-synced visits, downloads with a Windows download mark). It also writes `events.xml`
(sign-in and lock events) and `proxy.csv` (a proxy log for two users):

```bash
python tests/make_rich_fixture.py test-data/rich/Users
```

```bash
dist\histscope-cli\histscope.exe --root test-data/rich/Users --user tjones --all-history --subject "Tom Jones" --examiner Test --authorization Test --event-logs test-data/rich/events.xml --out test-data/cases
```

Then, with the collection folder that command printed:

```bash
dist\histscope-cli\histscope.exe summarize "<collection folder>" --company-domains contoso.com --network-log test-data/rich/proxy.csv --network-user tjones
```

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
- A record shows what the browser stored, not who was at the keyboard or why a page loaded. Workstation state narrows
  who could have been at the keyboard; it doesn't identify them.
- Event logs can be overwritten when full, and lock events exist only if that auditing is enabled.
- Firefox doesn't record whether a visit came from Sync.
- Chromium visit durations include time a tab sat in the background.
- Times come from the target's clock and are shown in the examiner's time zone.

Use only under your organization's acceptable-use policy and with documented authorization. Check monitoring and
privacy obligations with legal counsel for each jurisdiction where you have employees.
