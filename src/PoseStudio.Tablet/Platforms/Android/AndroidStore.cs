using Android.Content;
using Android.Graphics;
using Android.Provider;
using PoseStudio.Swarm;
using AUri = Android.Net.Uri;

namespace PoseStudio.Tablet;

/// <summary>Posen-Vorlage aus dem synchronisierten Ordner: Dateiname → Dokument-Adresse.</summary>
public sealed record TemplateInfo(string Name, string Display, Dictionary<string, string> Files, long Modified)
{
    public string? Preview => Files.GetValueOrDefault(TabletTemplate.PreviewFile(Files.Keys));
}

/// <summary>Android-Zugriffe: Vorlagen-Ordner (Storage Access Framework), Ergebnisordner, Galerie.</summary>
public static class AndroidStore
{
    private static Context Ctx => Android.App.Application.Context;
    private static ContentResolver CR => Ctx.ContentResolver!;

    /// <summary>Ordner der App für Ergebnisse (ohne Berechtigung; per USB unter Android/data/… sichtbar).</summary>
    public static string ResultsFolder
    {
        get
        {
            var dir = System.IO.Path.Combine(Ctx.GetExternalFilesDir(null)?.AbsolutePath ?? FileSystem.AppDataDirectory, "SwarmUI");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static async Task<string?> PickFolderAsync() => (await MainActivity.PickTreeAsync())?.ToString();

    /// <summary>Lesbarer Name des gewählten Ordners (z. B. „primary:Sync/PoseStudio“ → „Sync/PoseStudio“).</summary>
    public static string FolderLabel(string tree)
    {
        try
        {
            var id = DocumentsContract.GetTreeDocumentId(AUri.Parse(tree)) ?? tree;
            return id.Contains(':') ? id[(id.IndexOf(':') + 1)..] : id;
        }
        catch { return tree; }
    }

    internal record Doc(string Id, string Name, string Mime, long Modified);

    internal static List<Doc> Children(AUri tree, string docId)
    {
        var list = new List<Doc>();
        var uri = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, docId)!;
        string[] cols = { DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName,
                          DocumentsContract.Document.ColumnMimeType, DocumentsContract.Document.ColumnLastModified };
        using var c = CR.Query(uri, cols, null, null, null);
        while (c != null && c.MoveToNext())
            list.Add(new Doc(c.GetString(0) ?? "", c.GetString(1) ?? "", c.GetString(2) ?? "", c.IsNull(3) ? 0 : c.GetLong(3)));
        return list;
    }

    internal static bool IsDir(Doc d) => d.Mime == DocumentsContract.Document.MimeTypeDir;

    /// <summary>Vorlagen im gewählten Ordner. Gewählt werden darf der Export-Ordner selbst oder sein Unterordner „Tablet“.</summary>
    public static List<TemplateInfo> ListTemplates(string tree)
    {
        var t = AUri.Parse(tree)!;
        string rootId = DocumentsContract.GetTreeDocumentId(t)!;
        var top = Children(t, rootId);
        if (top.FirstOrDefault(d => IsDir(d) && d.Name.Equals(TabletTemplate.FolderName, StringComparison.OrdinalIgnoreCase)) is { } tab)
            top = Children(t, tab.Id);
        var result = new List<TemplateInfo>();
        foreach (var dir in top.Where(IsDir))
        {
            var files = Children(t, dir.Id).Where(d => !IsDir(d))
                .ToDictionary(d => d.Name.ToLowerInvariant(), d => DocumentsContract.BuildDocumentUriUsingTree(t, d.Id)!.ToString()!);
            if (!files.ContainsKey(TabletTemplate.PoseFile) && !TabletTemplate.InitFiles.Any(files.ContainsKey)) continue;
            result.Add(new TemplateInfo(dir.Name, TabletTemplate.DisplayName(dir.Name), files, dir.Modified));
        }
        return result.OrderByDescending(x => x.Name.Length > 15 ? x.Name[^15..] : "").ThenByDescending(x => x.Modified).ToList();
    }

    public static byte[] Read(string uri)
    {
        using var s = CR.OpenInputStream(AUri.Parse(uri)!) ?? throw new IOException("Datei nicht lesbar: " + uri);
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    public static Stream Open(string uri) => CR.OpenInputStream(AUri.Parse(uri)!) ?? throw new IOException("Datei nicht lesbar: " + uri);

    /// <summary>Init-Image-Rauschen (wie am PC) über ein Vorlagenbild legen; Figurmaske (Graustufen-PNG) und Horizont kommen aus der Vorlage.</summary>
    public static byte[] AddNoise(byte[] image, byte[]? maskPng, double horizonFraction, NoiseSettings s)
    {
        using var bmp = BitmapFactory.DecodeByteArray(image, 0, image.Length) ?? throw new IOException("Init Image nicht lesbar.");
        int w = bmp.Width, h = bmp.Height;
        var argb = new int[w * h];
        bmp.GetPixels(argb, 0, w, 0, 0, w, h);
        var px = new byte[w * h * 4];
        for (int i = 0; i < argb.Length; i++)
        {
            int v = argb[i];
            px[i * 4] = (byte)v; px[i * 4 + 1] = (byte)(v >> 8); px[i * 4 + 2] = (byte)(v >> 16); px[i * 4 + 3] = (byte)(v >> 24);
        }
        byte[]? fig = null;
        if (maskPng != null && BitmapFactory.DecodeByteArray(maskPng, 0, maskPng.Length) is { } m0)
        {
            using var m = m0.Width == w && m0.Height == h ? m0 : Bitmap.CreateScaledBitmap(m0, w, h, true)!;
            var mp = new int[w * h];
            m.GetPixels(mp, 0, w, 0, 0, w, h);
            fig = new byte[w * h];
            for (int i = 0; i < mp.Length; i++) fig[i] = (byte)(mp[i] >> 16);
            if (!ReferenceEquals(m, m0)) m0.Dispose();
        }
        NoiseMixer.Apply(px, w, h, fig, horizonFraction * h, s);
        for (int i = 0; i < argb.Length; i++)
            argb[i] = unchecked((int)0xFF000000) | (px[i * 4 + 2] << 16) | (px[i * 4 + 1] << 8) | px[i * 4];
        using var outBmp = Bitmap.CreateBitmap(argb, w, h, Bitmap.Config.Argb8888!)!;
        using var ms = new MemoryStream();
        outBmp.Compress(Bitmap.CompressFormat.Jpeg!, 92, ms);
        return ms.ToArray();
    }

    /// <summary>Bild auf w×h bringen (InitFit: kleine Abweichung nur skalieren, sonst mittig zuschneiden), JPEG.</summary>
    public static byte[] FitTo(byte[] data, int w, int h)
    {
        using var src = BitmapFactory.DecodeByteArray(data, 0, data.Length) ?? throw new IOException("Init-Bild nicht lesbar.");
        var (cx, cy, cw, ch) = PoseStudio.Swarm.InitFit.Crop(src.Width, src.Height, w, h);
        using var crop = Bitmap.CreateBitmap(src, cx, cy, cw, ch)!;
        using var scaled = Bitmap.CreateScaledBitmap(crop, w, h, true)!;
        using var ms = new MemoryStream();
        scaled.Compress(Bitmap.CompressFormat.Jpeg!, 92, ms);
        return ms.ToArray();
    }

    public static (int W, int H) ImageSize(byte[] data)
    {
        var o = new BitmapFactory.Options { InJustDecodeBounds = true };
        BitmapFactory.DecodeByteArray(data, 0, data.Length, o);
        return (o.OutWidth, o.OutHeight);
    }

    /// <summary>Bild in die Galerie (Bilder/PoseStudio) kopieren, Video nach Filme/PoseStudio.</summary>
    public static void SaveToGallery(string path)
    {
        string name = System.IO.Path.GetFileName(path);
        bool video = PoseStudio.Swarm.ResultStore.IsVideo(path);
        string mime = video ? "video/mp4" : path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg" : path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "image/webp" : "image/png";
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            var v = new ContentValues();
            v.Put(MediaStore.IMediaColumns.DisplayName, name);
            v.Put(MediaStore.IMediaColumns.MimeType, mime);
            v.Put(MediaStore.IMediaColumns.RelativePath, video ? "Movies/PoseStudio" : "Pictures/PoseStudio");
            var uri = CR.Insert(video ? MediaStore.Video.Media.ExternalContentUri! : MediaStore.Images.Media.ExternalContentUri!, v) ?? throw new IOException("Galerie lehnt das Bild ab.");
            using var o = CR.OpenOutputStream(uri) ?? throw new IOException("Galerie nicht beschreibbar.");
            using var i = File.OpenRead(path);
            i.CopyTo(o);
        }
        else
        {
#pragma warning disable CA1422, CS0618
            var dir = System.IO.Path.Combine(Android.OS.Environment.GetExternalStoragePublicDirectory(video ? Android.OS.Environment.DirectoryMovies : Android.OS.Environment.DirectoryPictures)!.AbsolutePath, "PoseStudio");
#pragma warning restore CA1422, CS0618
            Directory.CreateDirectory(dir);
            File.Copy(path, System.IO.Path.Combine(dir, name), true);
        }
    }
}

/// <summary>Ergebnisse zusätzlich in einem frei gewählten (z. B. per Syncthing synchronisierten) Ordner ablegen.
/// Die App arbeitet weiter mit lokalen Kopien; der Ordner ist die dauerhafte Ablage im gleichen Format wie Pose Studio.</summary>
public static class ResultMirror
{
    /// <summary>Eigener Unterordner, damit Tablet und PC nie in dieselbe Ergebnisliste schreiben.</summary>
    public const string SubFolder = "SwarmUI-Tablet";
    public const string SettingsFile = "einstellungen.json";

    private static ContentResolver CR => Android.App.Application.Context.ContentResolver!;

    /// <summary>Besteht die (dauerhafte) Schreibberechtigung für den Ordner noch? Nach einer Neuinstallation nicht.</summary>
    public static bool HasAccess(string tree)
    {
        try { return CR.PersistedUriPermissions.Any(p => p.Uri?.ToString() == tree && p.IsWritePermission); }
        catch { return false; }
    }

    private sealed record Dir(AUri Tree, string Id, Dictionary<string, string> Files);

    private static Dir Open(string tree)
    {
        var t = AUri.Parse(tree)!;
        string root = DocumentsContract.GetTreeDocumentId(t)!;
        string id;
        if (AndroidStore.FolderLabel(tree).Split('/').Last().Equals(SubFolder, StringComparison.OrdinalIgnoreCase)) id = root;
        else if (AndroidStore.Children(t, root).FirstOrDefault(d => AndroidStore.IsDir(d) && d.Name.Equals(SubFolder, StringComparison.OrdinalIgnoreCase)) is { } sub) id = sub.Id;
        else
        {
            var created = DocumentsContract.CreateDocument(CR, DocumentsContract.BuildDocumentUriUsingTree(t, root)!, DocumentsContract.Document.MimeTypeDir, SubFolder)
                ?? throw new IOException($"Unterordner „{SubFolder}“ lässt sich nicht anlegen.");
            id = DocumentsContract.GetDocumentId(created)!;
        }
        var files = AndroidStore.Children(t, id).Where(d => !AndroidStore.IsDir(d)).GroupBy(d => d.Name).ToDictionary(g => g.Key, g => g.First().Id);
        return new Dir(t, id, files);
    }

    private static string Mime(string name) =>
        name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ? "image/jpeg"
        : name.EndsWith(".webp", StringComparison.OrdinalIgnoreCase) ? "image/webp" : name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? "video/mp4"
        : "application/octet-stream"; // octet-stream: Name bleibt unverändert

    private static void Write(Dir d, string name, byte[] data)
    {
        AUri uri;
        if (d.Files.TryGetValue(name, out var id)) uri = DocumentsContract.BuildDocumentUriUsingTree(d.Tree, id)!;
        else
        {
            uri = DocumentsContract.CreateDocument(CR, DocumentsContract.BuildDocumentUriUsingTree(d.Tree, d.Id)!, Mime(name), name)
                ?? throw new IOException($"„{name}“ lässt sich im Ergebnis-Ordner nicht anlegen.");
            d.Files[name] = DocumentsContract.GetDocumentId(uri)!;
        }
        Stream? o;
        try { o = CR.OpenOutputStream(uri, "wt"); } catch (Java.Lang.Exception) { o = null; }
        o ??= CR.OpenOutputStream(uri, "w") ?? throw new IOException($"„{name}“ ist nicht beschreibbar.");
        using (o) o.Write(data);
    }

    private static byte[]? Read(Dir d, string name) =>
        d.Files.TryGetValue(name, out var id) ? AndroidStore.Read(DocumentsContract.BuildDocumentUriUsingTree(d.Tree, id)!.ToString()!) : null;

    private static List<string> Names(byte[]? index)
    {
        try
        {
            if (index != null && System.Text.Json.Nodes.JsonNode.Parse(index) is System.Text.Json.Nodes.JsonArray arr)
                return arr.Select(n => n?.ToString() ?? "").Where(n => n != "").ToList();
        }
        catch { }
        return new();
    }

    /// <summary>Lokale Liste und Ordner abgleichen. merge = true (Start, Ordnerwahl): Vereinigung beider Listen, fehlende Dateien
    /// in beide Richtungen kopieren. merge = false (nach Generieren/Entfernen): die lokale Liste gilt, neue Bilder hochladen.
    /// Dateien im Ordner werden nie gelöscht. Liefert die Dateinamen der Liste (neueste zuerst).</summary>
    public static List<string> Sync(string tree, string localFolder, IReadOnlyList<string> localNames, bool merge)
    {
        var d = Open(tree);
        var names = localNames.ToList();
        if (merge)
            foreach (var n in Names(Read(d, ResultStore.IndexName)))
                if (!names.Contains(n) && d.Files.ContainsKey(n)) names.Add(n);
        foreach (var n in names)
        {
            string local = System.IO.Path.Combine(localFolder, n);
            if (File.Exists(local))
            {
                if (!d.Files.ContainsKey(n)) Write(d, n, File.ReadAllBytes(local));
                if (!d.Files.ContainsKey(n + ".json") && File.Exists(local + ".json")) Write(d, n + ".json", File.ReadAllBytes(local + ".json"));
                if (!d.Files.ContainsKey(n + ".poster") && File.Exists(local + ".poster")) Write(d, n + ".poster", File.ReadAllBytes(local + ".poster"));
            }
            else if (d.Files.ContainsKey(n))
            {
                File.WriteAllBytes(local, Read(d, n)!);
                if (Read(d, n + ".json") is { } side) File.WriteAllBytes(local + ".json", side);
                if (Read(d, n + ".poster") is { } poster) File.WriteAllBytes(local + ".poster", poster);
            }
        }
        names.RemoveAll(n => !File.Exists(System.IO.Path.Combine(localFolder, n)));
        var arr = new System.Text.Json.Nodes.JsonArray(names.Select(n => (System.Text.Json.Nodes.JsonNode?)n).ToArray());
        Write(d, ResultStore.IndexName, System.Text.Encoding.UTF8.GetBytes(arr.ToJsonString()));
        return names;
    }

    /// <summary>Ergebnisbilder im Ordner mit Datum und Stern (aus der Begleitdatei, sonst Änderungsdatum).</summary>
    public static List<(string Name, DateTime Date, bool Starred)> Infos(string tree)
    {
        var d = Open(tree);
        var res = new List<(string, DateTime, bool)>();
        foreach (var doc in AndroidStore.Children(d.Tree, d.Id).Where(x => !AndroidStore.IsDir(x) && ResultPrune.IsResultImage(x.Name)))
        {
            string? side = null;
            try { if (Read(d, doc.Name + ".json") is { } b) side = System.Text.Encoding.UTF8.GetString(b); } catch { }
            var (date, starred) = ResultPrune.InfoOf(side, DateTimeOffset.FromUnixTimeMilliseconds(doc.Modified).LocalDateTime);
            res.Add((doc.Name, date, starred));
        }
        return res;
    }

    /// <summary>Bilder (mit Begleitdatei) im Ordner löschen und aus dessen Ergebnisliste nehmen. Liefert die Anzahl gelöschter Bilder.</summary>
    public static int Delete(string tree, IReadOnlyCollection<string> names)
    {
        if (names.Count == 0) return 0;
        var d = Open(tree);
        int n = 0;
        foreach (var name in names)
            foreach (var f in new[] { name, name + ".json", name + ".poster" })
                if (d.Files.TryGetValue(f, out var id))
                    try
                    {
                        if (DocumentsContract.DeleteDocument(CR, DocumentsContract.BuildDocumentUriUsingTree(d.Tree, id)!)) { d.Files.Remove(f); if (f == name) n++; }
                    }
                    catch { }
        var left = Names(Read(d, ResultStore.IndexName)).Where(x => !names.Contains(x)).ToList();
        var arr = new System.Text.Json.Nodes.JsonArray(left.Select(x => (System.Text.Json.Nodes.JsonNode?)x).ToArray());
        Write(d, ResultStore.IndexName, System.Text.Encoding.UTF8.GetBytes(arr.ToJsonString()));
        return n;
    }

    public static void WriteSettings(string tree, string json) => Write(Open(tree), SettingsFile, System.Text.Encoding.UTF8.GetBytes(json));

    public static string? ReadSettings(string tree) => Read(Open(tree), SettingsFile) is { } b ? System.Text.Encoding.UTF8.GetString(b) : null;
}
