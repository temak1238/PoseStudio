using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using PoseStudio.Update;

namespace PoseStudio.App;

/// <summary>Update am PC: Paket entpacken, Programmdateien ersetzen (laufende werden in *.old umbenannt und beim nächsten Start gelöscht).
/// Der Ordner „Daten“ und zusätzliche Dateien im Programmordner bleiben unberührt; bei einem Fehler wird alles zurückgeholt.</summary>
public static class UpdateInstaller
{
    public const string ExeName = "PoseStudio.exe";

    public static void CleanupOld(string folder)
    {
        try { foreach (var f in Directory.EnumerateFiles(folder, "*.old", SearchOption.AllDirectories)) try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static bool CanWrite(string folder)
    {
        try { string probe = Path.Combine(folder, $".update-probe-{Environment.ProcessId}"); File.WriteAllText(probe, ""); File.Delete(probe); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Liefert die Zahl der ersetzten Dateien.</summary>
    public static int Apply(string zipFile, string folder, Version expected)
    {
        folder = Path.GetFullPath(folder); string stage = Path.Combine(Path.GetTempPath(), "PoseStudioUpdate", "stage-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(stage); var done = new List<(string File, string? Backup)>();
        try
        {
            using (var zip = ZipFile.OpenRead(zipFile))
                foreach (var e in zip.Entries.Where(e => e.Name.Length > 0))
                {
                    string to = Path.GetFullPath(Path.Combine(stage, e.FullName.Replace('\\', '/').TrimStart('/')));
                    if (!to.StartsWith(stage + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Ungültiger Pfad im Paket: {e.FullName}");
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!); e.ExtractToFile(to, true);
                }
            string exe = Path.Combine(stage, ExeName); if (!File.Exists(exe)) throw new InvalidDataException($"{ExeName} fehlt im Paket.");
            var info = FileVersionInfo.GetVersionInfo(exe); var got = UpdateChecker.ParseVersion(info.ProductVersion) ?? UpdateChecker.ParseVersion(info.FileVersion);
            if (got != expected) throw new InvalidDataException($"Das Paket enthält Version {got?.ToString() ?? "?"} statt {expected}.");
            foreach (var from in Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories))
            {
                string to = Path.Combine(folder, Path.GetRelativePath(stage, from)); if (File.Exists(to) && Same(from, to)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to)!); string? backup = null;
                if (File.Exists(to)) { backup = to + ".old"; File.Delete(backup); File.Move(to, backup); }   // geht auch bei der laufenden EXE
                done.Add((to, backup)); File.Copy(from, to);
            }
            return done.Count;
        }
        catch { foreach (var (file, backup) in Enumerable.Reverse(done)) try { File.Delete(file); if (backup != null) File.Move(backup, file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } throw; }
        finally { try { Directory.Delete(stage, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    private static bool Same(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var x = File.OpenRead(a); using var y = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); return SHA256.HashData(x).AsSpan().SequenceEqual(SHA256.HashData(y));
    }
}
