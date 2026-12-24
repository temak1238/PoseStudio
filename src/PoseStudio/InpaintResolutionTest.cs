using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PoseStudio.Swarm;

namespace PoseStudio;

/// <summary>Testmodus --inpaint-res-test &lt;bild&gt; &lt;ordner&gt; [swarm-url] [modell]: Auswahl „Auflösung“ im Bearbeiter – Rechengrößen,
/// mitwachsende Maske; mit Adresse ein echter 2×-Lauf (außerhalb der Maske darf nur hochskaliert sein).</summary>
internal static class InpaintResolutionTest
{
    public static async Task RunAsync(string image, string dir, string? url, string? model)
    {
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder(); bool ok = true;
        void Check(string what, string got, string want) { sb.AppendLine($"{(got == want ? "ok    " : "FEHLER")} {what}: {got}" + (got == want ? "" : $"   (erwartet: {want})")); ok &= got == want; }
        try
        {
            JsonObject Base() => new() { ["prompt"] = "1girl", ["model"] = "x", ["refinerupscalemethod"] = "model-4xOpscaler_anime.pt", ["refinerupscale"] = 2, ["segmenttargetresolution"] = "1x1" };
            string Show(JsonObject p) => $"{p["width"]}x{p["height"]} Rand {p["maskshrinkgrow"]} Ziel {p["segmenttargetresolution"] ?? "-"} Faktor {p[Inpaint.UpscaleKey] ?? "-"} {p[Inpaint.UpscaleModelKey] ?? "-"}";
            JsonObject B(int w, int h, (int, int, int, int) box, bool fine, double k) => Inpaint.Build(Base(), "data:a,b", "data:a,c", w, h, box, new Inpaint.Options { Fine = fine, Scale = k });
            var face = (255, 230, 320, 320);
            Check("Normal", Show(B(832, 1216, face, false, 1)), "832x1216 Rand 160 Ziel - Faktor - -");
            Check("Fein, kleine Stelle", Show(B(832, 1216, face, true, 1)), "832x1216 Rand 160 Ziel - Faktor - -");
            Check("Fein, kleine Stelle: Hinweis", Inpaint.FineNote(B(832, 1216, face, true, 1), new() { Fine = true }) != "" ? "ja" : "nein", "ja");
            Check("Bild 2×: 1:1 gerechnet", Show(B(832, 1216, face, true, 2)), "1664x2432 Rand 320 Ziel 1280x1280 Faktor 2 4xOpscaler_anime.pt");
            Check("Fein, großes Bild: gedeckelt", Show(B(2048, 2048, (200, 200, 1500, 1500), true, 1)), "2048x2048 Rand 512 Ziel 1536x1536 Faktor - -");
            Check("Fein, Querformat", Inpaint.TargetResolution((100, 100, 1600, 700), 2400, 1300, 100)!.Value.ToString(), "(1792, 896)");
            Check("Zu groß", (Inpaint.ScaleProblem(2432, 1664, 2) != null) + " " + (Inpaint.ScaleProblem(2432, 1664, 1.5) != null), "True False");
            Check("Unterschrift", Inpaint.Caption(new() { Fine = true, Scale = 1.5 }) + " | " + Inpaint.Caption(new() { Fine = true }), "Inpaint, Stärke 0,75, Umgebung 2×, Bild 1,5× | Inpaint, Stärke 0,75, Umgebung 2×, fein");
            var rf = new SwarmSettings().BuildRefine(B(832, 1216, face, true, 2), 1, resultImage: "data:x");
            Check("Nachbessern danach ohne Reste", string.Join(",", rf.Select(k => k.Key).Where(k => k.StartsWith("posestudio") || k.StartsWith("mask") || k == "segmenttargetresolution")), "");
            var ups = new[] { "4xUltrasharp.pt", "4xOpscaler_anime.pt", "RealESRGAN_x4plus_anime_6B.pth" };
            Check("Upscaler", SwarmClient.PickUpscaler(ups, null) + " " + SwarmClient.PickUpscaler(ups, "4xultrasharp.pt") + " " + (SwarmClient.PickUpscaler(Array.Empty<string>(), "x") ?? "-"), "RealESRGAN_x4plus_anime_6B.pth 4xUltrasharp.pt -");

            // Fenster
            Theme.Apply("Dunkel");
            var baseP = new JsonObject { ["prompt"] = "1girl, black hair, brown eyes, smile, serafuku, cherry blossoms", ["negativeprompt"] = "worst quality", ["model"] = model ?? "Anima/IllustrijN", ["steps"] = 24, ["cfgscale"] = 4.5 };
            var w = new InpaintWindow(image, baseP, (_, _, _, done) => done(Array.Empty<SwarmResultItem>())) { Left = -20000, Top = 0, WindowStartupLocation = System.Windows.WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
            w.Show(); await Task.Delay(600);
            w.TestStrokeAt(0.42, 0.32, 0.58, 0.32, 200);
            w.TestResolution = 3;
            var job = w.BuildJob(out var problem) ?? throw new InvalidOperationException(problem);
            sb.AppendLine("       Auftrag: " + Show(job.P) + ", " + Inpaint.Caption(job.O));
            await Task.Delay(300);
            MainWindow.SaveWindowShot(w, Path.Combine(dir, "bearbeiter-aufloesung.png"));
            var before = MaskOf(w);
            string big;
            if (url != null)
            {
                job.P["donotsave"] = true;
                using var c = new SwarmClient(url);
                var stats = new List<string>();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var res = await c.GenerateAsync(job.P, new Sync(p => { if (p.Status != null && !stats.Contains(p.Status)) stats.Add(p.Status); }), CancellationToken.None);
                sb.AppendLine($"       Server: {sw.Elapsed.TotalSeconds:F0} s, Status: {string.Join(" / ", stats)}");
                big = Path.Combine(dir, "ergebnis-2x.png");
                File.WriteAllBytes(big, await c.DownloadAsync(res[0].Path));
                Check("Gespeicherte Parameter behalten das Originalbild", job.P["initimage"]!.ToString().Length < 6_000_000 && job.P.ContainsKey(Inpaint.UpscaleKey) ? "ja" : "nein", "ja");
                // Vergleich mit dem reinen Hochskalieren
                string init = job.P["initimage"]!.ToString();
                int W = (int)job.P["width"]!, H = (int)job.P["height"]!;
                var (a, aw, ah) = Px(await c.UpscaleAsync(init[(init.IndexOf(',') + 1)..], W, H, null));
                var (b, bw, bh) = Px(File.ReadAllBytes(big));
                Check("Größe", $"{bw}x{bh}", $"{W}x{H}");
                long din = 0, dout = 0, nin = 0, nout = 0; int max = 0;
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        int i = (y * W + x) * 4, d = Math.Max(Math.Abs(a[i] - b[i]), Math.Max(Math.Abs(a[i + 1] - b[i + 1]), Math.Abs(a[i + 2] - b[i + 2])));
                        var (m, mw, mh) = before; int mx = x * mw / W, my = y * mh / H;
                        bool inside = m[my * mw + mx] > 8;
                        bool near = false;   // Übergangszone (Weichzeichnung) nicht werten
                        if (!inside) for (int dy = -20; dy <= 20 && !near; dy += 10) for (int dx = -20; dx <= 20; dx += 10) { int qx = mx + dx, qy = my + dy; if (qx >= 0 && qy >= 0 && qx < mw && qy < mh && m[qy * mw + qx] > 8) { near = true; break; } }
                        if (inside) { din += d; nin++; } else if (!near) { dout += d; nout++; max = Math.Max(max, d); }
                    }
                sb.AppendLine($"       Abweichung vom reinen Hochskalieren: innen {din / (double)nin:F1}, außen {dout / (double)nout:F3} (max {max})");
                Check("Außen unverändert, innen neu", (max <= 2) + " " + (din / (double)nin > 2), "True True");
            }
            else
            {
                big = Path.Combine(dir, "gross.png");
                var bmp = new TransformedBitmap(new BitmapImage(new Uri(image)), new ScaleTransform(2, 2));
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp)); using var fs = File.Create(big); enc.Save(fs);
            }
            // auf dem Ergebnis weiterarbeiten
            w.TestUse(big);
            var after = MaskOf(w);
            var b0 = Inpaint.MaskBox(before.Item1, before.Item2, before.Item3)!.Value; var b1 = Inpaint.MaskBox(after.Item1, after.Item2, after.Item3)!.Value;
            bool grown = Math.Abs(b1.X - 2 * b0.X) <= 3 && Math.Abs(b1.Y - 2 * b0.Y) <= 3 && Math.Abs(b1.W - 2 * b0.W) <= 5 && Math.Abs(b1.H - 2 * b0.H) <= 5;
            sb.AppendLine($"       Maske vorher {b0}, nachher {b1}");
            Check("Maske wächst mit, Auflösung springt auf Fein", grown + " " + w.TestResolution, "True 1");
            w.TestUse(image);
            var back = MaskOf(w); var b2 = Inpaint.MaskBox(back.Item1, back.Item2, back.Item3)!.Value;
            Check("Zurück aufs kleine Bild", Math.Abs(b2.X - b0.X) <= 2 && Math.Abs(b2.W - b0.W) <= 3 ? "ja" : b2.ToString(), "ja");
            w.Close();
        }
        catch (Exception ex) { sb.AppendLine("FEHLER " + ex); ok = false; }
        sb.AppendLine(ok ? "ALLES OK" : "FEHLER");
        File.WriteAllText(Path.Combine(dir, "aufloesung.txt"), sb.ToString());
    }

    private sealed class Sync(Action<SwarmProgress> a) : IProgress<SwarmProgress> { public void Report(SwarmProgress value) => a(value); }

    private static (byte[], int, int) MaskOf(InpaintWindow w)
    {
        var m = new FormatConvertedBitmap(w.RenderMask(), PixelFormats.Gray8, null, 0);
        var px = new byte[m.PixelWidth * m.PixelHeight]; m.CopyPixels(px, m.PixelWidth, 0);
        return (px, m.PixelWidth, m.PixelHeight);
    }

    private static (byte[], int, int) Px(byte[] data)
    {
        var f = new FormatConvertedBitmap(BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0], PixelFormats.Bgra32, null, 0);
        var px = new byte[f.PixelWidth * f.PixelHeight * 4]; f.CopyPixels(px, f.PixelWidth * 4, 0);
        return (px, f.PixelWidth, f.PixelHeight);
    }
}
