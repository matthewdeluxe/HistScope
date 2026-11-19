using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace HistScope;

public sealed partial class MainWindow : Window
{
    private static readonly HashSet<string> SkipProfiles =
        new(StringComparer.OrdinalIgnoreCase) { "Public", "Default", "Default User", "All Users", "DefaultAppPool" };

    private readonly ObservableCollection<string> _profiles = new();
    private readonly StringBuilder _log = new();
    private string? _reportPath;
    private Process? _proc;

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
            var dirs = await Task.Run(() => Directory.GetDirectories(root)
                .Select(Path.GetFileName).OfType<string>()
                .Where(n => !SkipProfiles.Contains(n)).OrderBy(n => n).ToList());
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
        RunButton.IsEnabled = AttestBox.IsChecked == true && _proc is null;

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
    private List<string>? BuildArgs(out string error)
    {
        error = "";
        var a = new List<string>();
        switch (TargetMode.SelectedIndex)
        {
            case 0:
                if (string.IsNullOrWhiteSpace(ComputerBox.Text)) { error = "Enter the computer name, e.g. TJONES."; return null; }
                a.AddRange(["--computer", ComputerBox.Text.Trim().TrimStart('\\')]);
                break;
            case 2:
                if (string.IsNullOrWhiteSpace(RootBox.Text)) { error = "Choose the Users folder of the image."; return null; }
                a.AddRange(["--root", RootBox.Text.Trim()]);
                break;
        }
        if (AllUsersBox.IsChecked == true) a.Add("--all-users");
        else
        {
            var sel = ProfilesList.SelectedItems.Cast<string>().ToList();
            if (sel.Count == 0) { error = "Click \"Find user profiles\" and select the account(s) to examine."; return null; }
            a.AddRange(["--user", string.Join(",", sel)]);
        }
        switch (PeriodBox.SelectedIndex)
        {
            case 5: a.Add("--all-history"); break;
            case 6:
                if (FromDate.Date is not { } from || ToDate.Date is not { } to) { error = "Choose both dates of the custom range."; return null; }
                if (to < from) { error = "The date range ends before it starts."; return null; }
                a.AddRange(["--from", from.ToString("yyyy-MM-dd"), "--to", to.ToString("yyyy-MM-dd")]);
                break;
            default:
                a.AddRange(["--days", new[] { "1", "7", "30", "90", "365" }[Math.Max(0, PeriodBox.SelectedIndex)]]);
                break;
        }

        foreach (var (box, name) in new[] { (CaseBox, "Case / matter ID"), (ExaminerBox, "Examiner"), (AuthBox, "Authorized by") })
            if (string.IsNullOrWhiteSpace(box.Text)) { error = $"{name} is required."; return null; }
        a.AddRange(["--case", CaseBox.Text.Trim(), "--examiner", ExaminerBox.Text.Trim(),
                    "--authorization", AuthBox.Text.Trim()]);
        a.AddRange(["--subject", SubjectBox.Text.Trim(), "--purpose", PurposeBox.Text.Trim().Replace("\r", " ")]);
        if (!string.IsNullOrWhiteSpace(TermsBox.Text)) a.AddRange(["--terms", TermsBox.Text.Trim()]);
        var excl = string.Join(",", ExcludeBox.Text.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (excl != "") a.AddRange(["--exclude-domains", excl]);
        a.AddRange(["--out", string.IsNullOrWhiteSpace(OutputBox.Text) ? "HistScope Cases" : OutputBox.Text.Trim()]);
        return a;
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        var args = BuildArgs(out var error);
        if (args is null) { ShowStatus(InfoBarSeverity.Warning, "Check the form", error); return; }

        _reportPath = null;
        _log.Clear();
        LogText.Text = "";
        ResultButtons.Visibility = Visibility.Collapsed;
        Status.IsOpen = false;
        RunButton.IsEnabled = false;
        RunProgress.Visibility = Visibility.Visible;

        int exitCode;
        try { exitCode = await RunEngine(args); }
        catch (Exception ex)
        {
            AppendLog("ERROR " + ex.Message);
            exitCode = -1;
        }

        _proc = null;
        RunProgress.Visibility = Visibility.Collapsed;
        RunButton.IsEnabled = AttestBox.IsChecked == true;
        if (exitCode == 0 && _reportPath is not null && File.Exists(_reportPath))
        {
            ShowStatus(InfoBarSeverity.Success, "Collection complete",
                "Evidence copies, hashes, audit log and report are in the case folder.");
            ResultButtons.Visibility = Visibility.Visible;
        }
        else
        {
            ShowStatus(InfoBarSeverity.Error, "Collection did not finish", "See the activity log for details.");
        }
    }

    private async Task<int> RunEngine(List<string> engineArgs)
    {
        var baseDir = AppContext.BaseDirectory;
        var engineExe = Path.Combine(baseDir, "histscope-engine.exe");
        var script = Path.Combine(baseDir, "histscope.py");

        // Prefer a frozen engine; otherwise run the script with the Python launcher, then python.exe.
        var candidates = new List<(string file, List<string> prefix)>();
        if (File.Exists(engineExe)) candidates.Add((engineExe, []));
        candidates.Add(("py", ["-3", "-I", "-u", "-X", "utf8", script]));
        candidates.Add(("python", ["-I", "-u", "-X", "utf8", script]));

        foreach (var (file, prefix) in candidates)
        {
            var psi = new ProcessStartInfo(file)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = baseDir,
            };
            foreach (var x in prefix.Concat(engineArgs)) psi.ArgumentList.Add(x);
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, ev) => OnLine(ev.Data);
            p.ErrorDataReceived += (_, ev) => OnLine(ev.Data);
            try { p.Start(); }
            catch (Win32Exception) { p.Dispose(); continue; }

            _proc = p;
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            await p.WaitForExitAsync();
            return p.ExitCode;
        }
        throw new InvalidOperationException("Python 3 was not found. Install Python 3.9+ or place histscope-engine.exe next to HistScope.exe.");
    }

    private void OnLine(string? line)
    {
        if (line is null) return;
        if (line.StartsWith("Report: ")) _reportPath = line[8..].Trim();
        DispatcherQueue.TryEnqueue(() => AppendLog(line));
    }

    private void AppendLog(string line)
    {
        // Show "time  message" instead of the full ISO timestamp + tab.
        var tab = line.IndexOf('\t');
        if (tab == 20 && line.Length > 20) line = line.Substring(11, 8) + "  " + line[(tab + 1)..];
        _log.AppendLine(line);
        LogText.Text = _log.ToString();
        LogScroll.UpdateLayout();
        LogScroll.ChangeView(0, LogScroll.ScrollableHeight, null, true);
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
