using Android.Content;
using Android.Provider;
using PoseStudio.App;
using PoseStudio.Swarm;
using Uri = Android.Net.Uri;

namespace PoseStudio.Droid;

/// <summary>Von Android freigegebener Ordner (auch auf der SD-Karte), unmittelbar über den Dokumentenanbieter: Eine Abfrage liefert alle Dateien samt Größe und Zeit.
/// Über Avalonia wäre schon jeder Name eine eigene Abfrage.</summary>
internal sealed class TreeFolder(Uri folder) : IResultFolder
{
    private static readonly string[] Columns = [DocumentsContract.Document.ColumnDocumentId, DocumentsContract.Document.ColumnDisplayName, DocumentsContract.Document.ColumnSize, DocumentsContract.Document.ColumnLastModified, DocumentsContract.Document.ColumnMimeType];
    private static ContentResolver Resolver => Android.App.Application.Context.ContentResolver!;
    private readonly string _id = DocumentsContract.IsDocumentUri(Android.App.Application.Context, folder) ? DocumentsContract.GetDocumentId(folder)! : DocumentsContract.GetTreeDocumentId(folder)!;

    /// <summary>Android meldet Fehler mit eigenen Klassen, die App kennt nur IOException.</summary>
    private static Task<T> Run<T>(Func<T> work) => Task.Run(() =>
    {
        try { return work(); }
        catch (Java.Lang.Throwable e) { throw new IOException(e.Message ?? "Android meldet einen Fehler beim Zugriff auf den Ordner.", e); }
    });

    private List<FolderFile> Query(Uri from)
    {
        using var c = Resolver.Query(from, Columns, null, null, null) ?? throw new IOException("Der Ordner ist nicht erreichbar.");
        var all = new List<FolderFile>();
        while (c.MoveToNext()) if (c.GetString(4) != DocumentsContract.Document.MimeTypeDir && c.GetString(1) is { } name) all.Add(new FolderFile(name, c.GetLong(2), c.GetLong(3), DocumentsContract.BuildDocumentUriUsingTree(folder, c.GetString(0))!));
        return all;
    }

    public Task<List<FolderFile>> ListAsync() => Run(() => Query(DocumentsContract.BuildChildDocumentsUriUsingTree(folder, _id)!));

    public Task<byte[]> ReadAsync(FolderFile file) => Run(() =>
    {
        using var s = Resolver.OpenInputStream((Uri)file.Key) ?? throw new IOException($"„{file.Name}“ lässt sich nicht lesen.");
        using var m = new MemoryStream((int)Math.Clamp(file.Size, 0, 1 << 28)); s.CopyTo(m); return m.Length == m.Capacity ? m.GetBuffer() : m.ToArray();
    });

    private static string Mime(string name) => Path.GetExtension(name).ToLowerInvariant() switch { ".png" => "image/png", ".jpg" => "image/jpeg", ".webp" => "image/webp", ".gif" => "image/gif", ".mp4" => "video/mp4", ".webm" => "video/webm", ".json" => "application/json", _ => "application/octet-stream" };

    public Task<FolderFile> WriteAsync(string name, byte[] data, FolderFile? old) => Run(() =>
    {
        var to = old?.Key as Uri; bool made = to == null;
        to ??= DocumentsContract.CreateDocument(Resolver, DocumentsContract.BuildDocumentUriUsingTree(folder, _id)!, Mime(name), name) ?? throw new IOException($"„{name}“ ließ sich nicht anlegen.");
        try { using var s = Resolver.OpenOutputStream(to, "wt") ?? throw new IOException($"„{name}“ ist nicht beschreibbar."); s.Write(data, 0, data.Length); }
        catch when (made) { try { DocumentsContract.DeleteDocument(Resolver, to); } catch (Java.Lang.Throwable) { } throw; }
        var file = Query(to).FirstOrDefault() ?? throw new IOException($"„{name}“ ist nach dem Schreiben verschwunden.");
        // Manche Anbieter hängen eine Endung an
        if (made && file.Name != name && DocumentsContract.RenameDocument(Resolver, to, name) is { } renamed) file = Query(renamed).FirstOrDefault() ?? file;
        return file;
    });

    public Task DeleteAsync(FolderFile file) => Run(() =>
    {
        try { if (!DocumentsContract.DeleteDocument(Resolver, (Uri)file.Key)) throw new IOException($"„{file.Name}“ ließ sich nicht löschen."); }
        catch (Java.IO.FileNotFoundException) { }
        // Der Anbieter meldet eine schon gelöschte Datei auch so
        catch (Java.Lang.IllegalArgumentException e) when (e.Message?.Contains("Missing file") == true || e.Cause is Java.IO.FileNotFoundException) { }
        return true;
    });
}
