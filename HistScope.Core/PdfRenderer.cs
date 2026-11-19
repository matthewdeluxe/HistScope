using System.Diagnostics;
using Microsoft.Win32;

namespace HistScope.Core;

/// <summary>Turns a print-ready HTML file into a PDF with Microsoft Edge's built-in headless printer
/// (present on every supported Windows 10/11 machine). Runs offline with a throwaway profile.</summary>
public static class PdfRenderer
{
    public static string? FindEdge()
    {
        var candidates = new List<string?>
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\Application\msedge.exe"),
        };
        if (OperatingSystem.IsWindows())
        {
            candidates.Add(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe", "", null) as string);
            candidates.Add(Registry.GetValue(@"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe", "", null) as string);
        }
        return candidates.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
    }

    private static bool CanOpenExclusively(string path)
    {
        try { using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public static void Render(string htmlPath, string pdfPath, TimeSpan? timeout = null)
    {
        var edge = FindEdge() ?? throw new HistScopeException(
            "Microsoft Edge was not found, so the PDF could not be created. The print-ready HTML version was saved; " +
            "open it in any browser and print to PDF.");
        var profile = Path.Combine(Path.GetTempPath(), "HistScope-pdf-" + Guid.NewGuid().ToString("N"));
        var tmpPdf = pdfPath + ".tmp";
        try
        {
            if (File.Exists(tmpPdf)) File.Delete(tmpPdf);
            var psi = new ProcessStartInfo(edge) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[]
            {
                "--headless", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions",
                "--disable-sync", "--disable-background-networking", "--disable-component-update", "--no-pdf-header-footer",
                $"--user-data-dir={profile}", $"--print-to-pdf={tmpPdf}", new Uri(htmlPath).AbsoluteUri,
            }) psi.ArgumentList.Add(a);

            var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromMinutes(3));
            using var p = Process.Start(psi) ?? throw new HistScopeException("Microsoft Edge could not be started to create the PDF.");
            _ = p.StandardOutput.ReadToEndAsync();
            var err = p.StandardError.ReadToEndAsync();
            p.WaitForExit(Math.Max(0, (int)(deadline - DateTime.UtcNow).TotalMilliseconds));

            // msedge.exe can hand the job to a child process and exit before the PDF is written,
            // so wait until the file exists, has stopped growing, and is no longer open for writing.
            long lastSize = -1;
            var ready = false;
            while (DateTime.UtcNow < deadline)
            {
                if (File.Exists(tmpPdf))
                {
                    var size = new FileInfo(tmpPdf).Length;
                    if (size > 0 && size == lastSize && CanOpenExclusively(tmpPdf)) { ready = true; break; }
                    lastSize = size;
                }
                else if (p.HasExited && DateTime.UtcNow > deadline - (timeout ?? TimeSpan.FromMinutes(3)) + TimeSpan.FromSeconds(60))
                    break;   // nothing after a minute: Edge is not going to write it
                Thread.Sleep(400);
            }
            if (!ready)
            {
                try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                var detail = err.IsCompleted ? err.Result.Trim().Split('\n').LastOrDefault() : null;
                throw new HistScopeException("Microsoft Edge did not produce a PDF. Your organization may block headless Edge; " +
                                             "the print-ready HTML version was saved and can be printed to PDF from a browser." +
                                             (string.IsNullOrWhiteSpace(detail) ? "" : " " + detail));
            }
            try { File.Move(tmpPdf, pdfPath, overwrite: true); }
            catch (IOException) { throw new HistScopeException($"Could not replace {Path.GetFileName(pdfPath)}. Close it if it is open, then try again."); }
        }
        finally
        {
            try { if (File.Exists(tmpPdf)) File.Delete(tmpPdf); } catch (IOException) { }
            for (var i = 0; i < 5 && Directory.Exists(profile); i++)
            {
                try { Directory.Delete(profile, true); }
                catch (IOException) { Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { Thread.Sleep(300); }
            }
        }
    }
}
