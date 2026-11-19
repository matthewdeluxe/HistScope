using System.Diagnostics;
using System.Globalization;
using HistScope.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace HistScope;

/// <summary>One visit in the review list.</summary>
public sealed class RecordRow(VisitRecord v, bool cited)
{
    public VisitRecord Visit { get; } = v;
    public string Id => Visit.Id;
    public string Time => Visit.Local.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    public string Domain => Visit.Domain;
    public string Title => Visit.Title.Length > 0 ? Visit.Title : "(no title)";
    public string Init => Visit.Init;
    public Visibility CitedVisibility => cited ? Visibility.Visible : Visibility.Collapsed;
    public string Accessible => $"{Id}, {Time}, {Domain}, {Title}, {Init}{(cited ? ", cited in an observation" : "")}";
}

/// <summary>One observation in the side panel.</summary>
public sealed class ObservationRow(int index, Observation o)
{
    public int Index { get; } = index;
    public string Heading => $"Observation {Index + 1}";
    public string Text => o.Text;
    public string Cites => "Cites " + string.Join(", ", o.Records);
    public string EditLabel => $"Edit observation {Index + 1}";
    public string RemoveLabel => $"Remove observation {Index + 1}";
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
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1440, 940));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "histscope.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        Title = $"HistScope review - {c.Info.Subject} - {c.Info.Reference}";

        HeaderTitle.Text = c.Info.Subject;
        var visits = c.Visits.Count;
        HeaderInfo.Text = $"Reference {c.Info.Reference}  ·  {visits:N0} visits, {c.Downloads.Count:N0} downloads  ·  " +
                          $"collected {DateTime.SpecifyKind(c.Info.CollectedUtc, DateTimeKind.Utc).ToLocalTime():yyyy-MM-dd HH:mm} by {c.Info.Examiner}";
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

        SummaryBox.Text = c.Notes.ExaminerSummary;
        DepartmentBox.Text = c.Notes.ExaminerDepartment;
        ReviewedByBox.Text = c.Notes.ReviewedBy;

        FilterBox.SelectedIndex = 0;
        RefreshObservations();
        Closed += (_, _) => SaveNotesQuietly();
    }

    // ------------------------------------------------------------ records
    private void Filter_Changed(object sender, object e) => ApplyFilter();

    private void ApplyFilter()
    {
        var q = SearchBox.Text.Trim();
        var cited = _case.Notes.Observations.SelectMany(o => o.Records).ToHashSet();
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
            _ => _case.Visits,
        };
        if (q.Length > 0)
            rows = rows.Where(v => v.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || v.Url.Contains(q, StringComparison.OrdinalIgnoreCase)
                                   || v.Domain.Contains(q, StringComparison.OrdinalIgnoreCase));
        var list = rows.Select(v => new RecordRow(v, cited.Contains(v.Id))).ToList();
        RecordsList.ItemsSource = list;
        CountText.Text = $"{list.Count:N0} of {_case.Visits.Count:N0} visits shown. Ctrl+click or Shift+click to select several.";
        DetailText.Text = "";
    }

    private void Records_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var sel = RecordsList.SelectedItems.Cast<RecordRow>().ToList();
        AddObservationButton.IsEnabled = sel.Count > 0;
        if (sel.Count == 1)
        {
            var v = sel[0].Visit;
            DetailText.Text = $"{v.Id}  ·  {v.LocalText}  ·  {v.Browser} / {v.Profile}  ·  {v.Nav} ({v.Init})  ·  {v.Origin}\n{v.Url}";
        }
        else DetailText.Text = sel.Count > 1 ? $"{sel.Count} records selected" : "";
    }

    // ------------------------------------------------------------ observations
    private async void AddObservation_Click(object sender, RoutedEventArgs e)
    {
        var ids = RecordsList.SelectedItems.Cast<RecordRow>().Select(r => r.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return;
        var text = await EditText("Add observation", ids, "");
        if (text is null) return;
        _case.Notes.Observations.Add(new Observation { Text = text, Records = ids, AddedUtc = DateTime.UtcNow });
        Persist($"OBSERVATION {_case.Notes.Observations.Count} added, citing {string.Join(", ", ids)}");
    }

    private async void EditObservation_Click(object sender, RoutedEventArgs e)
    {
        var i = (int)((FrameworkElement)sender).Tag;
        var o = _case.Notes.Observations[i];
        var text = await EditText($"Edit observation {i + 1}", o.Records, o.Text);
        if (text is null || text == o.Text) return;
        o.Text = text;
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

    private async Task<string?> EditText(string title, List<string> ids, string initial)
    {
        var box = new TextBox
        {
            Text = initial, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 140, MaxHeight = 320,
            PlaceholderText = "What do these records show? e.g. 'On 12 October between 13:31 and 13:45 the Chrome profile recorded three searches for senior account manager jobs and a visit to an Indeed job listing.'",
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(box, "Observation text");
        var panel = new StackPanel { Spacing = 8, MinWidth = 520 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Cites {string.Join(", ", ids)}. Describe what the records show, not why. The cited records are reproduced under the observation in the report.",
            TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["Hint"],
        });
        panel.Children.Add(box);
        var dlg = new ContentDialog
        {
            XamlRoot = Content.XamlRoot, Title = title, Content = panel, PrimaryButtonText = "Save", CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        box.TextChanged += (_, _) => dlg.IsPrimaryButtonEnabled = box.Text.Trim().Length > 0;
        dlg.IsPrimaryButtonEnabled = initial.Trim().Length > 0;
        return await dlg.ShowAsync() == ContentDialogResult.Primary ? box.Text.Trim() : null;
    }

    private void Persist(string audit)
    {
        try
        {
            ReadNotes();
            _case.SaveNotes();
            _case.Audit(audit);
        }
        catch (IOException ex) { ShowStatus(InfoBarSeverity.Error, "Could not save observations", ex.Message); }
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
        Status.Severity = sev;
        Status.Title = title;
        Status.Message = msg;
        Status.IsOpen = true;
    }
}
