using System.IO;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using PoseStudio.Swarm;

namespace PoseStudio;

/// <summary>Testmodus --llm-test &lt;ordner&gt;: „Prompt verbessern“ gegen einen nachgebauten Server prüfen (Schutz, Tag-Prüfung, Fehlertexte,
/// Schlüsselablage, Fenster). Geht nicht ins Internet und schreibt nichts ins Benutzerprofil.</summary>
internal static class LlmTest
{
    public static async Task RunAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder(); bool ok = true;
        void Check(string what, string got, string want) { sb.AppendLine($"{(got == want ? "ok    " : "FEHLER")} {what}: {got}" + (got == want ? "" : $"   (erwartet: {want})")); ok &= got == want; }
        string keyFile = Path.Combine(Path.GetTempPath(), "PoseStudioLlmTest-" + Guid.NewGuid().ToString("N") + ".dat");
        LlmKeyFile.FileOverride = keyFile;
        using var srv = new HttpListener();
        try
        {
            var db = BooruTags.Default;
            // --- Schützen
            const string prompt = "1girl, (blue eyes:1.2), <lora:Anima/x:0.8>, retro99, red_dress, @some artist, smile <segment:face> detailed <lora:y:1>";
            var m = PromptAssist.Mask(prompt, new[] { "retro99", "smi" });
            Check("Maskiert", m.Text, "1girl, [[1]], [[2]], [[3]], red_dress, [[4]], smile ");
            Check("Rest ab segment", m.Tail, "<segment:face> detailed <lora:y:1>");
            Check("Verschachtelt", PromptAssist.Mask("<random:a|<lora:b:1>>, x").Text, "[[1]], x");
            Check("Maskierte Klammer ist keine Gewichtung", PromptAssist.Mask(@"saber \(fate\), a (b:1").Text, @"saber \(fate\), a (b:1");
            var r = new AssistRequest(AssistMode.Improve, prompt, "", "anima", "frieren, white hair", "", true, new[] { "retro99" });
            m = PromptAssist.Mask(prompt, r.Triggers);
            var (sys, user) = PromptAssist.Messages(r, m);
            Check("Kein LoRA-Name in der Anfrage", (sys + user).Contains("Anima/x") || user.Contains("lora:y") ? "doch" : "nein", "nein");
            Check("Kontext in der Anfrage", user.Contains("frieren, white hair") && user.Contains("emphasised: blue eyes") && sys.Contains("reference image") ? "ja" : "nein", "ja");
            // --- Antwort
            var res = PromptAssist.Finish(r, m, """```json {"tags":"[[1]], 1girl, red dress, [[2]], [[2]], white_hair, stockings, moonlight, sparkly moon thing, masterpiece, [[4]]","text":"She stands in the rain.","notes":"Licht ergänzt"} ```""", db);
            Check("Neuer Prompt", res.Prompt, "retro99, (blue eyes:1.2), 1girl, red_dress, <lora:Anima/x:0.8>, thighhighs, moonlight, sparkly moon thing, masterpiece, @some artist,\nShe stands in the rain. <segment:face> detailed <lora:y:1>");
            Check("Neu", string.Join("|", res.Added), "thighhighs|moonlight|sparkly moon thing|masterpiece");
            Check("Entfallen", string.Join("|", res.Removed), "smile");
            Check("Unbekannt", string.Join("|", res.Unknown), "sparkly moon thing");
            Check("Unbekannte entfernen", PromptAssist.Without("a, sparkly moon thing, b, sparkly moon thing", res.Unknown), "a, b");
            Check("Antwort ohne JSON", PromptAssist.Finish(new(AssistMode.TagsToText, "1girl"), PromptAssist.Mask("1girl"), "<think>{hm}</think>A girl.", db).Prompt, "A girl.");
            Check("Tags als Liste", PromptAssist.Finish(new(AssistMode.TextToTags, "a girl"), PromptAssist.Mask("a girl"), """{"tags":["1girl","solo"]}""", db).Prompt, "1girl, solo");
            // --- Tablet: Textfeld über Tastatur und Vorschlagszeile (Maße aus einem Bildschirmfoto im Hochformat, 1250×2000)
            Check("Feld halb verdeckt: ganz zeigen", KeyboardShift.Compute(1058, 1346, 1235, 1267, 46, 1238, 10).ToString(), "118");
            Check("Feld passt schon", KeyboardShift.Compute(500, 788, 600, 632, 46, 1238, 10).ToString(), "0");
            Check("Großer Editor: nur bis zur Schreibzeile", KeyboardShift.Compute(100, 1700, 1280, 1312, 46, 1238, 10).ToString(), "84");
            Check("Großer Editor, Schreibzeile oben", KeyboardShift.Compute(100, 1700, 110, 142, 46, 1238, 10).ToString(), "0");
            Check("Querformat, wenig Platz: Schreibzeile bleibt sichtbar", KeyboardShift.Compute(300, 588, 310, 342, 46, 380, 10).ToString(), "218");
            Check("Querformat, sehr wenig Platz", KeyboardShift.Compute(300, 588, 310, 342, 46, 200, 10).ToString(), "152");
            // --- Zurück/Vor
            var h = new TextHistory("a"); var t0 = new DateTime(2026, 1, 1);
            foreach (var (txt, ms) in new[] { ("ab", 0), ("abc", 300), ("abcd", 600), ("abcd, red dress", 700), ("abcd, red dress,", 5000) }) h.Changed(txt, t0.AddMilliseconds(ms));
            Check("Zurück: Tippen = ein Schritt", string.Join("|", h.Undo("abcd, red dress,"), h.Undo("abcd, red dress"), h.Undo("abcd"), h.Undo("a") ?? "-"), "abcd, red dress|abcd|a|-");
            Check("Vor", h.Redo() + "|" + h.Redo(), "abcd|abcd, red dress");
            h.Changed("neu"); Check("Nach Änderung kein Vor mehr", h.CanRedo ? "doch" : "nein", "nein");
            var h2 = new TextHistory("", true);
            Check("Vorschlagsfeld anfangs leer", h2.CanUndo("") ? "doch" : "nein", "nein");
            h2.Changed("eins"); h2.Changed(""); Check("Geleerter Vorschlag kommt zurück", h2.Undo("") + "|" + h2.CanUndo("eins"), "eins|False");
            Check("Cursor hinter der Änderung", TextHistory.CaretAfter("a, b", "a, x, b").ToString(), "4");
            // --- Deutsch/Englisch gemischt
            var mix = new AssistRequest(AssistMode.Translate, "1girl, rotes Kleid, (blaue Augen:1.3), (smile:1.2), lange Haare, grüner Hut, she stands im Regen", "", "anima");
            var mm = PromptAssist.Mask(mix.Prompt);
            var (msys, _) = PromptAssist.Messages(mix, mm);
            Check("Übersetzen: Regeln", msys.Contains("English only") && msys.Contains("translations") && msys.Contains("Keep the form and order") ? "ja" : "nein", "ja");
            var mr = PromptAssist.Finish(mix, mm, """{"tags":"1girl, red dress, [[1]], [[2]], long hair, grüner Hut","text":"She stands in the rain.","notes":"","translations":{"1":"blue eyes","2":"grin"}}""", db);
            Check("Übersetzt", mr.Prompt, "1girl, red dress, (blue eyes:1.3), (smile:1.2), long hair, grüner Hut,\nShe stands in the rain.");
            Check("Übersetzt: Entfallen", string.Join("|", mr.Removed), "rotes Kleid|lange Haare|she stands im Regen|(blaue Augen:1.3)");
            Check("Deutscher Rest gemeldet", string.Join("|", mr.Unknown), "grüner Hut");
            // --- Bild → Prompt
            var ir = new AssistRequest(AssistMode.Image, "alt", "", "stable-diffusion-xl-v1", "frieren, white hair", Jpeg: new byte[] { 1 }, Parts: ImageParts.Clothing | ImageParts.Light);
            var (isys, iuser) = PromptAssist.Messages(ir, PromptAssist.Mask(""));
            Check("Bild: Regeln", isys.Contains("Describe only: clothing, shoes and accessories; light") && isys.Contains("Leave out completely, even if clearly visible: the people") && isys.Contains("leave \"text\" empty") && !iuser.Contains("alt") ? "ja" : "nein", "ja");
            var ires = PromptAssist.Finish(ir, PromptAssist.Mask(""), """{"tags":"red_dress, white hair, sunset, blorptag","text":"","notes":""}""", db);
            Check("Bild: Ergebnis ohne Charakter-Tags", ires.Prompt + " | " + string.Join("|", ires.Added), "red dress, sunset, blorptag | blorptag");
            Check("Anhängen", PromptAssist.Append("1girl, red dress, ", "red dress, sunset,\nWarm light."), "1girl, red dress, sunset,\nWarm light.");
            Check("Anhängen an Satz / leer", PromptAssist.Append("A girl.", "sunset") + "|" + PromptAssist.Append("", "sunset"), "A girl.\nsunset|sunset");
            Check("Profil/Datei: Einstellungen bleiben", System.Text.Json.JsonSerializer.Deserialize<LlmSettings>(System.Text.Json.JsonSerializer.Serialize(new LlmSettings { Parts = ImageParts.Pose, Format = AssistFormat.Text }))! is { Parts: ImageParts.Pose, Format: AssistFormat.Text } ? "ja" : "nein", "ja");
            // --- Adresse
            Check("Adresse", string.Join(" ", new[] { "192.168.1.2", "http://pc:1234/", "https://x.de/api/v1", "ftp://x", "" }.Select(LlmClient.Normalize)), "http://192.168.1.2:11434/v1 http://pc:1234/v1 https://x.de/api/v1  ");
            // --- Einstellungen
            var st = new SwarmSettings(); st.Llm.LocalModel = "a"; var prof = st.CloneProfile(); prof.Llm.LocalModel = "b"; st.ApplyProfile(prof);
            Check("Profil ändert Anbindung nicht", st.Llm.LocalModel, "a");
            // --- Schlüsselablage
            LlmKeyFile.Register();
            await LlmKeys.Save("local", " geheim-123 ");
            Check("Schlüssel lesen", await LlmKeys.Load("local") ?? "", "geheim-123");
            Check("Schlüsseldatei verschlüsselt", Encoding.UTF8.GetString(File.ReadAllBytes(keyFile)).Contains("geheim") ? "nein" : "ja", "ja");
            Check("Schlüssel nicht in den Einstellungen", System.Text.Json.JsonSerializer.Serialize(st).Contains("geheim") ? "doch" : "nein", "nein");
            await LlmKeys.Save("local", null);
            Check("Schlüssel gelöscht", await LlmKeys.Load("local") ?? "-", "-");

            // --- nachgebauter Server
            int port = FreePort(); string reply = """{"choices":[{"message":{"content":"{\"tags\":\"1girl, red dress, night, blorptag\",\"text\":\"\",\"notes\":\"Nacht ergänzt.\"}"}}]}"""; int status = 200;
            var calls = new List<(string Path, string Auth, string Body)>();
            srv.Prefixes.Add($"http://localhost:{port}/"); srv.Start();
            _ = Task.Run(async () =>
            {
                while (srv.IsListening)
                {
                    HttpListenerContext c;
                    try { c = await srv.GetContextAsync(); } catch { return; }
                    using var rd = new StreamReader(c.Request.InputStream);
                    lock (calls) calls.Add((c.Request.Url!.AbsolutePath, c.Request.Headers["Authorization"] ?? "", rd.ReadToEnd()));
                    bool models = c.Request.Url!.AbsolutePath.EndsWith("/models");
                    var data = Encoding.UTF8.GetBytes(models ? """{"data":[{"id":"qwen3"},{"id":"gemma3"}]}""" : reply);
                    c.Response.StatusCode = models ? 200 : status;
                    c.Response.OutputStream.Write(data); c.Response.Close();
                }
            });
            var llm = new LlmSettings { Local = true, LocalUrl = "localhost:" + port, LocalModel = "gemma3" };
            var simple = new AssistRequest(AssistMode.Improve, "1girl, red dress", "", "stable-diffusion-xl-v1");
            Check("Anfrage über HTTP", (await PromptAssist.RunAsync(llm, simple)).Prompt, "1girl, red dress, night, blorptag");
            Check("Aufrufe (danach entladen)", string.Join(" ", calls.Select(x => x.Path)), "/v1/chat/completions /api/generate");
            Check("Modell in der Anfrage", JsonNode.Parse(calls[0].Body)!["model"]!.ToString(), "gemma3");
            async Task<string> Err(int code, string body) { status = code; reply = body; try { await PromptAssist.RunAsync(llm, simple); return "kein Fehler"; } catch (LlmException ex) { return ex.Message; } }
            Check("401 ohne Schlüsselreste", await Err(401, """{"error":{"message":"Incorrect API key provided: sk-abc"}}"""), "API-Schlüssel wird nicht angenommen.");
            Check("Kein Guthaben", (await Err(429, """{"error":{"code":"insufficient_quota","message":"x"}}""")).StartsWith("Kein Guthaben") ? "ja" : "nein", "ja");
            Check("Abgelehnt", await Err(200, """{"choices":[{"message":{"content":null,"refusal":"no"}}]}"""), "Das Modell hat abgelehnt: no");
            Check("Kein JSON", (await Err(200, "<html>")).StartsWith("Unerwartete Antwort") ? "ja" : "nein", "ja");
            string noKey; try { using var _ = new LlmClient(new LlmSettings(), null); noKey = "kein Fehler"; } catch (LlmException ex) { noKey = ex.Message; }
            Check("OpenAI ohne Schlüssel", noKey.StartsWith("API-Schlüssel von OpenAI fehlt") ? "ja" : "nein", "ja");

            // --- Fenster
            status = 200; reply = """{"choices":[{"message":{"content":"{\"tags\":\"1girl, red dress, night, blorptag\",\"text\":\"\",\"notes\":\"Nacht ergänzt.\"}"}}]}""";
            string cur = "1girl, red dress";
            var w = new PromptAssistWindow(llm, (mode, ins) => simple with { Mode = mode, Instruction = ins, Prompt = cur }, t => cur = t)
                { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, ShowInTaskbar = false };
            w.Show(); await Task.Delay(500);
            lock (calls) calls.Clear();
            Check("Fenster", await w.TestAsync("abc"), "Verbunden, 2 Modelle. | Nacht ergänzt. | 1girl, red dress, night, blorptag");
            Check("Schlüssel im Kopf der Anfrage", calls[0].Auth, "Bearer abc");
            await Task.Delay(300);
            w.TestSetup();
            foreach (var t in new[] { "Hell", "Dunkel" })
            {
                Theme.Apply(t); await Task.Delay(400);
                MainWindow.SaveWindowShot(w, Path.Combine(dir, $"prompt-verbessern-{t}.png"));
            }
            Check("Noch nichts übernommen", cur, "1girl, red dress");
            w.TestDrop(); w.TestTake();
            Check("Übernommen ohne Unbekannte", cur, "1girl, red dress, night");
            w.TestUndo();
            Check("Vorheriger Prompt", cur, "1girl, red dress");
            // Bild → Prompt im Fenster: Testbild 1600×800 wird auf 1024×512 verkleinert
            var bmp = new System.Windows.Media.Imaging.WriteableBitmap(1600, 800, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null);
            var px = new byte[1600 * 800 * 3]; for (int i = 0; i < px.Length; i++) px[i] = (byte)(i / 1600 / 3 * 255 / 800); bmp.WritePixels(new Int32Rect(0, 0, 1600, 800), px, 4800, 0);
            var jpg = ForeignImage.ToJpeg(bmp, 0);
            var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(jpg), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0];
            Check("Bildgröße", dec.PixelWidth + "x" + dec.PixelHeight, "1024x512");
            Check("Hochkant-Foto gedreht", System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(ForeignImage.ToJpeg(bmp, 90)), 0, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames[0].PixelHeight.ToString(), "1024");
            lock (calls) calls.Clear();
            Check("Fenster Bild", await w.TestImageAsync(jpg), "Nacht ergänzt. | 1girl, red dress, night, blorptag");
            var sent = JsonNode.Parse(calls[0].Body)!["messages"]![1]!["content"]!;
            Check("Bild in der Anfrage", sent[1]!["image_url"]!["url"]!.ToString() == "data:image/jpeg;base64," + Convert.ToBase64String(jpg) ? "ja" : "nein", "ja");
            await Task.Delay(300);
            MainWindow.SaveWindowShot(w, Path.Combine(dir, "bild-zu-prompt.png"));
            reply = """{"choices":[{"message":{"content":"{\"tags\":\"1boy, hat\",\"text\":\"\",\"notes\":\"\"}"}}]}""";
            await w.TestImageAsync(jpg); w.TestBack();
            Check("Vorheriger Vorschlag mit seinen Hinweisen", w.TestNew + " | " + w.TestChanges, "1girl, red dress, night, blorptag | ⚠ Keine Danbooru-Tags: blorptag");
            w.TestForward(); Check("Nächster Vorschlag", w.TestNew + " | " + w.TestChanges, "1boy, hat | ");
            w.TestBack();
            w.TestAppend();
            Check("Angehängt", cur, "1girl, red dress, night, blorptag");
            w.Close();
        }
        catch (Exception ex) { sb.AppendLine("FEHLER " + ex); ok = false; }
        finally { try { srv.Stop(); File.Delete(keyFile); } catch { } }
        sb.AppendLine(ok ? "ALLES OK" : "FEHLER");
        File.WriteAllText(Path.Combine(dir, "llm-test.txt"), sb.ToString());
    }

    private static int FreePort()
    {
        var l = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p;
    }
}
