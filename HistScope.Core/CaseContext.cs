using System.Security.Cryptography;
using System.Text;

namespace HistScope.Core;

/// <summary>One collection run: its folders, audit log, evidence manifest and error list.</summary>
internal sealed class CaseContext
{
    public string Dir { get; }
    public string Evidence { get; }
    public string Working { get; }
    public string AuditPath { get; }
    public List<ManifestEntry> Manifest { get; } = [];
    public List<string> Errors { get; } = [];
    private readonly Action<string>? _sink;

    /// <param name="group">Folder that groups collections (the case ID, or the employee's name).</param>
    public CaseContext(string outDir, string group, DateTime startedLocal, Action<string>? sink)
    {
        _sink = sink;
        var stamp = startedLocal.ToString("yyyyMMdd-HHmmss", Util.Inv);
        Dir = Path.GetFullPath(Path.Combine(outDir, Util.SafeFolder(group), $"collection-{stamp}"));
        if (Directory.Exists(Dir)) throw new HistScopeException($"Collection folder already exists: {Dir}");
        Evidence = Path.Combine(Dir, "evidence");
        Working = Path.Combine(Dir, "_working");
        Directory.CreateDirectory(Evidence);
        Directory.CreateDirectory(Working);
        AuditPath = Path.Combine(Dir, "audit_log.txt");
    }

    public void Log(string msg)
    {
        var line = $"{DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", Util.Inv)}\t{msg}";
        File.AppendAllText(AuditPath, line + "\n", new UTF8Encoding(false));
        _sink?.Invoke(line);
    }

    /// <summary>Stream-copies src to dst while hashing, verifies the copy, re-hashes the source to detect
    /// a live (changing) file, and marks the evidence copy read-only.</summary>
    public ManifestEntry CopyWithHash(string src, string dst)
    {
        var rec = new ManifestEntry { Source = src, EvidenceCopy = Path.GetRelativePath(Dir, dst) };
        try
        {
            var info = new FileInfo(src);
            rec.Size = info.Length;
            rec.SourceModifiedUtc = Util.Iso(info.LastWriteTimeUtc);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                using (var f = Util.OpenShared(src))
                using (var g = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20))
                {
                    var buf = new byte[1 << 20];
                    int n;
                    while ((n = f.Read(buf, 0, buf.Length)) > 0)
                    {
                        hash.AppendData(buf, 0, n);
                        g.Write(buf, 0, n);
                    }
                }
                rec.Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
            }
            rec.CopyVerified = Util.Sha256File(dst) == rec.Sha256;
            try { rec.SourceUnchanged = Util.Sha256File(src) == rec.Sha256; }
            catch (IOException) { rec.SourceUnchanged = null; }
            catch (UnauthorizedAccessException) { rec.SourceUnchanged = null; }
            File.SetAttributes(dst, File.GetAttributes(dst) | FileAttributes.ReadOnly);
            var note = rec.SourceUnchanged == true ? "" : " (source changed after copy - browser likely open)";
            Log($"ACQUIRED {src} sha256={rec.Sha256} verified={(rec.CopyVerified == true ? "True" : "False")}{note}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            rec.Error = $"{e.GetType().Name}: {e.Message}";
            Errors.Add($"Could not copy {src}: {rec.Error}");
            Log($"ERROR copying {src}: {rec.Error}");
        }
        Manifest.Add(rec);
        return rec;
    }

    /// <summary>Acquires a SQLite database plus its -wal/-journal companions and returns a disposable,
    /// writable working copy, or null if the main file could not be copied.</summary>
    public string? AcquireDb(string srcMain, string destRel)
    {
        var evDir = Path.Combine(Evidence, destRel);
        var copied = new List<string>();
        foreach (var suffix in new[] { "", "-wal", "-journal" })
        {
            var s = srcMain + suffix;
            if (!File.Exists(s)) continue;
            var dst = Path.Combine(evDir, Path.GetFileName(s));
            var rec = CopyWithHash(s, dst);
            if (rec.Error is null) copied.Add(dst);
            else if (suffix == "") return null;
        }
        if (copied.Count == 0) return null;
        var workDir = Path.Combine(Working, destRel);
        Directory.CreateDirectory(workDir);
        foreach (var f in copied)
        {
            var w = Path.Combine(workDir, Path.GetFileName(f));
            File.Copy(f, w);
            File.SetAttributes(w, FileAttributes.Normal);   // SQLite must be able to replay the WAL into it
        }
        return Path.Combine(workDir, Path.GetFileName(srcMain));
    }
}
