using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using PoseStudio.Swarm;

namespace PoseStudio;

public partial class MainWindow
{
    /// <summary>Testmodus --video-test: Video-Logik prüfen, Videofenster/Ergebnisliste/Player als Bilder speichern, optional ein echter Lauf.
    /// Arbeitet in einem eigenen Ergebnisordner und speichert keine Einstellungen.</summary>
    /// <param name="sampleVideo">Vorhandenes mp4 für Kachel und Player.</param>
    /// <param name="sampleImage">Bild, aus dem das Video entstehen soll.</param>
    internal async Task<string> VideoTestAsync(string dir, string sampleImage, string? sampleVideo, bool live)
    {
        var log = new System.Text.StringBuilder(); bool allOk = true;
        void Check(string what, bool ok, string got = "") { log.AppendLine($"{(ok ? "ok    " : "FEHLER")} {what}{(got != "" ? ": " + got : "")}"); allOk &= ok; }

        // ---------------- Logik (SwarmCore)
        var h3 = VideoModels.MiniMaxH3; var wan5 = VideoModels.Wan22Small;
        Check("H3 3 s → 73 Bilder", h3.FramesFor(3) == 73, h3.FramesFor(3).ToString());
        Check("H3 5 s → 124 Bilder", h3.FramesFor(5) == 124, h3.FramesFor(5).ToString());
        Check("H3 15 s → 362 Bilder (Maximum)", h3.FramesFor(15) == 362 && h3.FramesFor(40) == 362, h3.FramesFor(15).ToString());
        Check("Wan 2.2 5B 5 s → 121 Bilder", wan5.FramesFor(5) == 121, wan5.FramesFor(5).ToString());
        Check("Familie minimax-h3", VideoModels.FamilyOf("minimax-h3") == h3);
        Check("Familie wan-2_2-ti2v-5b", VideoModels.FamilyOf("wan-2_2-ti2v-5b") == wan5);
        Check("Familie wan-2_1-image2video-14b", VideoModels.FamilyOf("wan-2_1-image2video-14b") == VideoModels.Wan);
        Check("kein Video: anima", VideoModels.FamilyOf("anima") == null);
        Check("kein Video: minimax-h3/lora", VideoModels.FamilyOf("minimax-h3/lora") == null);
        Check("kein Video: H3 Image", VideoModels.FamilyOf("minimax-h3-image") == null);
        Check("Turbo 4step v13", VideoModels.TurboSteps("MiniMaxH3/minimax_h3_fl2v_turbo_4step_v13_768p_comfyui_bf16.safetensors") == 4);
        Check("Turbo 8step", VideoModels.TurboSteps("MiniMaxH3/minimax_h3_fl2v_turbo_8step_v12_768p_comfyui_bf16.safetensors") == 8);
        Check("keine Turbo-LoRA", VideoModels.TurboSteps("Anima-Styles/FauxRetro Anima V1") == null);
        var (sw1, sh1) = VideoRequest.SizeFor(960, 1712, 544);
        Check("Größe 960×1712 @544", (sw1, sh1) == (544, 960), $"{sw1}×{sh1}");
        var (sw2, sh2) = VideoRequest.SizeFor(832, 1216, 544);
        Check("Größe 832×1216 @544", (sw2, sh2) == (544, 800), $"{sw2}×{sh2}");
        var (sw3, sh3) = VideoRequest.SizeFor(1344, 768, 720);
        Check("Größe quer 1344×768 @720", sh3 == 704 || sh3 == 736, $"{sw3}×{sh3}");

        var mH3 = new SwarmModel("Video/minimax_h3_fl2va_pruned_int8_convrot.safetensors", "", null, null, "minimax-h3", "minimax-h3");
        var mWan = new SwarmModel("Video/wan22_ti2v_5B_fp16.safetensors", "", null, null, "wan-2_2-ti2v-5b", "wan-22-5b");
        var mImg = new SwarmModel("Anima/tanemoanima_v30.safetensors", "", null, null, "anima", "anima");
        var l4 = new SwarmModel("MiniMaxH3/minimax_h3_fl2v_turbo_4step_v13_768p_comfyui_bf16.safetensors", "", null, null, "minimax-h3/lora");
        var l8 = new SwarmModel("MiniMaxH3/minimax_h3_fl2v_turbo_8step_v12_768p_comfyui_bf16.safetensors", "", null, null, "minimax-h3/lora");
        var lRef = new SwarmModel("MiniMaxH3/minimax_h3_ref2v_turbo_4step_v10_768p_comfyui_bf16.safetensors", "", null, null, "minimax-h3/lora");
        var lAnima = new SwarmModel("Anima-Styles/FauxRetro Anima V1.safetensors", "", null, null, "anima/lora");
        var loras = new List<SwarmModel> { lAnima, l8, lRef, l4 };
        Check("Videomodelle aus der Liste", VideoModels.VideoModelsOf(new[] { mImg, mH3, mWan }).Count == 2);
        Check("Standard-Turbo für H3 FL2VA = 4step fl2v", VideoModels.DefaultTurbo(mH3, loras) == l4, VideoModels.DefaultTurbo(mH3, loras)?.Name ?? "-");
        Check("keine Turbo-LoRA für Wan 5B", VideoModels.DefaultTurbo(mWan, loras) == null);
        Check("LoRAs zu H3 ohne Anima-LoRA", !VideoModels.LorasFor(mH3, loras).Contains(lAnima) && VideoModels.LorasFor(mH3, loras).Count == 3);

        var req = new VideoRequest { Prompt = "She waves.", Model = mH3, Lora = l4, Seconds = 3, ShortSide = 544, Sound = "soft breeze", ImageModel = "Anima/tanemoanima_v30" };
        var p = req.Build("data:image/png;base64,AAA", 544, 800, "data:image/png;base64,BBB");
        Check("Parameter: videomodel", p["videomodel"]?.ToString() == "Video/minimax_h3_fl2va_pruned_int8_convrot");
        Check("Parameter: Turbo → 4 Schritte, CFG 1", p["videosteps"]?.GetValue<int>() == 4 && p["videocfg"]?.GetValue<double>() == 1.0);
        Check("Parameter: 73 Bilder, 24 fps", p["videoframes"]?.GetValue<int>() == 73 && p["videofps"]?.GetValue<int>() == 24);
        Check("Parameter: Creativity 0 + Endbild", p["initimagecreativity"]?.GetValue<int>() == 0 && p["videoendimage"]?.ToString() == "data:image/png;base64,BBB");
        string fp = p["prompt"]!.ToString();
        Check("Prompt: Ton + LoRA nur fürs Video", fp.Contains("overall_soundscape: soft breeze") && fp.EndsWith("<video> <lora:" + l4.Name + ">"), fp.Replace("\n", " ⏎ "));
        var silent = new VideoRequest { Prompt = "x", Model = mH3, WithSound = false, ImageModel = "a" };
        Check("Prompt ohne Ton", silent.FullPrompt().Contains("silence"));
        var wanReq = new VideoRequest { Prompt = "x", Model = mWan, Seconds = 5, ImageModel = "a" };
        var pw = wanReq.Build("data:,", 480, 864, null);
        Check("Wan: 20 Schritte, CFG 3.5, kein Ton, kein Endbild", pw["videosteps"]?.GetValue<int>() == 20 && pw["videocfg"]?.GetValue<double>() == 3.5
              && !pw.ContainsKey("audiosilentprefixduration") && !pw.ContainsKey("videoendimage") && !wanReq.FullPrompt().Contains("soundscape"));
        Check("Dateiendung .mp4", ResultStore.ExtensionOf("View/local/raw/2026-12-19/x.mp4?a=1") == ".mp4");
        Check("IsVideo", ResultStore.IsVideo(@"C:\a\b.mp4") && !ResultStore.IsVideo(@"C:\a\b.png"));
        Check("Aufräumen kennt Videos", ResultPrune.IsResultImage("swarm_1.mp4") && !ResultPrune.IsResultImage("swarm_1.mp4.poster"));

        // ---------------- Oberfläche
        string results = Path.Combine(dir, "ergebnisse");
        if (Directory.Exists(results)) Directory.Delete(results, true);
        Directory.CreateDirectory(results);
        SwarmWindow.OutputOverride = results;
        _noSaveOnClose = true;
        WindowStartupLocation = WindowStartupLocation.Manual; ShowActivated = false; ShowInTaskbar = false; Left = -20000; Top = 0;
        Show();
        var sw = new SwarmWindow(_swarmSettings, this) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, ShowActivated = false, Width = 1500, Height = 950 };
        sw.Show();
        sw.LoadResultsNow();
        string img = Path.Combine(results, "swarm_test_bild" + Path.GetExtension(sampleImage));
        File.Copy(sampleImage, img, true);
        var sent = new JsonObject { ["prompt"] = "1girl, kimono", ["model"] = "Anima/tanemoanima_v30" };
        if (sampleVideo != null && File.Exists(sampleVideo))
        {
            string vid = Path.Combine(results, "swarm_test_video.mp4");
            File.Copy(sampleVideo, vid, true);
            File.WriteAllBytes(ResultStore.PosterOf(vid), VideoWindow.Encode(VideoWindow.FitTo(sampleImage, 544, 960), true));
            sw.AddStoredForTest(vid, "▶ Video 5.2 s · minimax_h3 · 544×960 · 4 Schritte · Ton", sent);
        }
        sw.AddStoredForTest(img, "Testbild · Seed 777", sent);
        await Task.Delay(1500);
        var imgItem = sw.ResultForTest(0);
        Check("Bild-Kachel ist Bild", imgItem.IsImage && !imgItem.IsVideo);
        if (sampleVideo != null)
        {
            var vItem = sw.ResultForTest(1);
            Check("Video-Kachel: IsVideo, Standbild geladen", vItem.IsVideo && vItem.Image != null && vItem.VideoMark == Visibility.Visible);
        }
        MainWindow.SaveWindowShot(sw, Path.Combine(dir, "liste.png"));

        // Nebenfenster frei (ohne Owner), schließen aber mit dem öffnenden Fenster
        var opener = new Window { WindowStartupLocation = WindowStartupLocation.Manual, Left = 100, Top = 100, Width = 400, Height = 300, ShowActivated = false };
        opener.Show();
        var child = new Window { WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 200, Height = 100, ShowActivated = false };
        child.ShowFree(opener);
        await Task.Delay(200);
        bool free = child.Owner == null && child.ShowInTaskbar && Math.Abs(child.Left - 200) < 30 && Math.Abs(child.Top - 200) < 30;
        bool childClosed = false; child.Closed += (_, _) => childClosed = true;
        opener.Close();
        Check("Nebenfenster ohne Owner, mittig, schließt mit", free && childClosed, $"Owner={child.Owner}, Left={child.Left}");

        // maximierter Öffner: mittig auf SEINEM Bildschirm, nicht größer als der Bildschirm (Bildfenster 1300×900)
        var opMax = new Window { WindowStartupLocation = WindowStartupLocation.Manual, Left = 100, Top = 100, Width = 400, Height = 300, ShowActivated = false };
        opMax.Show(); opMax.WindowState = WindowState.Maximized;
        await Task.Delay(200);
        var scr = FreeWindow.ScreenOf(opMax);
        var big = new Window { WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 1300, Height = 900, ShowActivated = false };
        big.ShowFree(opMax);
        await Task.Delay(300);
        double cx = big.Left + big.ActualWidth / 2, cy = big.Top + big.ActualHeight / 2;
        bool onScreen = big.Left >= scr.Left - 1 && big.Top >= scr.Top - 1 && big.Left + big.ActualWidth <= scr.Right + 1 && big.Top + big.ActualHeight <= scr.Bottom + 1
                        && Math.Abs(cx - (scr.Left + scr.Width / 2)) < 30 && Math.Abs(cy - (scr.Top + scr.Height / 2)) < 30;
        string bigInfo = $"Bildschirm={scr}, Fenster={big.Left:0},{big.Top:0} {big.ActualWidth:0}×{big.ActualHeight:0}";
        opMax.Close();
        Check("Nebenfenster über maximiertem Fenster: mittig auf dessen Bildschirm", onScreen, bigInfo);

        JsonObject? submitted = null; string? what = null; byte[]? poster = null;
        var vw = sw.OpenVideoWindowForTest(imgItem, new List<SwarmModel> { mImg, mWan, mH3 }, loras, async (pp, ww, ps, _) => { submitted = pp; what = ww; poster = ps; await Task.CompletedTask; });
        vw.WindowStartupLocation = WindowStartupLocation.Manual; vw.Left = -20000;
        await Task.Delay(800);
        vw.TestSet("She smiles and waves at the camera.", 3, 544);
        await Task.Delay(300);
        log.AppendLine("       Videofenster: " + vw.TestState());
        Check("Videofenster: H3 + 4-Step-Turbo vorgewählt", vw.TestState().Contains("minimax_h3") && vw.TestState().Contains("4step"));
        vw.TestTypeSeconds("3,2");
        Check("Zahlenfeld Länge: 3,2 s", vw.TestState().Contains("Länge=3.2") || vw.TestState().Contains("Länge=3,2"), vw.TestState());
        vw.TestTypeSeconds("99");
        Check("Zahlenfeld Länge: begrenzt auf 15 s (H3)", vw.TestState().Contains("Länge=15,"), vw.TestState());
        vw.TestTypeSeconds("3");
        MainWindow.SaveWindowShot(vw, Path.Combine(dir, "videofenster.png"));
        var bmp = new System.Windows.Media.Imaging.BitmapImage(new Uri(sampleImage));
        var (expW, expH) = VideoRequest.SizeFor(bmp.PixelWidth, bmp.PixelHeight, 544, 32);
        await vw.TestGo();
        Check("Videofenster: Auftrag gebaut", submitted != null && poster is { Length: > 1000 } && submitted["videoframes"]?.GetValue<int>() == 73
              && (submitted["width"]?.GetValue<int>(), submitted["height"]?.GetValue<int>()) == ((int?)expW, (int?)expH), what ?? "-");

        if (sampleVideo != null)
        {
            var player = sw.OpenPlayerForTest(sw.ResultForTest(1));
            player.WindowStartupLocation = WindowStartupLocation.Manual; player.Left = -20000;
            for (int i = 0; i < 30 && !player.Opened && player.Failure == null; i++) await Task.Delay(500);   // Öffnen dauert unterschiedlich lange
            log.AppendLine($"       Player: geöffnet={player.Opened}, Fehler={player.Failure ?? "-"} (Windows Server ohne Media Foundation kann nicht abspielen)");
            Check("Player zeigt Video oder Hinweis", player.Opened || player.Failure != null);
            MainWindow.SaveWindowShot(player, Path.Combine(dir, "player.png"));
            player.Close();
        }

        if (live)
        {
            string r = await sw.LiveVideoTestAsync(imgItem, "integrated_multimodal_description: [Shot 1] Anime style. She smiles and gently waves at the camera, her hair sways in a soft breeze. The camera slowly pushes in.", 2, 480);
            log.AppendLine(r); allOk &= r.StartsWith("ok");
            await Task.Delay(1500);   // Kachel erst neu zeichnen lassen
            MainWindow.SaveWindowShot(sw, Path.Combine(dir, "liste-nach-live.png"));
        }
        sw.Close();
        log.AppendLine(allOk ? "ALLES OK" : "FEHLER GEFUNDEN");
        return log.ToString();
    }
}
