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
5. When it finishes, the app shows the collection's reference number. Click **Review and create report**, or use
   **Open report** / **Open case folder**. To come back to a collection later, use **Review an earlier collection…**.

Output goes to `Documents\HistScope Cases\<employee>\collection-<timestamp>\`, so repeat reviews of the same person
stay together:

```
HistScope_Report_<reference>.html   records report: every record (search, filter, sort, print)
HistScope_Summary_<reference>.pdf   management summary report (created from the review window)
visits.csv / downloads.csv          exports for Excel
records.json, case.json             machine-readable records and collection details
observations.json                   the examiner's observations and report notes
analysis\                           searches, sessions, domains and per-visit categories as CSV
evidence\                           read-only copies of the source databases
evidence_manifest.json              source paths, sizes, timestamps, SHA-256
audit_log.txt                       timestamped chain-of-custody log (collection, observations, reports)
report_hashes.txt, summary_hashes.txt   SHA-256 of every output file
```

## Review and summary report

The review window lists every visit with filters (direct user actions, search result pages, scope-term matches,
outside working hours, cited records). Select one or more records and choose **Add observation** to write what they
show. Each observation is saved immediately and recorded in the audit log. **Create PDF report** produces a
paginated, management-ready PDF, marked CONFIDENTIAL on every page:

1. Cover: employee, reference, report date, period, prepared by, authorized by
2. Executive summary: calculated statements only, plus your optional summary, labelled as yours
3. Scope and methodology: authorization, evidence source and integrity, profiles examined, settings, limitations
4. Activity analysis: visits per day, a weekday × hour heatmap, working hours versus outside working hours
5. Activity by site category: built-in category list plus your company and HR domains; unknown sites are *Uncategorized*, never guessed
6. Most visited websites with percentages
7. Searches recovered from Google, Bing, DuckDuckGo, Yahoo, YouTube, Amazon, Indeed, LinkedIn Jobs and others
8. Notable activity, chosen by fixed rules: busiest days, largest browsing sessions, company/HR systems, scope-term matches, downloads
9. Examiner's observations, each with its cited records reproduced as stored
10. Recommendations, conclusion and signature block (prepared by, reviewed by, HR approval)

HistScope calculates every figure itself. The only narrative a person writes is your summary and your observations.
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

To create or refresh the summary report for an existing collection, including observations made in the app:

```bash
histscope.exe summarize "Documents\HistScope Cases\Tom Jones\collection-20261119-083327" --company-domains contoso.com
```

Analysis options (`--work-hours 08:00-17:00`, `--workdays Mon-Fri`, `--company-domains`, `--hr-domains`,
`--session-gap 30`) default to the saved settings. Add `--save-settings` to make them the new defaults, or
`--no-pdf` to create only the HTML version.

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
(company systems on contoso.com, searches, job sites, shopping, ad redirects, evenings and weekends, phone-synced
visits, downloads):

```bash
python tests/make_rich_fixture.py test-data/rich/Users
```

```bash
dist\histscope-cli\histscope.exe --root test-data/rich/Users --user tjones --all-history --subject "Tom Jones" --examiner Test --authorization Test --company-domains contoso.com --out test-data/cases --pdf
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
- A record shows what the browser stored, not who was at the keyboard or why a page loaded.
- Firefox doesn't record whether a visit came from Sync.
- Chromium visit durations include time a tab sat in the background.
- Times come from the target's clock and are shown in the examiner's time zone.

Use only under your organization's acceptable-use policy and with documented authorization. Check monitoring and
privacy obligations with legal counsel for each jurisdiction where you have employees.
