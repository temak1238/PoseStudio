using Android.Content;
using Android.Security.Keystore;
using Java.Security;
using Javax.Crypto;
using Javax.Crypto.Spec;
using PoseStudio.Swarm;

namespace PoseStudio.Droid;

/// <summary>API-Schlüssel der Sprachmodelle: verschlüsselt mit einem Schlüssel, der das Gerät nicht verlassen kann (Android Keystore).</summary>
internal static class KeyVault
{
    private const string Store = "AndroidKeyStore", Alias = "posestudio-llm";
    private static ISharedPreferences Prefs => Android.App.Application.Context.GetSharedPreferences("llm-keys", FileCreationMode.Private)!;

    public static void Register()
    {
        LlmKeys.Load = name => Task.Run(() => Load(name));
        LlmKeys.Save = (name, key) => Task.Run(() => Save(name, key));
    }

    private static IKey Key()
    {
        var ks = KeyStore.GetInstance(Store)!; ks.Load(null);
        if (ks.GetKey(Alias, null) is { } known) return known;
        var gen = KeyGenerator.GetInstance("AES", Store)!;
        gen.Init(new KeyGenParameterSpec.Builder(Alias, KeyStorePurpose.Encrypt | KeyStorePurpose.Decrypt).SetBlockModes("GCM").SetEncryptionPaddings("NoPadding").SetKeySize(256).Build());
        return gen.GenerateKey()!;
    }

    private static string? Load(string name)
    {
        // Nach einer Wiederherstellung auf einem anderen Gerät ist der Eintrag nicht lesbar: dann gilt er als nicht vorhanden
        try
        {
            if (Prefs.GetString(name, null) is not { } text) return null;
            var parts = text.Split('.'); var c = Cipher.GetInstance("AES/GCM/NoPadding")!;
            c.Init(CipherMode.DecryptMode, Key(), new GCMParameterSpec(128, Convert.FromBase64String(parts[0])));
            return System.Text.Encoding.UTF8.GetString(c.DoFinal(Convert.FromBase64String(parts[1]))!);
        }
        catch (Exception e) when (e is Java.Lang.Exception or FormatException or IndexOutOfRangeException) { return null; }
    }

    private static void Save(string name, string? key)
    {
        using var edit = Prefs.Edit()!;
        if (string.IsNullOrWhiteSpace(key)) edit.Remove(name);
        else
        {
            var c = Cipher.GetInstance("AES/GCM/NoPadding")!; c.Init(CipherMode.EncryptMode, Key());
            edit.PutString(name, Convert.ToBase64String(c.GetIV()!) + "." + Convert.ToBase64String(c.DoFinal(System.Text.Encoding.UTF8.GetBytes(key.Trim()))!));
        }
        edit.Commit();
    }
}
