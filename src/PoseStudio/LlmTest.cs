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
