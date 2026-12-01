using System.Diagnostics;
using System.Globalization;
using HistScope.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace HistScope;

/// <summary>One visit in the review list.</summary>
public sealed class RecordRow(VisitRecord v, bool cited, bool redacted)
{
    private static readonly SolidColorBrush StrongBg = new(Windows.UI.Color.FromArgb(255, 0x18, 0x4f, 0x95));
    private static readonly SolidColorBrush ModerateBg = new(Windows.UI.Color.FromArgb(255, 0xd6, 0xe6, 0xfa));
    private static readonly SolidColorBrush Clear = new(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    private static readonly SolidColorBrush White = new(Windows.UI.Color.FromArgb(255, 255, 255, 255));
    private static readonly SolidColorBrush Navy = new(Windows.UI.Color.FromArgb(255, 0x10, 0x23, 0x3f));
    private static readonly SolidColorBrush Gray = new(Windows.UI.Color.FromArgb(255, 0x8a, 0x93, 0xa3));

    public VisitRecord Visit { get; } = v;
    public string Id => Visit.Id;
    public string Time => Visit.Local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string Domain => Visit.Domain;
    public string Title => Visit.Title.Length > 0 ? Visit.Title : "(no title)";
    public string Strength => Visit.Strength;
    public string Glyph => redacted ? "\uE72E" : "\uE7C1";
    public Visibility MarkVisibility => cited || redacted ? Visibility.Visible : Visibility.Collapsed;
    public Brush RatingBackground => Visit.Strength switch { Interpretation.Strong => StrongBg, Interpretation.Moderate => ModerateBg, _ => Clear };
    public Brush RatingForeground => Visit.Strength switch { Interpretation.Strong => White, Interpretation.Moderate => Navy, _ => Gray };
    public Thickness RatingBorder => Visit.Strength == Interpretation.Weak ? new Thickness(1) : new Thickness(0);
    public string Accessible => $"{Id}, {Time}, {Domain}, {Title}, {Strength} evidence{(cited ? ", cited in an observation" : "")}{(redacted ? ", redacted" : "")}";
}

/// <summary>One observation in the side panel.</summary>
public sealed class ObservationRow(int index, Observation o)
{
    public int Index { get; } = index;
    public string Heading => $"Observation {Index + 1}";
    public string Text => o.Text;
    public string Alternatives => "Other explanations considered: " + o.Alternatives;
    public Visibility AlternativesVisibility => o.Alternatives.Trim().Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string Cites => "Cites " + string.Join(", ", o.Records);
    public string EditLabel => $"Edit observation {Index + 1}";
    public string RemoveLabel => $"Remove observation {Index + 1}";
}

/// <summary>One redaction in the side panel.</summary>
public sealed class RedactionRow(int index, Redaction r)
{
    public int Index { get; } = index;
    public string Text => $"{string.Join(", ", r.Records)}: {r.Reason}";
    public string RemoveLabel => $"Remove redaction {Index + 1}";
}

public sealed partial class ReviewWindow : Window
{
    private static readonly string[] DayNames = ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"];
    private readonly LoadedCase _case;
    private readonly HashSet<string> _searchIds;
    private AnalysisSettings _settings;
    private string? _lastPdf;

    public ReviewWindow(LoadedCase c)
    {
        InitializeComponent();
        _case = c;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1480, 960));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "histscope.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        Title = $"HistScope review - {c.Info.Subject} - {c.Info.Reference}";

        HeaderTitle.Text = c.Info.Subject;
        var visits = c.Visits.Count;
        HeaderInfo.Text = $"Reference {c.Info.Reference}  ·  {visits:N0} visits, {c.Downloads.Count:N0} downloads  ·  " +
                          $"collected {DateTime.SpecifyKind(c.Info.CollectedUtc, DateTimeKind.Utc).ToLocalTime():yyyy-MM-dd HH:mm} by {c.Info.Examiner}";
        int N(string s) => c.Visits.Count(v => v.Strength == s);
        HeaderRatings.Text = c.IsFormat1
            ? "Collected with HistScope 2.2: ratings use the navigation type only (no workstation state or referring pages)."
            : $"Evidence: {N(Interpretation.Strong):N0} strong, {N(Interpretation.Moderate):N0} moderate, {N(Interpretation.Weak):N0} weak  ·  " +
              $"Workstation records: {c.Info.EventLogs.Status.ToLowerInvariant()}" +
              (c.Info.EventLogs.Status == "Read" ? $", {c.Visits.Count(v => Interpretation.IsAdverse(v.Presence)):N0} visits while locked, asleep or signed out" : "") +
              (c.Info.EventLogs.Note.Length > 0 ? $". {c.Info.EventLogs.Note}" : "");
        _searchIds = c.Visits.Where(v => SearchExtractor.Find(v.Domain, v.Url) is not null).Select(v => v.Id).ToHashSet();

        _settings = AnalysisSettings.Load();
        WorkStartBox.Text = _settings.WorkStart;
        WorkEndBox.Text = _settings.WorkEnd;
        foreach (var d in DayNames)
            DaysPanel.Children.Add(new ToggleButton
            {
                Content = d, IsChecked = _settings.WorkDays.Contains(d, StringComparer.OrdinalIgnoreCase), MinWidth = 44, Padding = new Thickness(6, 4, 6, 4),
            });
        GapBox.Value = _settings.SessionGapMinutes;
        CompanyBox.Text = string.Join(Environment.NewLine, _settings.CompanyDomains);
        HrBox.Text = string.Join(Environment.NewLine, _settings.HrDomains);
        if (_settings.CompanyDomains.Count == 0) SettingsExpander.IsExpanded = true;
        ShowCategories();

        SummaryBox.Text = c.Notes.ExaminerSummary;
        DepartmentBox.Text = c.Notes.ExaminerDepartment;
        ReviewedByBox.Text = c.Notes.ReviewedBy;

        FilterBox.SelectedIndex = 0;
        RefreshObservations();
        RefreshSidePanels();
        Closed += (_, _) => SaveNotesQuietly();
    }

    // ------------------------------------------------------------ records
    private void Filter_Changed(object sender, object e) => ApplyFilter();

    private void ApplyFilter()
    {
        var q = SearchBox.Text.Trim();
        var cited = _case.Notes.Observations.SelectMany(o => o.Records).ToHashSet();
        var redacted = _case.Notes.RedactedIds();
        AnalysisSettings? hours = null;
        if (FilterBox.SelectedIndex == 5)
        {
            hours = ReadSettings(out var err);
            if (hours is null) { ShowStatus(InfoBarSeverity.Warning, "Check analysis settings", err); hours = _settings; }
        }
        IEnumerable<VisitRecord> rows = FilterBox.SelectedIndex switch
        {
            1 => _case.Visits.Where(v => v.Init == "User action"),
            2 => _case.Visits.Where(v => _searchIds.Contains(v.Id)),
            3 => _case.Visits.Where(v => v.Match.Count > 0),
            4 => _case.Visits.Where(v => cited.Contains(v.Id)),
            5 => _case.Visits.Where(v => !hours!.IsWorkingTime(v.Local)),
            6 => _case.Visits.Where(v => v.Strength == Interpretation.Strong),
            7 => _case.Visits.Where(v => v.Strength == Interpretation.Weak),
            8 => _case.Visits.Where(v => Interpretation.IsAdverse(v.Presence)),
            9 => _case.Visits.Where(v => v.Automation.Length > 0),
            10 => _case.Visits.Where(v => redacted.ContainsKey(v.Id)),
            _ => _case.Visits,
        };
        if (q.Length > 0)
            rows = rows.Where(v => v.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || v.Url.Contains(q, StringComparison.OrdinalIgnoreCase)
                                   || v.Domain.Contains(q, StringComparison.OrdinalIgnoreCase));
        var list = rows.Select(v => new RecordRow(v, cited.Contains(v.Id), redacted.ContainsKey(v.Id))).ToList();
        RecordsList.ItemsSource = list;
        CountText.Text = $"{list.Count:N0} of {_case.Visits.Count:N0} visits shown. Ctrl+click or Shift+click to select several.";
        DetailText.Text = "";
    }

    private void Records_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var sel = RecordsList.SelectedItems.Cast<RecordRow>().ToList();
        AddObservationButton.IsEnabled = sel.Count > 0;
        RedactButton.IsEnabled = sel.Count > 0;
        if (sel.Count == 1)
        {
            var v = sel[0].Visit;
            var lines = new List<string>
            {
                $"{v.Id}  ·  {v.LocalText}  (UTC {v.Utc:HH:mm:ss})  ·  {v.Browser} / {v.Profile}",
                $"{v.Strength} evidence: {v.StrengthReason}",
            };
            if (!_case.IsFormat1)
                lines.Add($"Arrived via: {(v.ArrivedVia.Length > 0 ? v.ArrivedVia : "-")}{(v.FromId.Length > 0 ? $" ({v.FromId})" : "")}  ·  Workstation: {v.Presence}" +
                          (v.Automation.Length > 0 ? $"  ·  {v.Automation}" : ""));
            lines.Add($"{v.Nav} ({v.Init})  ·  {v.Origin}");
            lines.Add(v.Url);
            DetailText.Text = string.Join("\n", lines);
        }
        else
        {
            var weak = sel.Count(r => r.Visit.Strength == Interpretation.Weak);
            DetailText.Text = sel.Count > 1 ? $"{sel.Count} records selected{(weak > 0 ? $" ({weak} rated weak)" : "")}" : "";
        }
    }

    // ------------------------------------------------------------ observations
    private async void AddObservation_Click(object sender, RoutedEventArgs e)
    {
        var ids = RecordsList.SelectedItems.Cast<RecordRow>().Select(r => r.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return;
        var result = await EditText("Add observation", ids, "", "");
        if (result is not { } r) return;
        _case.Notes.Observations.Add(new Observation { Text = r.Text, Alternatives = r.Alternatives, Records = ids, AddedUtc = DateTime.UtcNow });
        Persist($"OBSERVATION {_case.Notes.Observations.Count} added, citing {string.Join(", ", ids)}");
    }

    private async void EditObservation_Click(object sender, RoutedEventArgs e)
    {
        var i = (int)((FrameworkElement)sender).Tag;
        var o = _case.Notes.Observations[i];
        var result = await EditText($"Edit observation {i + 1}", o.Records, o.Text, o.Alternatives);
        if (result is not { } r || (r.Text == o.Text && r.Alternatives == o.Alternatives)) return;
        o.Text = r.Text;
        o.Alternatives = r.Alternatives;
        Persist($"OBSERVATION {i + 1} edited");
    }

    private async void RemoveObservation_Click(object sender, RoutedEventArgs e)
    {
        var i = (int)((FrameworkElement)sender).Tag;
        var dlg = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = $"Remove observation {i + 1}?",
            Content = "It will be removed from this review and from future reports. The removal is recorded in the audit log.",
            PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        _case.Notes.Observations.RemoveAt(i);
        Persist($"OBSERVATION {i + 1} removed; later observations renumbered");
    }

    private async Task<(string Text, string Alternatives)?> EditText(string title, List<string> ids, string initial, string alternatives)
    {
        var box = new TextBox
        {
            Text = initial, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120, MaxHeight = 280, Header = "What the records show",
            PlaceholderText = "e.g. 'On 12 October between 13:31 and 13:45 the Chrome profile recorded three searches typed for senior account manager jobs, then a visit to an Indeed job listing reached from those results.'",
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Observation text");
        var alt = new TextBox
        {
            Text = alternatives, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 200, Header = "Other explanations considered (optional)",
            PlaceholderText = "e.g. 'The visits could have been opened by someone else while the workstation was unlocked; the cited records are rated strong and the workstation was signed in and unlocked.'",
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(alt, "Other explanations considered");
        var cited = ids.Select(id => _case.Visits.FirstOrDefault(v => v.Id == id)).OfType<VisitRecord>().ToList();
        var weak = cited.Count(v => v.Strength == Interpretation.Weak);
        var panel = new StackPanel { Spacing = 8, MinWidth = 560 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Cites {string.Join(", ", ids)}. Describe what the records show, not why. The cited records are reproduced under the observation in the report, with their ratings." +
                   (weak > 0 ? $" {weak} of them {(weak == 1 ? "is" : "are")} rated weak: say how you allowed for that." : ""),
            TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["Hint"],
        });
        panel.Children.Add(box);
        panel.Children.Add(alt);
        var dlg = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = title, Content = panel, PrimaryButtonText = "Save", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.TextChanged += (_, _) => dlg.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        dlg.IsPrimaryButtonEnabled = initial.Trim().Length > 0;
        return await dlg.ShowAsync() == ContentDialogResult.Primary ? (box.Text.Trim(), alt.Text.Trim()) : null;
    }

    // ------------------------------------------------------------ redactions
    private async void Redact_Click(object sender, RoutedEventArgs e)
    {
        var ids = RecordsList.SelectedItems.Cast<RecordRow>().Select(r => r.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return;
        var reason = new TextBox { Header = "Reason", PlaceholderText = "e.g. Health information outside the scope of the review" };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(reason, "Redaction reason");
        var panel = new StackPanel { Spacing = 8, MinWidth = 480 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Redact {string.Join(", ", ids)} from the summary report. Their address and title are replaced with the reason; times, counts and ratings stay. " +
                   "The evidence and the records report are not changed, and the redaction is recorded in the audit log.",
            TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["Hint"],
        });
        panel.Children.Add(reason);
        var dlg = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = ids.Count == 1 ? "Redact record" : $"Redact {ids.Count} records", Content = panel,
            PrimaryButtonText = "Redact", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = false,
        };
        reason.TextChanged += (_, _) => dlg.IsPrimaryButtonEnabled = reason.Text.Trim().Length > 0;
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        _case.Notes.Redactions.Add(new Redaction { Records = ids, Reason = reason.Text.Trim(), AddedUtc = DateTime.UtcNow });
        Persist($"REDACTION added for {string.Join(", ", ids)}: {reason.Text.Trim()}");
        RefreshSidePanels();
    }

    private void RemoveRedaction_Click(object sender, RoutedEventArgs e)
    {
        var i = (int)((FrameworkElement)sender).Tag;
        var r = _case.Notes.Redactions[i];
        _case.Notes.Redactions.RemoveAt(i);
        Persist($"REDACTION removed for {string.Join(", ", r.Records)}");
        RefreshSidePanels();
    }

    // ------------------------------------------------------------ network logs and categories
    private async void ImportNetwork_Click(object sender, RoutedEventArgs e)
    {
        var path = new TextBox { Header = "Log file", PlaceholderText = @"e.g. C:\Exports\proxy-october.csv", MinWidth = 360 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(path, "Network log file");
        var browse = new Button { Content = "Browse…", VerticalAlignment = VerticalAlignment.Bottom };
        browse.Click += async (_, _) => { if (await PickFile(".csv", ".tsv", ".txt", ".log") is { } f) path.Text = f; };
        var utc = new CheckBox { Content = "Times in the log are UTC (clear if they are in local time)", IsChecked = true };
        var user = new TextBox
        {
            Header = "Only rows whose user contains (optional)", Text = _case.Info.Accounts.FirstOrDefault() ?? "",
            PlaceholderText = "e.g. tjones",
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(user, "Network log user filter");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        row.Children.Add(path);
        row.Children.Add(browse);
        var panel = new StackPanel { Spacing = 10, MinWidth = 520 };
        panel.Children.Add(new TextBlock
        {
            Text = "CSV, TSV or W3C extended logs with a header row that includes a time column and a host, domain or URL column. " +
                   "The file is copied into this collection's imports folder, hashed and recorded in the audit log.",
            TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["Hint"],
        });
        panel.Children.Add(row);
        panel.Children.Add(utc);
        panel.Children.Add(user);
        var dlg = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = "Import network log", Content = panel, PrimaryButtonText = "Import", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
        var file = path.Text.Trim().Trim('"');
        if (!File.Exists(file)) { ShowStatus(InfoBarSeverity.Warning, "Network log not imported", $"File not found: {file}"); return; }
        try
        {
            var isUtc = utc.IsChecked == true;
            var filter = user.Text.Trim();
            var r = await Task.Run(() => NetworkLog.Import(_case, file, isUtc, filter));
            ShowStatus(InfoBarSeverity.Success, "Network log imported", $"{r.Rows:N0} rows ({r.Format}) from {Path.GetFileName(file)}. It will be used in the next PDF report.");
        }
        catch (Exception ex) when (ex is HistScopeException or IOException or UnauthorizedAccessException)
        {
            ShowStatus(InfoBarSeverity.Error, "Network log not imported", ex.Message);
        }
        RefreshSidePanels();
    }

    private async void ImportCategories_Click(object sender, RoutedEventArgs e)
    {
        if (await PickFile(".csv", ".tsv", ".txt") is not { } f) return;
        try
        {
            var list = AnalysisSettings.ReadCategoryList(f);
            foreach (var (d, c) in list) _settings.CustomCategories[d] = c;
            ShowStatus(InfoBarSeverity.Success, "Category list imported", $"{list.Count:N0} domain(s) from {Path.GetFileName(f)}. Saved for future reports when you create a PDF.");
        }
        catch (Exception ex) when (ex is HistScopeException or IOException or UnauthorizedAccessException)
        {
            ShowStatus(InfoBarSeverity.Error, "Category list not imported", ex.Message);
        }
        ShowCategories();
    }

    private void ClearCategories_Click(object sender, RoutedEventArgs e)
    {
        _settings.CustomCategories.Clear();
        ShowCategories();
    }

    private void ShowCategories()
    {
        var n = _settings.CustomCategories.Count;
        CategoriesText.Text = n == 0 ? "No imported categories: the built-in list is used." : $"{n:N0} imported or custom domain categories override the built-in list.";
        ClearCategoriesButton.IsEnabled = n > 0;
    }

    private async Task<string?> PickFile(params string[] types)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        foreach (var t in types) picker.FileTypeFilter.Add(t);
        picker.FileTypeFilter.Add("*");
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private void RefreshSidePanels()
    {
        var logs = _case.Notes.NetworkLogs;
        NetworkText.Text = logs.Count == 0 ? "No network log imported."
            : string.Join("\n", logs.Select(l => $"{Path.GetFileName(l.File)}: {l.Rows:N0} rows, {l.Format}, times {(l.TimesAreUtc ? "UTC" : "local")}" +
                                                 (l.UserFilter.Length > 0 ? $", user '{l.UserFilter}'" : "")));
        var rows = _case.Notes.Redactions.Select((r, i) => new RedactionRow(i, r)).ToList();
        RedactionsList.ItemsSource = rows;
        NoRedactions.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (logs.Count > 0 || rows.Count > 0) NetworkExpander.IsExpanded = true;
    }

    // ------------------------------------------------------------ notes
    private void Persist(string audit)
    {
        try
        {
            ReadNotes();
            _case.SaveNotes();
            _case.Audit(audit);
        }
        catch (IOException ex) { ShowStatus(InfoBarSeverity.Error, "Could not save", ex.Message); }
        RefreshObservations();
        ApplyFilter();
    }

    private void RefreshObservations()
    {
        var rows = _case.Notes.Observations.Select((o, i) => new ObservationRow(i, o)).ToList();
        ObservationsList.ItemsSource = rows;
        NoObservations.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ReadNotes()
    {
        _case.Notes.ExaminerSummary = SummaryBox.Text.Trim();
        _case.Notes.ExaminerDepartment = DepartmentBox.Text.Trim();
        _case.Notes.ReviewedBy = ReviewedByBox.Text.Trim();
    }

    private void Notes_LostFocus(object sender, RoutedEventArgs e) => SaveNotesQuietly();

    private void SaveNotesQuietly()
    {
        ReadNotes();
        try { _case.SaveNotes(); } catch (IOException) { }
    }

    // ------------------------------------------------------------ settings & PDF
    private AnalysisSettings? ReadSettings(out string error)
    {
        error = "";
        var s = new AnalysisSettings
        {
            WorkStart = WorkStartBox.Text.Trim(), WorkEnd = WorkEndBox.Text.Trim(),
            WorkDays = DaysPanel.Children.OfType<ToggleButton>().Where(t => t.IsChecked == true).Select(t => (string)t.Content).ToList(),
            SessionGapMinutes = double.IsNaN(GapBox.Value) ? 30 : (int)GapBox.Value,
            CompanyDomains = Lists.Split(CompanyBox.Text), HrDomains = Lists.Split(HrBox.Text),
            CustomCategories = _settings.CustomCategories,
        };
        try { s.Validate(); return s; }
        catch (HistScopeException ex) { error = ex.Message; return null; }
    }

    private async void CreatePdf_Click(object sender, RoutedEventArgs e)
    {
        var s = ReadSettings(out var err);
        if (s is null) { SettingsExpander.IsExpanded = true; ShowStatus(InfoBarSeverity.Warning, "Check analysis settings", err); return; }
        try { s.Save(); _settings = s; } catch (IOException) { }
        SaveNotesQuietly();

        PdfButton.IsEnabled = false;
        PdfRing.IsActive = true;
        Status.IsOpen = false;
        try
        {
            var result = await Task.Run(() => SummaryReport.Generate(_case, s, pdf: true));
            _lastPdf = result.PdfPath ?? result.HtmlPath;
            var action = new Button { Content = result.PdfPath is not null ? "Open PDF" : "Open HTML" };
            action.Click += (_, _) => Open(_lastPdf!);
            Status.ActionButton = action;
            if (result.PdfError is null)
                ShowStatus(InfoBarSeverity.Success, "Report created",
                    $"{Path.GetFileName(result.PdfPath)} · {result.Analysis.Visits:N0} visits, {result.Analysis.Searches.Count:N0} searches, " +
                    $"{_case.Notes.Observations.Count} observation(s). Hashes recorded in summary_hashes.txt and the audit log.");
            else
                ShowStatus(InfoBarSeverity.Warning, "PDF not created", result.PdfError);
        }
        catch (HistScopeException ex) { Status.ActionButton = null; ShowStatus(InfoBarSeverity.Error, "Report not created", ex.Message); }
        catch (Exception ex)
        {
            App.LogCrash(ex);
            Status.ActionButton = null;
            ShowStatus(InfoBarSeverity.Error, "Report not created", $"Unexpected error: {ex.Message} (details in {App.CrashLog})");
        }
        finally
        {
            PdfButton.IsEnabled = true;
            PdfRing.IsActive = false;
        }
        ApplyFilter();
    }

    private void OpenRecords_Click(object sender, RoutedEventArgs e) => Open(Path.Combine(_case.Folder, _case.Info.RecordsReport));

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => Process.Start("explorer.exe", $"\"{_case.Folder}\"");

    private static void Open(string path)
    {
        if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void ShowStatus(InfoBarSeverity sev, string title, string msg)
    {
        if (sev != InfoBarSeverity.Success && Status.ActionButton is not null && title != "PDF not created") Status.ActionButton = null;
        if (sev == InfoBarSeverity.Success && title != "Report created") Status.ActionButton = null;
        Status.Severity = sev;
        Status.Title = title;
        Status.Message = msg;
        Status.IsOpen = true;
    }
}
