using Android.Content;
using Android.Graphics;
using Android.Provider;
using PoseStudio.Model;
using PoseStudio.Swarm;
using AUri = Android.Net.Uri;

namespace PoseStudio.Mobile;

/// <summary>Tablet-Vorlage im gewählten Ordner speichern – dasselbe Format wie der Knopf „Tablet“ im Windows-Programm
/// (…\Tablet\&lt;Name&gt;_&lt;Zeit&gt;\normal.jpg, cel.jpg, flach.jpg, strich.jpg, pose.png, regionen.png, maske.png, vorlage.json).
/// Die App „Pose Studio Swarm“ liest denselben Ordner als Vorlagen-Ordner.</summary>
public static class TemplateStore
{
    private const string PrefsName = "posieren", FolderKey = "vorlagen_ordner";

    public static string? Folder(Context c) => c.GetSharedPreferences(PrefsName, FileCreationMode.Private)?.GetString(FolderKey, null);

    public static void SetFolder(Context c, string uri) =>
        c.GetSharedPreferences(PrefsName, FileCreationMode.Private)?.Edit()?.PutString(FolderKey, uri)?.Apply();

    /// <summary>Anzeigename des gewählten Ordners.</summary>
    public static string FolderLabel(Context c, string tree)
    {
        try
        {
            var t = AUri.Parse(tree)!;
            return Name(c.ContentResolver!, DocumentsContract.BuildDocumentUriUsingTree(t, DocumentsContract.GetTreeDocumentId(t))!) ?? tree;
        }
        catch { return tree; }
    }

    /// <summary>Vorlage schreiben; gibt den Ordnernamen zurück.</summary>
    public static string Save(Context c, string tree, string name, TemplateImages img)
    {
        var cr = c.ContentResolver!;
        var t = AUri.Parse(tree)!;
        string rootId = DocumentsContract.GetTreeDocumentId(t)!;
        var root = DocumentsContract.BuildDocumentUriUsingTree(t, rootId)!;
        // Gewählt werden darf der Export-Ordner selbst oder sein Unterordner „Tablet“ (wie in der Swarm-App)
        var parent = root;
        if (!string.Equals(Name(cr, root), TabletTemplate.FolderName, StringComparison.OrdinalIgnoreCase))
            parent = Child(cr, t, rootId, TabletTemplate.FolderName)
                     ?? DocumentsContract.CreateDocument(cr, root, DocumentsContract.Document.MimeTypeDir, TabletTemplate.FolderName)
                     ?? throw new IOException("Unterordner „Tablet“ ließ sich nicht anlegen.");
        string folder = $"{Safe(name)}_{DateTime.Now:yyyyMMdd_HHmmss}";
        var dir = DocumentsContract.CreateDocument(cr, parent, DocumentsContract.Document.MimeTypeDir, folder)
                  ?? throw new IOException("Vorlagen-Ordner ließ sich nicht anlegen.");

        void Write(string file, string mime, byte[] data)
        {
            var u = DocumentsContract.CreateDocument(cr, dir, mime, file) ?? throw new IOException($"{file} ließ sich nicht anlegen.");
            using var s = cr.OpenOutputStream(u) ?? throw new IOException($"{file} ließ sich nicht schreiben.");
            s.Write(data);
        }
        for (int look = 0; look < TabletTemplate.InitFiles.Length; look++)
            Write(TabletTemplate.InitFiles[look], "image/jpeg", Encode(img.Looks[look], img.W, img.H, Bitmap.CompressFormat.Jpeg!, 92));
        Write(TabletTemplate.PoseFile, "image/png", Encode(img.Pose, img.W, img.H, Bitmap.CompressFormat.Png!, 100));
        Write(TabletTemplate.RegionsFile, "image/png", Encode(img.Regions, img.W, img.H, Bitmap.CompressFormat.Png!, 100));
        var gray = new byte[img.W * img.H * 4];
        for (int i = 0; i < img.Mask.Length; i++) { byte v = img.Mask[i]; gray[i * 4] = gray[i * 4 + 1] = gray[i * 4 + 2] = v; gray[i * 4 + 3] = 255; }
        Write(TabletTemplate.MaskFile, "image/png", Encode(gray, img.W, img.H, Bitmap.CompressFormat.Png!, 100));
        Write(TabletTemplate.InfoFile, "application/json",
            System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new TabletTemplate.Info { Horizon = img.Horizon, Views = img.Views })));
        return folder;
    }

    // ================================================================= Eigene Vorlagen (Posen)

    /// <summary>Unterordner für eigene Posen-Vorlagen (Format wie die Bibliothek am PC: Name.pose.json + Name.png).</summary>
    public const string UserFolder = "Eigene Vorlagen";

    private static AUri UserDir(ContentResolver cr, AUri tree, bool create)
    {
        string rootId = DocumentsContract.GetTreeDocumentId(tree)!;
        var root = DocumentsContract.BuildDocumentUriUsingTree(tree, rootId)!;
        return Child(cr, tree, rootId, UserFolder)
               ?? (create ? DocumentsContract.CreateDocument(cr, root, DocumentsContract.Document.MimeTypeDir, UserFolder) : null)
               ?? throw new IOException("Ordner „Eigene Vorlagen“ fehlt.");
    }

    /// <summary>Eigene Vorlage speichern (überschreibt eine gleichnamige).</summary>
    public static void SaveUserPose(Context c, string tree, string name, PoseData pose, byte[] thumbRgba, int w, int h)
    {
        var cr = c.ContentResolver!;
        var t = AUri.Parse(tree)!;
        var dir = UserDir(cr, t, true);
        string safe = Safe(name);
        string dirId = DocumentsContract.GetDocumentId(dir)!;
        void Write(string file, string mime, byte[] data)
        {
            var existing = Child(cr, t, dirId, file, folder: false);
            var u = existing ?? DocumentsContract.CreateDocument(cr, dir, mime, file) ?? throw new IOException($"{file} ließ sich nicht anlegen.");
            using var s = cr.OpenOutputStream(u, "wt") ?? throw new IOException($"{file} ließ sich nicht schreiben.");
            s.Write(data);
        }
        Write(safe + ".pose.json", "application/json", System.Text.Encoding.UTF8.GetBytes(pose.ToJson()));
        Write(safe + ".png", "image/png", Encode(thumbRgba, w, h, Bitmap.CompressFormat.Png!, 100));
    }

    /// <summary>Eigene Vorlagen laden (Name, Pose); leer, wenn der Ordner fehlt.</summary>
    public static List<(string Name, PoseData Pose)> LoadUserPoses(Context c, string tree)
    {
        var list = new List<(string, PoseData)>();
        var cr = c.ContentResolver!;
        var t = AUri.Parse(tree)!;
        AUri dir;
        try { dir = UserDir(cr, t, false); } catch { return list; }
        var kids = DocumentsContract.BuildChildDocumentsUriUsingTree(t, DocumentsContract.GetDocumentId(dir))!;
        using var cur = cr.Query(kids, new[] { DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName }, null, null, null);
        while (cur != null && cur.MoveToNext())
        {
            string? name = cur.GetString(1);
            if (name == null || !name.EndsWith(".pose.json", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var s = cr.OpenInputStream(DocumentsContract.BuildDocumentUriUsingTree(t, cur.GetString(0))!)!;
                using var r = new StreamReader(s);
                list.Add((name[..^".pose.json".Length], PoseData.FromJson(r.ReadToEnd())));
            }
            catch { /* defekte Datei überspringen */ }
        }
        return list.OrderBy(x => x.Item1, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>RGBA (deckend) → JPEG/PNG. ARGB_8888 liegt im Speicher als R, G, B, A – passt direkt.</summary>
    private static byte[] Encode(byte[] rgba, int w, int h, Bitmap.CompressFormat format, int quality)
    {
        using var bmp = Bitmap.CreateBitmap(w, h, Bitmap.Config.Argb8888!)!;
        bmp.CopyPixelsFromBuffer(Java.Nio.ByteBuffer.Wrap(rgba));
        using var ms = new MemoryStream();
        bmp.Compress(format, quality, ms);
        return ms.ToArray();
    }

    private static string? Name(ContentResolver cr, AUri doc)
    {
        using var cur = cr.Query(doc, new[] { DocumentsContract.Document.ColumnDisplayName }, null, null, null);
        return cur != null && cur.MoveToFirst() ? cur.GetString(0) : null;
    }

    private static AUri? Child(ContentResolver cr, AUri tree, string parentId, string name, bool folder = true)
    {
        var kids = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, parentId)!;
        using var cur = cr.Query(kids, new[] { DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName, DocumentsContract.Document.ColumnMimeType }, null, null, null);
        while (cur != null && cur.MoveToNext())
            if ((cur.GetString(2) == DocumentsContract.Document.MimeTypeDir) == folder && string.Equals(cur.GetString(1), name, StringComparison.OrdinalIgnoreCase))
                return DocumentsContract.BuildDocumentUriUsingTree(tree, cur.GetString(0));
        return null;
    }

    private static string Safe(string s)
    {
        foreach (var ch in System.IO.Path.GetInvalidFileNameChars().Concat(new[] { ':', '*', '?', '"', '<', '>', '|', '/', '\\' })) s = s.Replace(ch, '_');
        s = s.Replace(' ', '_').Replace("(", "").Replace(")", "");
        return string.IsNullOrWhiteSpace(s) ? "pose" : s.Trim('_');
    }
}

/// <summary>Hält sein Kind mittig im gewünschten Seitenverhältnis (Ansicht = Ausschnitt des Exports, wie am PC).</summary>
public sealed class AspectFrame : Android.Widget.FrameLayout
{
    private double _aspect = 2.0 / 3;
    public AspectFrame(Context c) : base(c) { }

    public double Aspect
    {
        get => _aspect;
        set { _aspect = value; RequestLayout(); }
    }

    protected override void OnMeasure(int widthMeasureSpec, int heightMeasureSpec)
    {
        int fw = MeasureSpec.GetSize(widthMeasureSpec), fh = MeasureSpec.GetSize(heightMeasureSpec);
        int w = Math.Max(1, fw - PaddingLeft - PaddingRight), h = Math.Max(1, fh - PaddingTop - PaddingBottom);   // Rand für schwebende Elemente
        int cw = w, ch = (int)(w / _aspect);
        if (ch > h) { ch = h; cw = (int)(h * _aspect); }
        for (int i = 0; i < ChildCount; i++)
            GetChildAt(i)!.Measure(MeasureSpec.MakeMeasureSpec(cw, Android.Views.MeasureSpecMode.Exactly), MeasureSpec.MakeMeasureSpec(ch, Android.Views.MeasureSpecMode.Exactly));
        SetMeasuredDimension(fw, fh);
    }

    protected override void OnLayout(bool changed, int l, int t, int r, int b)
    {
        int w = r - l - PaddingLeft - PaddingRight, h = b - t - PaddingTop - PaddingBottom;
        for (int i = 0; i < ChildCount; i++)
        {
            var c = GetChildAt(i)!;
            int cw = c.MeasuredWidth, ch = c.MeasuredHeight;
            int x = PaddingLeft + (w - cw) / 2, y = PaddingTop + (h - ch) / 2;
            c.Layout(x, y, x + cw, y + ch);
        }
    }
}
