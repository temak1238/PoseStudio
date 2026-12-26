using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PoseStudio.Swarm;

namespace PoseStudio.Desktop;

/// <summary>API-Schlüssel der Sprachmodelle, mit DPAPI für diesen Windows-Benutzer verschlüsselt. Solange hier noch nichts gespeichert ist,
/// gilt die Ablage des bisherigen Programms; sie wird nur gelesen.</summary>
internal static class KeyFile
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PoseStudio/LlmKeys/v1");
    private static readonly string Own = PoseStudio.App.Edition.Final ? Path.Combine(PoseStudio.App.Edition.RoamingFolder, "llm-keys.dat") : Path.Combine(PoseStudio.App.Edition.DataFolder, "llm-keys.dat");
    private static readonly string Old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PoseStudio", "llm-keys.dat");

    public static void Register()
    {
        if (!OperatingSystem.IsWindows()) return;
        LlmKeys.Load = name => Task.FromResult(OperatingSystem.IsWindows() ? Read().GetValueOrDefault(name) : null);
        LlmKeys.Save = (name, key) =>
        {
            if (!OperatingSystem.IsWindows()) return Task.CompletedTask;
            var d = Read(); if (string.IsNullOrWhiteSpace(key)) d.Remove(name); else d[name] = key.Trim();
            Directory.CreateDirectory(Path.GetDirectoryName(Own)!); File.WriteAllBytes(Own, ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(d), Entropy, DataProtectionScope.CurrentUser));
            return Task.CompletedTask;
        };
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static Dictionary<string, string> Read()
    {
        string file = File.Exists(Own) ? Own : Old;
        try { if (File.Exists(file)) return JsonSerializer.Deserialize<Dictionary<string, string>>(ProtectedData.Unprotect(File.ReadAllBytes(file), Entropy, DataProtectionScope.CurrentUser)) ?? new(); }
        catch (Exception ex) when (ex is CryptographicException or IOException or JsonException or UnauthorizedAccessException) { }
        return new();
    }
}
