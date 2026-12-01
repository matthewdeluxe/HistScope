using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using HistScope.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace HistScope;

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<string> _profiles = new();
    private readonly StringBuilder _log = new();
    private string? _reportPath;
    private string? _caseFolder;
    private bool _running;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1320, 920));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "histscope.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        ProfilesList.ItemsSource = _profiles;
        ExaminerBox.Text = Environment.UserName;
        OutputBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "HistScope Cases");
        FromDate.Date = DateTimeOffset.Now.Date.AddDays(-30);
        ToDate.Date = DateTimeOffset.Now.Date;
        TargetMode.SelectedIndex = 0;
        PeriodBox.SelectedIndex = 2;
        ComputerBox.Loaded += (_, _) => ComputerBox.Focus(FocusState.Programmatic);
    }

    // ---------------------------------------------------------------- target
    // TargetMode: 0 = network computer, 1 = this computer, 2 = disk image / folder
    private void TargetMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ComputerBox.Visibility = TargetMode.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
        FolderPanel.Visibility = TargetMode.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        TargetHint.Text = TargetMode.SelectedIndex switch
        {
            0 => "Reads \\\\COMPUTER\\C$\\Users over the network. Nothing is installed on the target. Press Enter to connect.",
            1 => $"Reads profiles on this computer ({Environment.MachineName}). Run as administrator to read other users' profiles.",
            _ => "Point at the Users folder of a mounted forensic image or an offline drive.",
        };
        _profiles.Clear();
        ProfilesList.Visibility = Visibility.Collapsed;
    }

    private string? UsersRoot() => TargetMode.SelectedIndex switch
    {
        0 => string.IsNullOrWhiteSpace(ComputerBox.Text) ? null : $@"\\{ComputerBox.Text.Trim().TrimStart('\\')}\C$\Users",
        1 => Path.Combine((Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + "\\", "Users"),
        _ => string.IsNullOrWhiteSpace(RootBox.Text) ? null : RootBox.Text.Trim(),
    };

    private void ComputerBox_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; FindProfiles_Click(sender, e); }
    }

    private void PeriodBox_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        CustomRange.Visibility = PeriodBox.SelectedIndex == 6 ? Visibility.Visible : Visibility.Collapsed;

    private async void FindProfiles_Click(object sender, RoutedEventArgs e)
    {
        var root = UsersRoot();
        if (root is null) { ShowStatus(InfoBarSeverity.Warning, "Target needed", "Enter a computer name or folder first."); return; }
        ProfilesRing.IsActive = true;
        try
        {
            var dirs = await Task.Run(() => Engine.ListProfiles(root));
            _profiles.Clear();
            foreach (var d in dirs) _profiles.Add(d);
            ProfilesList.Visibility = Visibility.Visible;
            if (dirs.Count == 1) ProfilesList.SelectAll();
            Status.IsOpen = false;
            if (dirs.Count == 0) ShowStatus(InfoBarSeverity.Warning, "No profiles", $"No user profiles found in {root}.");
        }
        catch (Exception ex)
        {
            ShowStatus(InfoBarSeverity.Error, "Cannot reach target",
                $"{root}: {ex.Message} Check the name, your admin rights on that computer, and that file sharing is allowed.");
        }
        finally { ProfilesRing.IsActive = false; }
    }

    private void AllUsers_Changed(object sender, RoutedEventArgs e) =>
        ProfilesList.IsEnabled = AllUsersBox.IsChecked != true;

    private void Attest_Changed(object sender, RoutedEventArgs e) =>
        RunButton.IsEnabled = AttestBox.IsChecked == true && !_running;

    private async void BrowseRoot_Click(object sender, RoutedEventArgs e)
    {
        var p = await PickFolder();
        if (p is not null) RootBox.Text = p;
    }

    private async void BrowseOutput_Click(object sender, RoutedEventArgs e)
    {
        var p = await PickFolder();
        if (p is not null) OutputBox.Text = p;
    }

    private async Task<string?> PickFolder()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    }

    // ---------------------------------------------------------------- run
    private CollectionOptions? BuildOptions(out string error)
    {
        error = "";
        var o = new CollectionOptions();
        switch (TargetMode.SelectedIndex)
        {
            case 0:
                if (string.IsNullOrWhiteSpace(ComputerBox.Text)) { error = "Enter the computer name, e.g. TJONES."; return null; }
                o.Computer = ComputerBox.Text.Trim().TrimStart('\\');
                break;
            case 2:
                if (string.IsNullOrWhiteSpace(RootBox.Text)) { error = "Choose the Users folder of the image."; return null; }
                o.Root = RootBox.Text.Trim();
                break;
        }
        if (AllUsersBox.IsChecked == true) o.AllUsers = true;
        else
        {
            o.Users = ProfilesList.SelectedItems.Cast<string>().ToList();
            if (o.Users.Count == 0) { error = "Click \"Connect and list user profiles\" and select the account(s) to examine."; return null; }
        }
        switch (PeriodBox.SelectedIndex)
        {
            case 5: o.AllHistory = true; break;
            case 6:
                if (FromDate.Date is not { } from || ToDate.Date is not { } to) { error = "Choose both dates of the custom range."; return null; }
                if (to < from) { error = "The date range ends before it starts."; return null; }
                o.From = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                o.To = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                break;
            default:
                o.Days = new[] { 1d, 7, 30, 90, 365 }[Math.Max(0, PeriodBox.SelectedIndex)];
                break;
        }

        foreach (var (box, name) in new[] { (SubjectBox, "Employee under review"), (ExaminerBox, "Examiner"), (AuthBox, "Authorized by") })
            if (string.IsNullOrWhiteSpace(box.Text)) { error = $"{name} is required."; return null; }
        o.Examiner = ExaminerBox.Text.Trim();
        o.Authorization = AuthBox.Text.Trim();
        o.Subject = SubjectBox.Text.Trim();
        o.Purpose = PurposeBox.Text.Trim().Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        o.Terms = Lists.Split(TermsBox.Text);
        o.ExcludeDomains = Lists.Split(ExcludeBox.Text);
        o.ReadEventLogs = EventLogsBox.IsChecked == true;
        o.CheckDownloads = DownloadCheckBox.IsChecked == true;
        o.EventLogFiles = EventFilesBox.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                                            .Select(p => p.Trim('"')).ToList();
        foreach (var f in o.EventLogFiles)
            if (!File.Exists(f)) { error = $"Exported event log not found: {f}"; return null; }
        o.OutDir = string.IsNullOrWhiteSpace(OutputBox.Text) ? "HistScope Cases" : OutputBox.Text.Trim();
        return o;
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        var options = BuildOptions(out var error);
        if (options is null) { ShowStatus(InfoBarSeverity.Warning, "Check the form", error); return; }

        _reportPath = null;
        _log.Clear();
        LogText.Text = "";
        ResultButtons.Visibility = Visibility.Collapsed;
        Status.IsOpen = false;
        _running = true;
        RunButton.IsEnabled = false;
        RunProgress.Visibility = Visibility.Visible;

        CollectionResult? result = null;
        string? failure = null;
        try
        {
            // The engine runs on a worker thread; each audit-log line is marshalled back to the UI.
            result = await Task.Run(() => Engine.Run(options, line => DispatcherQueue.TryEnqueue(() => AppendLog(line))));
            _reportPath = result.ReportPath;
            _caseFolder = result.CaseFolder;
        }
        catch (HistScopeException ex) { failure = ex.Message; }
        catch (Exception ex)
        {
            App.LogCrash(ex);
            failure = $"Unexpected error: {ex.Message} (details in {App.CrashLog})";
        }

        _running = false;
        RunProgress.Visibility = Visibility.Collapsed;
        RunButton.IsEnabled = AttestBox.IsChecked == true;
        if (result is not null)
        {
            var warn = result.Errors.Count > 0;
            ShowStatus(warn ? InfoBarSeverity.Warning : InfoBarSeverity.Success,
                warn ? "Collection complete, with warnings" : "Collection complete",
                $"Reference {result.Reference}. {result.Visits:N0} visits and {result.Downloads:N0} downloads in scope" +
                (result.Withheld > 0 ? $"; {result.Withheld:N0} withheld by privacy rules" : "") +
                (warn ? $". {result.Errors.Count} warning(s) are listed in the report." : "."));
            ResultButtons.Visibility = Visibility.Visible;
        }
        else
        {
            AppendLog("ERROR " + failure);
            ShowStatus(InfoBarSeverity.Error, "Collection did not finish", failure ?? "See the activity log.");
        }
    }

    private void AppendLog(string line)
    {
        // Engine lines are "<UTC ISO>\t<message>"; show local "HH:mm:ss  message".
        var tab = line.IndexOf('\t');
        if (tab > 0 && DateTime.TryParseExact(line[..tab], "yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
            line = utc.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + line[(tab + 1)..];
        _log.AppendLine(line);
        LogText.Text = _log.ToString();
        LogScroll.UpdateLayout();
        LogScroll.ChangeView(0, LogScroll.ScrollableHeight, null, true);
    }

    private void Review_Click(object sender, RoutedEventArgs e)
    {
        if (_caseFolder is not null) OpenReview(_caseFolder);
    }

    private async void OpenEarlier_Click(object sender, RoutedEventArgs e)
    {
        var folder = await PickFolder();
        if (folder is not null) OpenReview(folder);
    }

    private void OpenReview(string folder)
    {
        try
        {
            var lc = LoadedCase.Open(folder);
            new ReviewWindow(lc).Activate();
        }
        catch (HistScopeException ex) { ShowStatus(InfoBarSeverity.Warning, "Cannot open that folder", ex.Message); }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            ShowStatus(InfoBarSeverity.Error, "Cannot open that folder", ex.Message);
        }
    }

    private void OpenReport_Click(object sender, RoutedEventArgs e)
    {
        if (_reportPath is not null) Process.Start(new ProcessStartInfo(_reportPath) { UseShellExecute = true });
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_reportPath is not null) Process.Start("explorer.exe", $"/select,\"{_reportPath}\"");
    }

    private void ShowStatus(InfoBarSeverity sev, string title, string msg)
    {
        Status.Severity = sev;
        Status.Title = title;
        Status.Message = msg;
        Status.IsOpen = true;
    }
}
