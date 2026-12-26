using P3 = PoseStudio.Geometry.Point3D;
using V3 = PoseStudio.Geometry.Vector3D;
using System.IO;
using System.Windows;
using PoseStudio.Model;
using PoseStudio.Rendering;
using PoseStudio.Detection;

namespace PoseStudio;

public partial class App : Application
{
    private static System.Windows.Media.Imaging.BitmapSource LoadBmp(byte[] data)
    {
        var bi = new System.Windows.Media.Imaging.BitmapImage();
        bi.BeginInit(); bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bi.StreamSource = new MemoryStream(data); bi.EndInit(); bi.Freeze();
        return bi;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        PowerThrottling.OptOut();
        Swarm.LlmKeyFile.Register();
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Pose Studio – Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        // Testmodus: rendert alle Vorlagen als JPG und beendet sich (für Entwicklung/Prüfung).
        if (e.Args.Length >= 2 && e.Args[0] == "--selftest")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SelfTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--make-icon")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            IconMaker.Write(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--uitest-library")
        {
            // Hauptfenster erzeugen, aber nicht anzeigen und nicht schließen (keine Einstellungen schreiben)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var mw = new MainWindow();
            File.WriteAllText(e.Args[1], mw.SelfTestApplyLibrary());
            Environment.Exit(0);
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--uitest-hair")
        {
            // Fehler in die Datei schreiben statt als Meldungsfenster (sonst hängt der unsichtbare Test)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { var mw = new MainWindow(); File.WriteAllText(e.Args[1], mw.SelfTestHair()); }
            catch (Exception ex) { File.WriteAllText(e.Args[1], "FEHLER: " + ex); }
            Environment.Exit(0);
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--ik")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            IkTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--detect")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            DetectTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--rtmw3d")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Rtmw3dTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--photos")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            PhotosTest(e.Args[1], e.Args[2]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 5 && e.Args[0] == "--render-control")
        {
            // --render-control <datei.png> <breite> <höhe> [Pose]: 3D-Pose-Bild einer Anime-Figur (für Tests)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var rm = new Mannequin(); rm.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
            rm.SetPose(Presets.All.First(p => p.Name == (e.Args.Length > 5 ? e.Args[5] : "Sprung – Beine gespreizt")).ToPose()); rm.GroundToFloor();
            int rw = int.Parse(e.Args[2]), rh = int.Parse(e.Args[3]);
            var rp = rm.PelvisWorld;
            var rc = new OrbitCamera { Yaw = 10, Pitch = 5, Distance = 3.6, Target = new P3(rp.X, (rm.ComputeMinY() + rm.ComputeMaxY()) / 2, rp.Z) };
            SceneFactory.SavePng(SceneFactory.RenderControl(new[] { rm }, rc, SceneFactory.ControlMode.Pose3D, rw, rh), e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--video-test")
        {
            // --video-test <ordner> <bild> [video.mp4] [live]: Video-Logik, Videofenster, Kachel und Player prüfen (Bilder + video-test.txt);
            // „live“ = zusätzlich ein echter 2-s-Lauf über SwarmUI (Adresse aus den Einstellungen). Speichert keine Einstellungen.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Directory.CreateDirectory(e.Args[1]);
            var mw = new MainWindow();
            Dispatcher.InvokeAsync(async () =>
            {
                string r;
                try { r = await mw.VideoTestAsync(e.Args[1], e.Args[2], e.Args.Length > 3 && e.Args[3] != "live" ? e.Args[3] : null, e.Args.Contains("live")); }
                catch (Exception ex) { r = "FEHLER " + ex; }
                File.WriteAllText(Path.Combine(e.Args[1], "video-test.txt"), r);
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--endpose-render")
        {
            // --endpose-render <ordner> [Startpose] [Endpose]: gleiche Szene/Kamera in zwei Posen für Video-Machbarkeitstest
            // (je Pose: <name>-init.png mit Kulisse, <name>-ctl.png für anima_3dpose, <name>-alpha.png Figur transparent)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            string dir = e.Args[1]; Directory.CreateDirectory(dir);
            const int ew = 832, eh = 1216;
            OrbitCamera? ecam = null;
            foreach (var (name, pose) in new[] { ("start", e.Args.Length > 2 ? e.Args[2] : "Hände hinter dem Rücken"), ("ende", e.Args.Length > 3 ? e.Args[3] : "Winken") })
            {
                var em = new Mannequin(); em.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
                em.SetPose(Presets.All.First(p => p.Name == pose).ToPose()); em.GroundToFloor();
                if (ecam == null)
                {
                    var ep = em.PelvisWorld;
                    ecam = new OrbitCamera { Yaw = 12, Pitch = 6, Distance = 3.4, Target = new P3(ep.X, (em.ComputeMinY() + em.ComputeMaxY()) / 2, ep.Z) };
                }
                var opts = new SceneOptions { Floor = true, Shadow = true, ShadowResolution = 2048, Set = new SetSettings { Type = SetType.Room, Color = "#C9D3DC", Floor = "Wood" } };
                SceneFactory.SavePng(SceneFactory.Render(em, ecam, opts, ew, eh), Path.Combine(dir, $"{name}-init.png"));
                SceneFactory.SavePng(SceneFactory.RenderControl(new[] { em }, ecam, SceneFactory.ControlMode.Pose3D, ew, eh), Path.Combine(dir, $"{name}-ctl.png"));
                SceneFactory.SavePng(SceneFactory.Render(em, ecam, new SceneOptions { Background = System.Windows.Media.Colors.Transparent, Transparent = true, Floor = false, Shadow = false, ShadowResolution = 512 }, ew, eh), Path.Combine(dir, $"{name}-alpha.png"));
            }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--swarm-cn")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () => { await SwarmCnTest(e.Args[1], e.Args[2], e.Args.Length > 3 ? e.Args[3] : "Sprung – Beine gespreizt", e.Args.Length > 4 ? double.Parse(e.Args[4], System.Globalization.CultureInfo.InvariantCulture) : 1.0); Shutdown(); });
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--noise-swarm")
        {
            // --noise-swarm <ordner> <url> [creativity]: gleiche Szene/Seed mit verschiedenen Rauscharten durch SwarmUI
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () => { await NoiseSwarmTest(e.Args[1], e.Args[2], e.Args.Length > 3 ? double.Parse(e.Args[3], System.Globalization.CultureInfo.InvariantCulture) : 0.7, e.Args.Length > 4 ? e.Args[4] : null); Shutdown(); });
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--lora-tags")   // Bericht: wie die Tags jeder LoRA gruppiert werden (nur lesen)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    using var c = new Swarm.SwarmClient(e.Args[1]);
                    await c.ConnectAsync();
                    var db = Swarm.BooruTags.Default!;
                    foreach (var m in (await c.ListModelsAsync("LoRA")).OrderBy(m => m.Name))
                    {
                        var (tags, descs) = Swarm.LoraTags.Parse(m.Trigger);
                        var (g, junk) = db.Group(tags, descs.Count);
                        sb.AppendLine($"## {m.Name} ({tags.Count} Tags, {descs.Count} Beschr.)");
                        foreach (var (t, l) in g) sb.AppendLine($"  {t}: {string.Join(" | ", l.Take(12))}{(l.Count > 12 ? $" … (+{l.Count - 12})" : "")}");
                        if (junk.Count > 0) sb.AppendLine($"  RESTE: {string.Join(" | ", junk.Take(15))}{(junk.Count > 15 ? $" … (+{junk.Count - 15})" : "")}");
                    }
                }
                catch (Exception ex) { sb.AppendLine("FEHLER " + ex); }
                File.WriteAllText(e.Args[2], sb.ToString());
                Shutdown();
            });
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--swarm-test")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () => { await SwarmTest(e.Args[1], e.Args[2]); Shutdown(); });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--bust")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            BustTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--shape")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ShapeTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--look")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            LookTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--perf")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            PerfTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--seat")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SeatTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--clothes")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ClothesTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--hair")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            HairTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--neck")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            NeckTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--mh-build")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { File.WriteAllText(e.Args[2] + ".log", MhAsset.Build(e.Args[1], e.Args[2])); }
            catch (Exception ex) { File.WriteAllText(e.Args[2] + ".log", "FEHLER: " + ex); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--mh-clothes")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { File.WriteAllText(e.Args[2] + ".log", MhCloth.Build(e.Args[1], e.Args[2])); }
            catch (Exception ex) { File.WriteAllText(e.Args[2] + ".log", "FEHLER: " + ex); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--mh-poses")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { File.WriteAllText(e.Args[2] + ".log", MhPoses.Build(e.Args[1], e.Args[2])); }
            catch (Exception ex) { File.WriteAllText(e.Args[2] + ".log", "FEHLER: " + ex); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 4 && e.Args[0] == "--mh-pose-test")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { MhPoseTest(e.Args[1], e.Args[2], int.Parse(e.Args[3])); }
            catch (Exception ex) { Directory.CreateDirectory(e.Args[2]); File.WriteAllText(Path.Combine(e.Args[2], "fehler.txt"), ex.ToString()); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--real-hair")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { RealHairTest(e.Args[1]); }
            catch (Exception ex) { Directory.CreateDirectory(e.Args[1]); File.WriteAllText(Path.Combine(e.Args[1], "fehler.txt"), ex.ToString()); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--real-shape")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { RealShapeTest(e.Args[1]); }
            catch (Exception ex) { Directory.CreateDirectory(e.Args[1]); File.WriteAllText(Path.Combine(e.Args[1], "fehler.txt"), ex.ToString()); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--real-clothes")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { RealClothesTest(e.Args[1]); }
            catch (Exception ex) { Directory.CreateDirectory(e.Args[1]); File.WriteAllText(Path.Combine(e.Args[1], "fehler.txt"), ex.ToString()); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--update-profile")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { UpdateProfile.Run(e.Args[1]); }
            catch (Exception ex) { Directory.CreateDirectory(e.Args[1]); File.WriteAllText(Path.Combine(e.Args[1], "fehler.txt"), ex.ToString()); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--drag-fuzz")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { DragFuzzTest.Run(e.Args[1]); }
            catch (Exception ex) { Directory.CreateDirectory(e.Args[1]); File.WriteAllText(Path.Combine(e.Args[1], "fehler.txt"), ex.ToString()); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--gl-compare")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { GlCompareTest.Run(e.Args[1]); }
            catch (Exception ex) { Directory.CreateDirectory(e.Args[1]); File.WriteAllText(Path.Combine(e.Args[1], "fehler.txt"), ex.ToString()); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--real")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try { RealTest(e.Args[1]); }
            catch (Exception ex) { Directory.CreateDirectory(e.Args[1]); File.WriteAllText(Path.Combine(e.Args[1], "fehler.txt"), ex.ToString()); }
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--set-sheet")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            FigureSheetTest.Sets(e.Args[1], e.Args[2..]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--hair-sheet")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            FigureSheetTest.Hair(e.Args[1], e.Args[2..]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--cel-sheet")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            FigureSheetTest.Cel(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--figure-sheet")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            FigureSheetTest.Run(e.Args[1], e.Args[2..]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--smooth")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SmoothTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--anime")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            AnimeTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--pelvis")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            PelvisTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--hands")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            foreach (var st in new[] { FigureStyle.Male, FigureStyle.Female, FigureStyle.Mannequin }) HandsTest(e.Args[1], st);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--sitting")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SittingTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--controlnet")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            ControlNetTest(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--props")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            PropSheet(e.Args[1], e.Args.Length >= 3 ? e.Args[2] : "Male");
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--sets")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SetSheet(e.Args[1]);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--pose-review")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            PoseReview(e.Args[1], e.Args.Length >= 3 ? int.Parse(e.Args[2]) : 0);
            Shutdown();
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--presets")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            PresetSheet(e.Args[1], e.Args.Length >= 3 ? e.Args[2] : "Male");
            Shutdown();
            return;
        }

        if (e.Args.Length >= 4 && e.Args[0] == "--scene-shot")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var sw = new MainWindow();
            Dispatcher.InvokeAsync(async () =>
            {
                try { await sw.SceneShotAsync(e.Args[1], e.Args[2], e.Args[3].Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(), e.Args.Length > 4 ? double.Parse(e.Args[4], System.Globalization.CultureInfo.InvariantCulture) : 150, e.Args.Contains("cel")); }
                catch (Exception ex) { Directory.CreateDirectory(e.Args[1]); File.WriteAllText(Path.Combine(e.Args[1], "FEHLER.txt"), ex.ToString()); }
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--view-shot")
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var vw = new MainWindow();
            Dispatcher.InvokeAsync(async () =>
            {
                try { await vw.ViewShotAsync(e.Args[1]); }
                catch (Exception ex) { Directory.CreateDirectory(e.Args[1]); File.WriteAllText(Path.Combine(e.Args[1], "FEHLER.txt"), ex.ToString()); }
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--theme-shot")
        {
            // --theme-shot <ordner> <Hell|Dunkel|Klassisch>: Fenster im gewählten Design als PNG (außerhalb des Bildschirms, ohne Einstellungen zu schreiben)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Theme.Apply(e.Args[2]); Theme.Locked = true;
            var mw = new MainWindow();
            Dispatcher.InvokeAsync(async () =>
            {
                try { await mw.ThemeShotAsync(e.Args[1], e.Args[2]); }
                catch (Exception ex) { File.WriteAllText(Path.Combine(e.Args[1], "FEHLER.txt"), ex.ToString()); }
                Environment.Exit(0);   // ohne Closing-Handler, damit nichts gespeichert wird
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--details-shot")
        {
            // --details-shot <png> [Hell|Dunkel] [ergebnisordner]: Details-Fenster zum neuesten Ergebnis als Bild (nichts wird gespeichert)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (e.Args.Length >= 4) Swarm.SwarmWindow.OutputOverride = e.Args[3];
            if (e.Args.Length >= 3) { Theme.Apply(e.Args[2]); Theme.Locked = true; }
            var mw = new MainWindow();
            Dispatcher.InvokeAsync(async () =>
            {
                try { await mw.DetailsShotAsync(e.Args[1]); }
                catch (Exception ex) { File.WriteAllText(e.Args[1] + ".txt", ex.ToString()); }
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--swarm-perf")
        {
            // --swarm-perf <datei>: SwarmUI-Fenster mit den echten Einstellungen öffnen und messen, wie lange es dauert und wie lange
            // die Oberfläche hängt (nichts wird gespeichert)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var mw = new MainWindow();
            Dispatcher.InvokeAsync(async () =>
            {
                string r;
                if (e.Args.Length >= 3) Swarm.SwarmWindow.OutputOverride = e.Args[2];   // optional: Ergebnisordner zum Messen
                try { r = await mw.SwarmPerfAsync(); } catch (Exception ex) { r = "FEHLER " + ex; }
                File.WriteAllText(e.Args[1], r);
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--folder-test")
        {
            // --folder-test <ausgabe.txt>: Zielordner je PC, Übernahme der Einträge anderer PCs beim Speichern (nur Temp-Datei)
            string tmpDir = Path.Combine(Path.GetTempPath(), "PoseStudioFolderTest");
            Directory.CreateDirectory(tmpDir);
            AppSettings.FileOverride = Path.Combine(tmpDir, "settings.json");
            File.Delete(AppSettings.FileOverride);
            var log = new System.Text.StringBuilder();
            string me = Environment.MachineName;
            // alte Datei ohne Einträge, Ordner gibt es hier nicht → Standard
            File.WriteAllText(AppSettings.FileOverride, System.Text.Json.JsonSerializer.Serialize(new { OutputFolder = @"Q:\gibtsnicht", FilePrefix = "alt" }));
            var a = AppSettings.Load();
            log.AppendLine($"fremder Ordner → {a.OutputFolderHere()} ok={a.OutputFolderHere() == AppSettings.DefaultOutputFolder && a.FilePrefix == "alt"}");
            // alte Datei, Ordner existiert → übernehmen
            File.WriteAllText(AppSettings.FileOverride, System.Text.Json.JsonSerializer.Serialize(new { OutputFolder = tmpDir }));
            a = AppSettings.Load();
            log.AppendLine($"vorhandener Ordner ok={a.OutputFolderHere() == tmpDir}");
            // dieser PC speichert, ein anderer PC hat inzwischen seinen Eintrag in die Datei geschrieben
            a.SetOutputFolderHere(@"C:\Hier");
            var b = AppSettings.Load(); b.OutputFolders["ANDERER-PC"] = @"E:\Dort"; b.Save();
            a.Save();
            var c = AppSettings.Load();
            log.AppendLine($"nach Speichern: hier={c.OutputFolderHere()} anderer={c.OutputFolders.GetValueOrDefault("anderer-pc")} ok={c.OutputFolderHere() == @"C:\Hier" && c.OutputFolders.GetValueOrDefault("ANDERER-PC") == @"E:\Dort"}");
            // Eintrag eines anderen PCs bestimmt hier nichts
            c.OutputFolders.Remove(me); c.OutputFolder = @"E:\Dort";
            log.AppendLine($"nur anderer PC eingetragen ok={c.OutputFolderHere() == AppSettings.DefaultOutputFolder || Directory.Exists(@"E:\Dort")}");
            Directory.Delete(tmpDir, true);
            File.WriteAllText(e.Args[1], log.ToString());
            Environment.Exit(0);
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--paths-test")
        {
            // --paths-test <ausgabe.txt>: Ablageort der Daten (normal / portabel) und was davon geladen wird
            var st = AppSettings.Load();
            File.WriteAllText(e.Args[1], $"Portabel {AppPaths.IsPortable}\nEinstellungen {AppPaths.SettingsFile}\nVorlagen {AppPaths.TemplatesDir}\nCache {AppPaths.CacheDir}\nGeladen: Ausgabeordner {st.OutputFolder}, Prefix {st.FilePrefix}");
            Environment.Exit(0);
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--segment-persist-test")
        {
            // --segment-persist-test <swarm-url> <ausgabe.txt>: Refiner-LoRAs über Schließen/Speichern/Laden prüfen (ohne %APPDATA% zu schreiben)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                string r;
                try { var mw = new MainWindow(); r = await Swarm.SwarmWindow.TestSegmentPersistenceAsync(mw, e.Args[1]); }
                catch (Exception ex) { r = "FEHLER: " + ex; }
                File.WriteAllText(e.Args[2], r);
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--llm-test")
        {
            // --llm-test <ordner>: „Prompt verbessern“ gegen einen nachgebauten Server prüfen (ohne Internet, ohne Benutzerprofil)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () => { await LlmTest.RunAsync(e.Args[1]); Environment.Exit(0); });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--anima-blocks-test")
        {
            // --anima-blocks-test <ausgabe.txt> [swarm-url]: Blockzahl-Schätzung und Tausch der Anima-Kopien prüfen; mit Adresse auch gegen die Listen des Servers (ohne zu generieren)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                var sb = new System.Text.StringBuilder(); bool ok = true;
                try
                {
                    void Check(string what, string got, string want) { sb.AppendLine($"{(got == want ? "ok    " : "FEHLER")} {what}: {got}"); ok &= got == want; }
                    Check("Gem-2.9B", Swarm.AnimaBlocks.Guess("Anima/Anima-Gem-2.9B-v3.safetensors").ToString(), "40");
                    Check("flatDeltaMix38BQwen0", Swarm.AnimaBlocks.Guess("Anima/flatDeltaMix38BQwen0_deltaFlatv1.safetensors").ToString(), "52");
                    Check("ASTX (2.9B nur im Titel)", Swarm.AnimaBlocks.Guess("Anima/ASTX Anima Flex-Turbo_4.2T.safetensors").ToString(), "28");
                    Check("Ordner 2.9B zählt nicht", Swarm.AnimaBlocks.Guess("Anima-2.9B/IllustrijN").ToString(), "28");
                    Check("v12.9beta", Swarm.AnimaBlocks.Guess("x_v12.9beta").ToString(), "28");
                    Check("BaseName", Swarm.AnimaBlocks.BaseName("Anima-Styles/FauxRetro Anima V1-3.8B.safetensors"), "Anima-Styles/FauxRetro Anima V1.safetensors");
                    Check("StripCopies", Swarm.AnimaBlocks.StripCopies("a <lora:Anima/x-2.9B:0.8> b <lora:y-3.8B>"), "a <lora:Anima/x:0.8> b <lora:y>");

                    Swarm.SwarmModel M(string name, string fam = "anima") => new(name + ".safetensors", "", null, null, fam, fam);
                    var loras = new List<Swarm.SwarmModel> { M("S/Retro"), M("S/Retro-2.9B"), M("S/Retro-3.8B"), M("S/Ohne"), M("Illu/Sdxl", "stable-diffusion-xl-v1-base") };
                    var cns = new List<Swarm.SwarmModel> { M("anima_3dpose_6200"), M("anima_3dpose_6200-2.9B") };
                    System.Text.Json.Nodes.JsonObject P() => new()
                    {
                        ["model"] = "Anima/Gem", ["loras"] = new System.Text.Json.Nodes.JsonArray("S/Retro", "S/Ohne", "Illu/Sdxl"),
                        ["prompt"] = "x <segment:face> <lora:S/Retro:0.7> y", ["controlnetmodel"] = "anima_3dpose_6200.safetensors",
                    };
                    var p = P(); var notes = Swarm.AnimaBlocks.Adapt(p, 40, loras, cns);
                    Check("40: loras", p["loras"]!.ToJsonString(), "[\"S/Retro-2.9B\",\"S/Ohne\",\"Illu/Sdxl\"]");
                    Check("40: Prompt-LoRA", p["prompt"]!.ToString(), "x <segment:face> <lora:S/Retro-2.9B:0.7> y");
                    Check("40: ControlNet", p["controlnetmodel"]!.ToString(), "anima_3dpose_6200-2.9B.safetensors");
                    Check("40: Hinweis nur für Anima-LoRA ohne Kopie", notes.Count == 1 && notes[0].Contains("Ohne") && !notes[0].Contains("Sdxl") ? "ja" : string.Join(" | ", notes), "ja");
                    var again = Swarm.AnimaBlocks.Adapt(p, 40, loras, cns);
                    Check("40: zweimal angewandt unverändert", p["loras"]!.ToJsonString(), "[\"S/Retro-2.9B\",\"S/Ohne\",\"Illu/Sdxl\"]");
                    p = P(); notes = Swarm.AnimaBlocks.Adapt(p, 52, loras, cns);
                    Check("52: loras", p["loras"]!.ToJsonString(), "[\"S/Retro-3.8B\",\"S/Ohne\",\"Illu/Sdxl\"]");
                    Check("52: ControlNet ohne Kopie bleibt + Hinweis", p["controlnetmodel"] + " " + notes.Count, "anima_3dpose_6200.safetensors 2");
                    var back = new System.Text.Json.Nodes.JsonObject { ["loras"] = "S/Retro-2.9B, S/Ohne", ["controlnetmodel"] = "anima_3dpose_6200-2.9B", ["prompt"] = "<lora:S/Retro-3.8B:1>" };
                    notes = Swarm.AnimaBlocks.Adapt(back, 28, loras, cns);
                    Check("28: zurück zum Original", back["loras"] + " | " + back["controlnetmodel"] + " | " + back["prompt"] + " | " + notes.Count, "S/Retro,S/Ohne | anima_3dpose_6200 | <lora:S/Retro:1> | 0");
                    var gem = M("Anima/Gem-Valkyr"); var ov = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Anima/Gem-Valkyr"] = 40 };
                    Check("Einstellung schlägt Schätzung", Swarm.AnimaBlocks.Of(gem, ov) + "/" + Swarm.AnimaBlocks.Of(gem, null), "40/28");
                    Check("FromKeys Anima", Swarm.AnimaBlocks.FromKeys(new[] { "net.blocks.0.x.weight", "net.blocks.39.y.weight", "net.llm_adapter.blocks.5.z", "lllite_conditioning1.resblocks.3.w" }).ToString()!, "40");
                    Check("FromKeys SDXL", (Swarm.AnimaBlocks.FromKeys(new[] { "model.diffusion_model.input_blocks.4.1.transformer_blocks.0.attn1.weight" }) ?? -1).ToString(), "-1");
                    Check("ausgelesen schlägt Name, Einstellung schlägt beides", Swarm.AnimaBlocks.Of(gem, null, _ => 52) + "/" + Swarm.AnimaBlocks.Of(gem, ov, _ => 52), "52/40");
                    Check("Nicht-Anima immer 28", Swarm.AnimaBlocks.Of(M("SDXL/x-2.9B", "stable-diffusion-xl-v1-base"), null).ToString(), "28");

                    var st = new Swarm.SwarmSettings();
                    st.ImportFrom(new System.Text.Json.Nodes.JsonObject { ["prompt"] = "a <lora:S/Retro-2.9B:0.5>", ["model"] = "Anima/Gem", ["loras"] = new System.Text.Json.Nodes.JsonArray("S/Retro-3.8B") }, null);
                    Check("Übernehmen: Kopien als Original", st.Loras[0].Name + " | " + st.Prompt, "S/Retro | a <lora:S/Retro:0.5>");
                    st.ModelBlocks["Anima/Valkyr"] = 40;
                    var prof = st.CloneProfile(); prof.ModelBlocks["Anima/X"] = 52; st.ApplyProfile(prof);
                    Check("Profil ändert Blöcke nicht", string.Join(",", st.ModelBlocks.Select(kv => kv.Key + "=" + kv.Value)), "Anima/Valkyr=40");

                    if (e.Args.Length > 2)
                    {
                        using var c = new Swarm.SwarmClient(e.Args[2]);
                        var models = await c.ListModelsAsync("Stable-Diffusion"); var ll = await c.ListModelsAsync("LoRA"); var cl = await c.ListModelsAsync("ControlNet");
                        Check("Server: Kopien nicht in der LoRA-Auswahl", ll.Any(l => Swarm.AnimaBlocks.IsCopy(l.Name)) ? "ja" : "nein", "nein");
                        Check("Server: Kopien nicht in der ControlNet-Auswahl", cl.Any(l => Swarm.AnimaBlocks.IsCopy(l.Name)) ? "ja" : "nein", "nein");
                        var swd = System.Diagnostics.Stopwatch.StartNew();
                        await c.DetectAllBlocksAsync();
                        sb.AppendLine($"       Blockzahl ausgelesen in {swd.ElapsedMilliseconds} ms:");
                        foreach (var m in models.Where(m => m.Family == "anima")) sb.AppendLine($"       {m.Name}: {c.BlocksOf(m.Id)} Blöcke (ausgelesen {c.Detected(m)?.ToString() ?? "-"}, Name {Swarm.AnimaBlocks.Guess(m.Name)})");
                        Check("Server: Valkyr ausgelesen", c.BlocksOf("Anima/Valkyr-Anima-V0_02-B_00001_").ToString(), "40");
                        Check("Server: ASTX ausgelesen", c.BlocksOf("Anima/ASTX Anima Flex-Turbo_4.2T").ToString(), "28");
                        var lp = new System.Text.Json.Nodes.JsonObject { ["model"] = "Anima/Anima-Gem-2.9B-v3", ["loras"] = new System.Text.Json.Nodes.JsonArray("Anima-Styles/FauxRetro Anima V1"), ["controlnetmodel"] = "anima_3dpose_6200" };
                        var ln = c.AdaptBlocks(lp);
                        Check("Server: Gem → Kopien", lp["loras"]![0] + " | " + lp["controlnetmodel"], "Anima-Styles/FauxRetro Anima V1-2.9B | anima_3dpose_6200-2.9B");
                        lp["model"] = "Anima/flatDeltaMix38BQwen0_deltaFlatv1"; c.AdaptBlocks(lp);
                        Check("Server: Flat → 3.8B", lp["loras"]![0] + " | " + lp["controlnetmodel"], "Anima-Styles/FauxRetro Anima V1-3.8B | anima_3dpose_6200-3.8B");
                        lp["model"] = "Anima/IllustrijN"; c.AdaptBlocks(lp);
                        Check("Server: Illustrij → Original", lp["loras"]![0] + " | " + lp["controlnetmodel"], "Anima-Styles/FauxRetro Anima V1 | anima_3dpose_6200");
                    }
                }
                catch (Exception ex) { sb.AppendLine("FEHLER " + ex); ok = false; }
                sb.AppendLine(ok ? "ALLES OK" : "FEHLER");
                File.WriteAllText(e.Args[1], sb.ToString());
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--turbo-test")
        {
            // --turbo-test <ausgabe.txt> [swarm-url]: Turbo-Erkennung und Nachbesser-Parameter prüfen; mit Adresse auch die Modelle des Servers
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                var sb = new System.Text.StringBuilder(); bool ok = true;
                try
                {
                    void Check(string what, bool got, bool want) { sb.AppendLine($"{(got == want ? "ok    " : "FEHLER")} {what}: {got}"); ok &= got == want; }
                    Check("animaV5turbo", Swarm.TurboModels.IsTurbo("Anima/One obsession_animaV5turbo.safetensors"), true);
                    Check("nonturboghostmangoV2", Swarm.TurboModels.IsTurbo("Anima/nonturboghostmangoV2.safetensors", "", "removed the baked in turbo lora from the merge setting: CFG:3-6 steps 30-40"), false);
                    Check("Beschreibung CFG 1", Swarm.TurboModels.IsTurbo("x", "", "Fast Generation CFG 1 Steps under 20"), true);
                    Check("Beschreibung CFG 1 und CFG 4-6", Swarm.TurboModels.IsTurbo("Anima/anima-aesthetic-v1.1", "Anima", "Anima-Turbo: Use at CFG 1 and 8-12 steps. Base: CFG 4-6."), false);
                    Check("Beschreibung CFG Scale: 1,2-1,8", Swarm.TurboModels.IsTurbo("x", "", "Sampling Steps: 8-15, CFG Scale: 1,2-1,8"), true);
                    Check("Ordner Anima_Turbo", Swarm.TurboModels.IsTurbo("Anima_Turbo/GhostbubblemangoV2.safetensors", "", "CFG:1-3"), true);
                    Check("Beschreibung CFG 1.5-3", Swarm.TurboModels.IsTurbo("x", "", "CFG 1.5-3, steps 25"), false);
                    Check("Beschreibung CFG 1-2", Swarm.TurboModels.IsTurbo("x", "", "cfg: 1-2"), true);
                    Check("Lightning", Swarm.TurboModels.IsTurbo("SDXL/juggernaut_lightning"), true);
                    Check("IllustrijN", Swarm.TurboModels.IsTurbo("Anima/IllustrijN", "Illustrij", "illustrated story telling"), false);
                    Check("HyperRealism", Swarm.TurboModels.IsTurbo("SDXL/HyperRealism_v3"), false);

                    var s = new Swarm.SwarmSettings();
                    Check("Turbo-Option standardmäßig aus", s.RefineTurboAuto, false);
                    var sent = new System.Text.Json.Nodes.JsonObject { ["model"] = "Anima/One obsession_animaV5turbo", ["cfgscale"] = 4.0, ["steps"] = 30 };
                    var p = s.BuildRefine(sent, 5, null, Swarm.TurboModels.Lookup(Array.Empty<Swarm.SwarmModel>()));
                    Check("Turbo-Option aus: keine Turbo-Werte", p.ContainsKey("refinersteps") || p.ContainsKey("refinercfgscale"), false);
                    s.RefineTurboAuto = true;
                    p = s.BuildRefine(sent, 5, null, Swarm.TurboModels.Lookup(Array.Empty<Swarm.SwarmModel>()));
                    Check("Turbo-Bild: refinersteps 8, CFG 3", p["refinersteps"]?.ToString() == "8" && p["refinercfgscale"]?.ToString() == "3", true);
                    sb.AppendLine("  Hinweis: " + s.RefineTurboNote(p));
                    s.RefinerSteps = 12; p = s.BuildRefine(sent, 5, null, Swarm.TurboModels.Lookup(Array.Empty<Swarm.SwarmModel>()));
                    Check("eigene Schritte bleiben", p["refinersteps"]?.ToString() == "12" && p["refinercfgscale"]?.ToString() == "3", true);
                    s.RefinerSteps = 0; s.RefinerModel = "Anima/IllustrijN"; p = s.BuildRefine(sent, 5, null, Swarm.TurboModels.Lookup(Array.Empty<Swarm.SwarmModel>()));
                    Check("anderes Nachbesser-Modell: keine Turbo-Werte", p.ContainsKey("refinersteps") || p.ContainsKey("refinercfgscale"), false);
                    s.RefinerModel = ""; sent["model"] = "Anima/IllustrijN"; p = s.BuildRefine(sent, 5, null, Swarm.TurboModels.Lookup(Array.Empty<Swarm.SwarmModel>()));
                    Check("normales Bild: keine Turbo-Werte", p.ContainsKey("refinersteps") || p.ContainsKey("refinercfgscale"), false);
                    Check("Kacheln standardmäßig an", p["refinerdotiling"]?.GetValue<bool>() == true, true);
                    var loaded = System.Text.Json.JsonSerializer.Deserialize<Swarm.SwarmSettings>("{}")!;
                    Check("alte Einstellungen ohne Feld: Kacheln an", loaded.RefinerTiling, true);
                    s.RefinerTiling = false; sent["refinerdotiling"] = true; p = s.BuildRefine(sent, 5);
                    Check("Kacheln aus: Parameter fehlt", p.ContainsKey("refinerdotiling"), false);

                    if (e.Args.Length >= 3)
                    {
                        var c = new Swarm.SwarmClient(e.Args[2]);
                        var models = await c.ListModelsAsync("Stable-Diffusion");
                        sb.AppendLine($"Server: {models.Count} Modelle, davon Turbo:");
                        foreach (var m in models.Where(Swarm.TurboModels.IsTurbo)) sb.AppendLine("  " + m.Name);
                    }
                }
                catch (Exception ex) { sb.AppendLine("FEHLER: " + ex); ok = false; }
                sb.AppendLine(ok ? "ALLES OK" : "FEHLGESCHLAGEN");
                File.WriteAllText(e.Args[1], sb.ToString());
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--inpaint-open")
        {
            // --inpaint-open <bild>: nur das Inpaint-Fenster öffnen (zum Ansehen, ohne Server)
            Theme.Apply("Dunkel");
            var iw = new Swarm.InpaintWindow(e.Args[1], new System.Text.Json.Nodes.JsonObject { ["prompt"] = "1girl" }, (_, _, _, done) => done(Array.Empty<Swarm.SwarmResultItem>()));
            MainWindow = iw;
            iw.Show();
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--inpaint-res-test")
        {
            // --inpaint-res-test <bild> <ordner> [swarm-url] [modell]: Auswahl „Auflösung“ im Bearbeiter; mit Adresse ein echter 2×-Lauf
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () => { await InpaintResolutionTest.RunAsync(e.Args[1], e.Args[2], e.Args.Length > 3 ? e.Args[3] : null, e.Args.Length > 4 ? e.Args[4] : null); Environment.Exit(0); });
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--inpaint-test")
        {
            // --inpaint-test <bild> <ausgabe.txt> [swarm-url] [modell]: Inpaint-Fenster bedienen (Maske, Rahmen, Parameter, Rückgängig);
            // mit Adresse zusätzlich ein echter Durchlauf: Ergebnis in Originalgröße, außerhalb der Maske unverändert, innen verändert
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                var sb = new System.Text.StringBuilder();
                try
                {
                    Theme.Apply("Dunkel");
                    var baseP = new System.Text.Json.Nodes.JsonObject
                    {
                        ["prompt"] = "1girl, rainbow hair, beach <segment:face> detailed face", ["negativeprompt"] = "worst quality, lowres",
                        ["model"] = e.Args.Length >= 5 ? e.Args[4] : "Illustrious/JANKUTrainedNoobaiRouwei_v50.safetensors",
                        ["steps"] = 20, ["cfgscale"] = 5, ["controlnetmodel"] = "x", ["refinerupscale"] = 2,
                    };
                    Swarm.InpaintWindow.EnqueueJob none = (_, _, _, done) => done(Array.Empty<Swarm.SwarmResultItem>());
                    var w = new Swarm.InpaintWindow(e.Args[1], baseP, none);
                    w.Show();
                    await Task.Delay(800);
                    sb.Append(w.SelfTest());
                    sb.Append(w.ToolTest());
                    {
                        // Bild einfügen in einem eigenen Fenster (das Testfenster bleibt für die übrigen Prüfungen unverändert)
                        var wp = new Swarm.InpaintWindow(e.Args[1], baseP, none);
                        wp.Show();
                        await Task.Delay(500);
                        sb.Append(wp.PasteTest(Path.Combine(Path.GetTempPath(), "posestudio-paste-test")));
                        wp.Close();
                    }
                    {
                        var wd = new Swarm.InpaintWindow(e.Args[1], baseP, none);
                        wd.Show();
                        await Task.Delay(500);
                        sb.Append(wd.ExtendDragTest(Path.ChangeExtension(e.Args[2], null) + ".erweitern-ziehen.png"));
                        wd.Close();
                    }
                    sb.Append(Swarm.InpaintWindow.ForeignTest(Path.Combine(Path.GetTempPath(), "posestudio-foreign-test")));
                    // Segment-Block und ControlNet/Refiner fallen weg
                    var job = w.BuildJob(out _)!.Value;
                    bool clean = !job.P["prompt"]!.ToString().Contains("<segment") && !job.P.ContainsKey("controlnetmodel") && !job.P.ContainsKey("refinerupscale");
                    sb.AppendLine($"Segment/ControlNet/Refiner entfernt: {clean}" + (clean ? "" : " FEHLER"));
                    if (e.Args.Length >= 4)
                    {
                        var c = new Swarm.SwarmClient(e.Args[3]);
                        await c.ConnectAsync();
                        job.P["images"] = 1;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var res = await c.GenerateAsync(job.P, null, CancellationToken.None);
                        var bytes = await c.DownloadAsync(res[0].Path);
                        string outPng = Path.ChangeExtension(e.Args[2], ".png");
                        File.WriteAllBytes(outPng, bytes);
                        var a = Swarm.InpaintWindow.Gray(LoadBmp(File.ReadAllBytes(e.Args[1])));
                        var bmpB = LoadBmp(bytes); var b = Swarm.InpaintWindow.Gray(bmpB);
                        var src = LoadBmp(File.ReadAllBytes(e.Args[1]));
                        var m = Swarm.InpaintWindow.Gray(w.RenderMask());
                        bool same = bmpB.PixelWidth == src.PixelWidth && bmpB.PixelHeight == src.PixelHeight;
                        sb.AppendLine($"Ergebnis {bmpB.PixelWidth}×{bmpB.PixelHeight} in {sw.Elapsed.TotalSeconds:F0} s" + (same ? "" : " FEHLER (Größe)"));
                        if (same)
                        {
                            // Abstand zur Maske grob über die Maske selbst: innen = Maske > 200, außen = weit weg (Maske 0 und 80 px Rand)
                            int W = src.PixelWidth, H = src.PixelHeight; double din = 0, dout = 0; int nin = 0, nout = 0;
                            var box = Swarm.Inpaint.MaskBox(m, W, H)!.Value;
                            for (int y = 0; y < H; y += 2) for (int x = 0; x < W; x += 2)
                            {
                                int i = y * W + x; double d = Math.Abs(a[i] - b[i]);
                                if (m[i] > 200) { din += d; nin++; }
                                else if (x < box.X - 80 || x > box.X + box.W + 80 || y < box.Y - 80 || y > box.Y + box.H + 80) { dout += d; nout++; }
                            }
                            double mi = din / Math.Max(1, nin), mo = dout / Math.Max(1, nout);
                            sb.AppendLine($"Abweichung innen {mi:F1}, außen {mo:F2}" + (mo < 3 && mi > mo * 2 ? "" : " FEHLER"));
                        }
                        // Nachbessern eines bearbeiteten Bildes: das ganze fertige Bild, nicht nur der Maskenausschnitt
                        var rs = new Swarm.SwarmSettings { RefinerUpscale = 1, RefinerControl = 0.3 };
                        string resUrl = (bytes[0] == 0x89 ? "data:image/png;base64," : "data:image/jpeg;base64,") + Convert.ToBase64String(bytes);
                        var rp = rs.BuildRefine(job.P, long.Parse(job.P["seed"]!.ToString()), null, null, resUrl);
                        bool rclean = !rp.ContainsKey("maskimage") && !rp.ContainsKey("maskshrinkgrow") && rp["initimagecreativity"]!.ToString() == "0" && rp["initimage"]!.ToString() == resUrl;
                        sb.AppendLine($"Nachbessern-Parameter ohne Maske, Init = Ergebnis: {rclean}" + (rclean ? "" : " FEHLER"));
                        bool threw = false;
                        try { rs.BuildRefine(job.P, 1); } catch (InvalidOperationException) { threw = true; }
                        sb.AppendLine($"Ohne Bilddatei abgelehnt: {threw}" + (threw ? "" : " FEHLER"));
                        sw.Restart();
                        var r2 = await c.GenerateAsync(rp, null, CancellationToken.None);
                        var refined = await c.DownloadAsync(r2[0].Path);
                        File.WriteAllBytes(Path.ChangeExtension(e.Args[2], ".refined.png"), refined);
                        var bmpR = LoadBmp(refined);
                        if (bmpR.PixelWidth == bmpB.PixelWidth && bmpR.PixelHeight == bmpB.PixelHeight)
                        {
                            var g = Swarm.InpaintWindow.Gray(bmpR);
                            int W = bmpR.PixelWidth, H = bmpR.PixelHeight; var box = Swarm.Inpaint.MaskBox(m, W, H)!.Value;
                            double dout = 0; int nout = 0;
                            for (int y = 0; y < H; y += 2) for (int x = 0; x < W; x += 2)
                                if (x < box.X - 600 || x > box.X + box.W + 600 || y < box.Y - 600 || y > box.Y + box.H + 600) { dout += Math.Abs(g[y * W + x] - b[y * W + x]); nout++; }
                            double mo = dout / Math.Max(1, nout);
                            // ganz weit weg von der Maske muss sich auch etwas tun (Refiner über das ganze Bild), aber das Bild bleibt erkennbar
                            sb.AppendLine($"Nachgebessert {W}×{H} in {sw.Elapsed.TotalSeconds:F0} s, Abweichung fern der Maske {mo:F2}"
                                          + (nout == 0 ? " (Bild zu klein für die Prüfung)" : mo > 0.5 && mo < 40 ? "" : " FEHLER"));
                        }
                        else sb.AppendLine($"Nachgebessert {bmpR.PixelWidth}×{bmpR.PixelHeight} FEHLER (Größe)");
                    }
                    // Bild erweitern (Outpaint)
                    sb.Append(w.ExtendTest(Path.ChangeExtension(e.Args[2], null)));
                    if (e.Args.Length >= 4 && w.ExtendKeep is { } keep)
                    {
                        var c = new Swarm.SwarmClient(e.Args[3]);
                        await c.ConnectAsync();
                        w.TestPrompt(e.Args.Length >= 6 ? e.Args[5] : "1girl, purple hair, black turtleneck sweater, white flowers, blossoms, outdoors, garden", false);
                        var ej = w.BuildJob(out _)!.Value;
                        ej.P["images"] = 1;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var res = await c.GenerateAsync(ej.P, null, CancellationToken.None);
                        var bytes = await c.DownloadAsync(res[0].Path);
                        File.WriteAllBytes(Path.ChangeExtension(e.Args[2], ".extended.png"), bytes);
                        var canvas = LoadBmp(File.ReadAllBytes(w.CurrentImagePath));
                        var got = LoadBmp(bytes);
                        if (got.PixelWidth == canvas.PixelWidth && got.PixelHeight == canvas.PixelHeight)
                        {
                            var a = Swarm.InpaintWindow.Gray(canvas); var b = Swarm.InpaintWindow.Gray(got);
                            int W = got.PixelWidth, H = got.PixelHeight; double dk = 0, dn = 0; int nk = 0, nn = 0;
                            for (int y = 0; y < H; y += 2) for (int x = 0; x < W; x += 2)
                            {
                                int i = y * W + x; double d = Math.Abs(a[i] - b[i]);
                                if (keep.Contains(x, y)) { if (x > keep.X + 40 && x < keep.Right - 40) { dk += d; nk++; } }
                                else { dn += d; nn++; }
                            }
                            double mk = dk / Math.Max(1, nk), mn = dn / Math.Max(1, nn);
                            sb.AppendLine($"Erweitert {W}×{H} in {sw.Elapsed.TotalSeconds:F0} s, Abweichung Original {mk:F2}, neuer Rand {mn:F1}" + (mk < 3 && mn > 5 ? "" : " FEHLER"));
                        }
                        else sb.AppendLine($"Erweitert {got.PixelWidth}×{got.PixelHeight} FEHLER (Größe, erwartet {canvas.PixelWidth}×{canvas.PixelHeight})");
                    }
                    w.Close();
                    if (e.Args.Length >= 4)
                    {
                        // ganzer Weg über das SwarmUI-Fenster (Warteschlange, Ergebnisliste, Ergebnisse im Inpaint-Fenster)
                        Swarm.SwarmWindow.OutputOverride = Path.Combine(Path.GetTempPath(), "posestudio-inpaint-test");
                        var app = new AppSettings(); app.Swarm.Url = e.Args[3];
                        var swarmWin = new Swarm.SwarmWindow(app.Swarm, new MainWindow()) { ShowActivated = false };
                        swarmWin.Show();
                        sb.AppendLine(await swarmWin.TestInpaintAsync(e.Args[1], baseP));
                        swarmWin.Close();
                    }
                }
                catch (Exception ex) { sb.AppendLine("FEHLER: " + ex); }
                File.WriteAllText(e.Args[2], sb.ToString());
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 4 && e.Args[0] == "--extend-live")
        {
            // --extend-live <bild> <ordner> <swarm-url>: Bild mit den eigenen Bilddaten (Modell, Prompt) erweitern – 16:9 mittig,
            // 16:9 frei gezogen (Bild links unten, ringsum +25 %)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                string dir = e.Args[2];
                Directory.CreateDirectory(dir);
                var sb = new System.Text.StringBuilder();
                try
                {
                    Theme.Apply("Dunkel");
                    var baseP = Swarm.ImageMeta.Read(File.ReadAllBytes(e.Args[1])) ?? throw new InvalidOperationException("Bild hat keine SwarmUI-Daten.");
                    sb.AppendLine($"Modell {baseP["model"]}, Prompt {baseP["prompt"]}");
                    var c = new Swarm.SwarmClient(e.Args[3]);
                    await c.ConnectAsync();
                    foreach (var (tag, fx, fy, extra, noPeople, seed) in new[] { ("ohne-haken-11", 0.15, 1.0, 0.25, false, 11L), ("mit-haken-11", 0.15, 1.0, 0.25, true, 11L),
                                                                                 ("ohne-haken-22", 0.15, 1.0, 0.25, false, 22L), ("mit-haken-22", 0.15, 1.0, 0.25, true, 22L) })
                    {
                        Swarm.InpaintWindow.EnqueueJob none = (_, _, _, done) => done(Array.Empty<Swarm.SwarmResultItem>());
                        var w = new Swarm.InpaintWindow(e.Args[1], baseP, none);
                        w.Show();
                        await Task.Delay(600);
                        var plan = w.ApplyExtendAt(Swarm.Outpaint.Formats[0], fx, fy, extra);
                        w.TestNoPeople(noPeople);
                        File.Copy(w.CurrentImagePath, Path.Combine(dir, $"vorher-{tag}.png"), true);
                        var job = w.BuildJob(out _)!.Value;
                        job.P["images"] = 1;
                        job.P["seed"] = seed;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var res = await c.GenerateAsync(job.P, null, CancellationToken.None);
                        File.WriteAllBytes(Path.Combine(dir, $"nachher-{tag}.png"), await c.DownloadAsync(res[0].Path));
                        sb.AppendLine($"  Negativ: {job.P["negativeprompt"]}");
                        sb.AppendLine($"{tag}: {plan.CanvasW}×{plan.CanvasH}, Bild bei {plan.X},{plan.Y} – {sw.Elapsed.TotalSeconds:F0} s");
                        w.Close();
                    }
                }
                catch (Exception ex) { sb.AppendLine("FEHLER: " + ex); }
                File.WriteAllText(Path.Combine(dir, "ergebnis.txt"), sb.ToString());
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 5 && e.Args[0] == "--paste-live")
        {
            // --paste-live <bild> <png> <ordner> <swarm-url>: PNG einfügen, mit „Übergang“ und „Ganzes Objekt“ je ein echtes Bild
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                string dir = e.Args[3];
                Directory.CreateDirectory(dir);
                var sb = new System.Text.StringBuilder();
                try
                {
                    Theme.Apply("Dunkel");
                    var meta = Swarm.ImageMeta.Read(File.ReadAllBytes(e.Args[1]));
                    var baseP = meta ?? new System.Text.Json.Nodes.JsonObject { ["prompt"] = "1girl, city street", ["model"] = "Illustrious/JANKUTrainedNoobaiRouwei_v50.safetensors", ["steps"] = 24, ["cfgscale"] = 5 };
                    var c = new Swarm.SwarmClient(e.Args[4]);
                    await c.ConnectAsync();
                    foreach (bool whole in new[] { false, true })
                    {
                        Swarm.InpaintWindow.EnqueueJob none = (_, _, _, done) => done(Array.Empty<Swarm.SwarmResultItem>());
                        var w = new Swarm.InpaintWindow(e.Args[1], baseP, none);
                        w.Show();
                        await Task.Delay(600);
                        string tag = whole ? "ganz" : "rand";
                        w.TestPlacePaste(e.Args[2], 0.08, 0.12, 0.9, whole, whole ? null : Path.Combine(dir, "fenster-einfuegen.png"));
                        File.Copy(w.CurrentImagePath, Path.Combine(dir, $"vorher-{tag}.png"), true);
                        var job = w.BuildJob(out var problem)!.Value;
                        job.P["images"] = 1;
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var res = await c.GenerateAsync(job.P, null, CancellationToken.None);
                        File.WriteAllBytes(Path.Combine(dir, $"nachher-{tag}.png"), await c.DownloadAsync(res[0].Path));
                        sb.AppendLine($"{tag}: {Swarm.Inpaint.Caption(job.O)} – {sw.Elapsed.TotalSeconds:F0} s");
                        w.Close();
                    }
                }
                catch (Exception ex) { sb.AppendLine("FEHLER: " + ex); }
                File.WriteAllText(Path.Combine(dir, "ergebnis.txt"), sb.ToString());
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--sheet-test")
        {
            // --sheet-test <ordner> [swarm-url]: Character Sheet – drei Figuren (vorne, seitlich, hinten), gleicher Charakter; mit Adresse echte Bilder
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                string dir = e.Args[1];
                Directory.CreateDirectory(dir);
                var sb = new System.Text.StringBuilder();
                try
                {
                    var mw = new MainWindow();
                    mw.Show();
                    await Task.Delay(1500);
                    while (mw.FigureCount < 3) { mw.TestAddFigure(); await Task.Delay(300); }
                    mw.TestTurnFigure(1, 90); mw.TestTurnFigure(2, 180);
                    Swarm.ISwarmScene sc = mw;
                    int w = 1216, h = 832;
                    var pose = sc.RenderControl(w, h, false); var reg = sc.RenderControl(w, h, true); var init = sc.RenderInit(w, h, -1);
                    Rendering.SceneFactory.SavePng(pose, Path.Combine(dir, "pose.png")); Rendering.SceneFactory.SavePng(init, Path.Combine(dir, "init.png"));
                    var px = new int[w * h];
                    new System.Windows.Media.Imaging.FormatConvertedBitmap(reg, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(px, w * 4, 0);
                    var regions = Swarm.FigureRegions.Detect(px, w, h, mw.FigureCount);
                    var views = sc.FigureViews();
                    sb.AppendLine("Ansichten: " + string.Join(" | ", regions.Select(r => $"Figur {r.Figure + 1} {Swarm.FigureRegions.GermanLocation(regions, r.Figure)}: {views[r.Figure]}")));
                    bool vOk = views.Length >= 3 && views[0] == "facing viewer" && views[1] == "from side" && views[2] == "from behind" && regions.Count == 3;
                    sb.AppendLine($"Ansichten erkannt: {vOk}" + (vOk ? "" : " FEHLER"));
                    // Tablet-Vorlage bringt die Ansichten mit
                    string? tdir = mw.ExportTabletTemplate(Path.Combine(dir, "export"), "test");
                    var info = tdir == null ? null : System.Text.Json.JsonSerializer.Deserialize<Swarm.TabletTemplate.Info>(File.ReadAllText(Path.Combine(tdir, Swarm.TabletTemplate.InfoFile)));
                    bool tOk = info?.Views is { Count: >= 3 } tv && tv[0] == "facing viewer" && tv[1] == "from side" && tv[2] == "from behind";
                    var old = System.Text.Json.JsonSerializer.Deserialize<Swarm.TabletTemplate.Info>("{\"Horizon\":0.4}");
                    tOk &= old != null && old.Views == null && Math.Abs(old.Horizon - 0.4) < 1e-9;
                    sb.AppendLine($"Tablet-Vorlage mit Ansichten: {(info?.Views is { } vv ? string.Join(", ", vv) : "keine")}, alte Vorlage lesbar {old?.Views == null}" + (tOk ? "" : " FEHLER"));
                    string main = "masterpiece, best quality, 1girl, long red hair, ponytail, green eyes, white blouse, black pleated skirt, red ribbon, simple background, white background, full body";
                    string Det(int i) => views[i];
                    var M = Swarm.FigureRegions.Mode.Sentences;
                    var variants = new (string Name, string Prompt)[]
                    {
                        ("ohne", main),
                        ("mv", Swarm.FigureRegions.ComposeSheet(main, regions, Det, M)),
                        ("mv-negtext", Swarm.FigureRegions.ComposeSheet(main, regions, Det, M)),
                        ("ansichten", Swarm.FigureRegions.ComposeSheet(main, regions, Det, M, sheetTag: true)),
                    };
                    foreach (var v in variants) sb.AppendLine($"{v.Name}: {v.Prompt}");
                    string sdxl = Swarm.FigureRegions.ComposeSheet(main, regions, Det, Swarm.FigureRegions.Mode.Regions);
                    bool cOk = variants[3].Prompt.Contains("multiple views, character sheet. The same character is shown three times, in different poses. On the left: facing viewer. In the middle: from side. On the right: from behind.")
                               && sdxl.Contains("<region:") && sdxl.Contains("from behind") && !sdxl.Contains("same character");
                    sb.AppendLine($"Zusammensetzen: {cOk}" + (cOk ? "" : " FEHLER"));
                    if (e.Args.Length >= 3)
                    {
                        var c = new Swarm.SwarmClient(e.Args[2]);
                        await c.ConnectAsync();
                        string Url(System.Windows.Media.Imaging.BitmapSource b) { var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b)); using var ms = new MemoryStream(); enc.Save(ms); return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()); }
                        string poseUrl = Url(pose), initUrl = Url(init);
                        foreach (var (name, prompt, seed) in new[] { (variants[1].Name, variants[1].Prompt, 101L), (variants[2].Name, variants[2].Prompt, 101L), (variants[1].Name, variants[1].Prompt, 202L), (variants[2].Name, variants[2].Prompt, 202L) })
                        {
                            var p = new System.Text.Json.Nodes.JsonObject
                            {
                                ["prompt"] = prompt, ["negativeprompt"] = "worst quality, lowres, bad anatomy" + (name.EndsWith("negtext") ? ", " + Swarm.FigureRegions.SheetNegative : ""), ["model"] = "Anima/IllustrijN.safetensors", ["images"] = 1, ["seed"] = seed,
                                ["width"] = w, ["height"] = h, ["aspectratio"] = "Custom", ["steps"] = 30, ["cfgscale"] = 4, ["sampler"] = "euler", ["scheduler"] = "normal",
                                ["initimage"] = initUrl, ["initimagecreativity"] = 0.9,
                                ["controlnetimageinput"] = poseUrl, ["controlnetmodel"] = "anima_3dpose_6200", ["controlnetstrength"] = 1.0, ["controlnetpreprocessor"] = "None",
                            };
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            try
                            {
                                var res = await c.GenerateAsync(p, null, CancellationToken.None);
                                File.WriteAllBytes(Path.Combine(dir, $"{name}-{seed}.png"), await c.DownloadAsync(res[0].Path));
                                sb.AppendLine($"{name} {seed}: {sw.Elapsed.TotalSeconds:F0} s");
                            }
                            catch (Exception ex) { sb.AppendLine($"{name} {seed}: FEHLER {ex.Message}"); }
                        }
                    }
                }
                catch (Exception ex) { sb.AppendLine("FEHLER: " + ex); }
                File.WriteAllText(Path.Combine(dir, "ergebnis.txt"), sb.ToString());
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 2 && e.Args[0] == "--regional-test")
        {
            // --regional-test <ordner> [swarm-url] [modell]: Bereiche aus der Regionen-Karte, Prompt je Figur; mit Adresse echte Bilder
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                string dir = e.Args[1];
                Directory.CreateDirectory(dir);
                var sb = new System.Text.StringBuilder();
                try
                {
                    var mw = new MainWindow();
                    mw.Show();
                    await Task.Delay(1500);
                    while (mw.FigureCount < 2) { mw.TestAddFigure(); await Task.Delay(300); }
                    Swarm.ISwarmScene sc = mw;
                    int w = 1216, h = 832;
                    var pose = sc.RenderControl(w, h, false);
                    var reg = sc.RenderControl(w, h, true);
                    var init = sc.RenderInit(w, h, -1);
                    Rendering.SceneFactory.SavePng(pose, Path.Combine(dir, "pose.png")); Rendering.SceneFactory.SavePng(reg, Path.Combine(dir, "regionen.png")); Rendering.SceneFactory.SavePng(init, Path.Combine(dir, "init.png"));
                    var px = new int[w * h];
                    new System.Windows.Media.Imaging.FormatConvertedBitmap(reg, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(px, w * 4, 0);
                    var regions = Swarm.FigureRegions.Detect(px, w, h, mw.FigureCount);
                    bool palOk = Swarm.FigureRegions.Palette.Select((p, i) => Rendering.ControlPalette.Figures[i] is var c && c.R == p.R && c.G == p.G && c.B == p.B).All(b => b);
                    sb.AppendLine($"Palette gleich: {palOk}" + (palOk ? "" : " FEHLER"));
                    foreach (var r in regions) sb.AppendLine($"Figur {r.Figure + 1}: x {r.X:F2} y {r.Y:F2} b {r.W:F2} h {r.H:F2} Fläche {r.Area:P1} – {Swarm.FigureRegions.GermanLocation(regions, r.Figure)}");
                    bool det = regions.Count == mw.FigureCount;
                    sb.AppendLine($"Alle Figuren erkannt: {det}" + (det ? "" : " FEHLER"));
                    string main = "2girls, standing side by side, full body, park, day, masterpiece, best quality <segment:face,0.4,0.5> detailed face";
                    var fps = new Dictionary<int, Swarm.FigureRegions.FigurePrompt>
                    {
                        [regions[0].Figure] = new() { Text = "1girl, long red hair, ponytail, red dress, green eyes, smile" },
                        [regions[^1].Figure] = new() { Text = "1girl, short blue hair, black hoodie, blue jeans, yellow eyes, serious" },
                    };
                    string sent = Swarm.FigureRegions.Compose(main, regions, i => fps.GetValueOrDefault(i), Swarm.FigureRegions.Mode.Sentences);
                    string rgn = Swarm.FigureRegions.Compose(main, regions, i => fps.GetValueOrDefault(i), Swarm.FigureRegions.Mode.Regions);
                    sb.AppendLine("Sätze: " + sent);
                    sb.AppendLine("Regionen: " + rgn);
                    bool c1 = sent.Contains("best quality. On the left: 1girl, long red hair") && sent.Contains("On the right: 1girl, short blue hair") && sent.EndsWith("serious. <segment:face,0.4,0.5> detailed face");
                    bool c2 = rgn.Contains("<region:") && rgn.EndsWith("<segment:face,0.4,0.5> detailed face") && !rgn.Contains("On the left");
                    foreach (var f in fps.Values) f.Refine = 0.5;
                    string obj = Swarm.FigureRegions.Compose(main, regions, i => fps.GetValueOrDefault(i), Swarm.FigureRegions.Mode.Sentences, 0.8, "person_yolov8s-seg.pt");
                    bool c3 = obj.Contains("<segment:yolo-person_yolov8s-seg.pt-1,0.5,0.25> 1girl, long red hair") && obj.Contains("<segment:yolo-person_yolov8s-seg.pt-2,0.5,0.25> 1girl, short blue hair");
                    sb.AppendLine($"Zusammensetzen: Sätze {c1}, Regionen {c2}, Nachbessern {c3}" + (c1 && c2 && c3 ? "" : " FEHLER"));
                    // Oberfläche im SwarmUI-Fenster (ohne Verbindung)
                    {
                        var app = new AppSettings();
                        var fp = app.Swarm.FigurePromptAt(regions[0].Figure); fp.Character = "frieren, sousou no frieren"; fp.Text = "white capelet, smile";
                        app.Swarm.FigurePromptAt(regions[^1].Figure).Text = "1girl, short blue hair, black hoodie"; app.Swarm.FigurePromptAt(regions[^1].Figure).Refine = 0.5;
                        var swin = new Swarm.SwarmWindow(app.Swarm, mw) { ShowActivated = false };
                        swin.Show();
                        await Task.Delay(1200);
                        sb.Append(swin.FiguresTest());
                        swin.ShotFigures(Path.Combine(dir, "fenster.png"));
                        swin.ShowSheetForShot();
                        swin.ShotFigures(Path.Combine(dir, "fenster-sheet.png"));
                        swin.Hide();
                    }
                    if (e.Args.Length >= 3)
                    {
                        var c = new Swarm.SwarmClient(e.Args[2]);
                        await c.ConnectAsync();
                        string model = e.Args.Length >= 4 ? e.Args[3] : "Anima/IllustrijN.safetensors";
                        string Url(System.Windows.Media.Imaging.BitmapSource b) { var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b)); using var ms = new MemoryStream(); enc.Save(ms); return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()); }
                        string poseUrl = Url(pose), initUrl = Url(init);
                        var variants = new (string Name, string Prompt)[]
                        {
                            ("ohne", main.Replace("<segment", ", 1girl, long red hair, ponytail, red dress, green eyes, smile, 1girl, short blue hair, black hoodie, blue jeans, yellow eyes, serious <segment")),
                            ("saetze", sent),
                            ("saetze-person", obj),
                        };
                        foreach (long seed in new long[] { 202 })
                            foreach (var (name, prompt) in variants.Where(v => v.Name == "saetze-person"))
                            {
                                var p = new System.Text.Json.Nodes.JsonObject
                                {
                                    ["prompt"] = prompt, ["negativeprompt"] = "worst quality, lowres, bad anatomy", ["model"] = model, ["images"] = 1, ["seed"] = seed,
                                    ["width"] = w, ["height"] = h, ["aspectratio"] = "Custom", ["steps"] = 30, ["cfgscale"] = 4, ["sampler"] = "euler", ["scheduler"] = "normal",
                                    ["initimage"] = initUrl, ["initimagecreativity"] = 0.9,
                                    ["controlnetimageinput"] = poseUrl, ["controlnetmodel"] = "anima_3dpose_6200", ["controlnetstrength"] = 1.0, ["controlnetpreprocessor"] = "None",
                                };
                                var sw = System.Diagnostics.Stopwatch.StartNew();
                                try
                                {
                                    var res = await c.GenerateAsync(p, null, CancellationToken.None);
                                    File.WriteAllBytes(Path.Combine(dir, $"{name}-{seed}.png"), await c.DownloadAsync(res[0].Path));
                                    sb.AppendLine($"{name} {seed}: {sw.Elapsed.TotalSeconds:F0} s");
                                }
                                catch (Exception ex) { sb.AppendLine($"{name} {seed}: FEHLER {ex.Message}"); }
                            }
                    }
                }
                catch (Exception ex) { sb.AppendLine("FEHLER: " + ex); }
                File.WriteAllText(Path.Combine(dir, "ergebnis.txt"), sb.ToString());
                Environment.Exit(0);
            });
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--animadex-test")
        {
            // --animadex-test <adresse> <ausgabe.txt>: AnimaDex-Anbindung gegen eine laufende Instanz prüfen
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                string r;
                try
                {
                    r = await Swarm.AnimaDexWindow.SelfTestAsync(e.Args[1]);
                    if (e.Args.Length >= 4)
                    {
                        // optional: Fenster außerhalb des Bildschirms anzeigen und als PNG speichern (4. Argument), Design im 5.
                        if (e.Args.Length >= 5) Theme.Apply(e.Args[4]);
                        var dex = new Swarm.AnimaDexWindow(new Swarm.SwarmSettings { AnimaDexUrl = e.Args[1] }, (_, _) => { }, false)
                        { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
                        dex.Show(); dex.Left = -20000;
                        await System.Threading.Tasks.Task.Delay(6000);
                        PoseStudio.MainWindow.SaveWindowShot(dex, e.Args[3]);
                    }
                }
                catch (Exception ex) { r = "FEHLER: " + ex; }
                File.WriteAllText(e.Args[2], r);
                Shutdown();
            });
            return;
        }

        if (e.Args.Length >= 3 && e.Args[0] == "--update-test")
        {
            // --update-test <testordner> <ausgabe.txt>: neuestes Release laden und in den Testordner einspielen (nicht in den Programmordner)
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Dispatcher.InvokeAsync(async () =>
            {
                var log = new System.Text.StringBuilder();
                try { log.Append(await Update.UpdateSelfTest.RunAsync(e.Args[1])); }
                catch (Exception ex) { log.AppendLine("FEHLER: " + ex); }
                File.WriteAllText(e.Args[2], log.ToString());
                Shutdown();
            });
            return;
        }

        NormalStart = e.Args.Length == 0;
        if (NormalStart) HangLog.Start(Dispatcher);
        var w = new MainWindow();
        MainWindow = w;
        w.Show();
    }

    /// <summary>Gewöhnlicher Start ohne Testmodus – nur dann wird nach Updates gesucht.</summary>
    public static bool NormalStart { get; private set; }

    /// <summary>Alle Pose-Vorlagen als Kontaktbogen (je Vorlage 3/4-Ansicht und Seite).</summary>
    /// <summary>Testmodus --pose-review &lt;Ordner&gt; [ab Index]: Vorlagen groß, je vorne/schräg/seitlich, 4 Vorlagen pro Zeile, 16 pro Blatt.</summary>
    private static void PoseReview(string folder, int start)
    {
        Directory.CreateDirectory(folder);
        var m = new Mannequin();
        m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
        m.SetHair(new HairSettings { Style = "kurz", Wind = 0 });
        var opts = new SceneOptions { Floor = true, Shadow = true, Light = new LightSettings { CastShadow = false } };
        const int cw = 190, ch = 260, perRow = 4, perSheet = 16;
        var yaws = new[] { 0.0, 40.0, 90.0 };
        var tf = new System.Windows.Media.Typeface("Segoe UI");
        for (int sheet = 0; start + sheet * perSheet < Presets.All.Count; sheet++)
        {
            int first = start + sheet * perSheet, count = Math.Min(perSheet, Presets.All.Count - first);
            int rows = (count + perRow - 1) / perRow, W = cw * yaws.Length * perRow, H = ch * rows;
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, W, H));
                for (int k = 0; k < count; k++)
                {
                    int i = first + k;
                    m.SetPose(Presets.All[i].ToPose()); m.GroundToFloor();
                    { var sh = m["shoulder_r"].World.Transform(new P3()); var hd = m["wrist_r"].World.Transform(new P3()); var pw = m.Root.World; pw.Invert(); var d = pw.Transform(hd - sh); d.Normalize(); File.AppendAllText(Path.Combine(folder, "arms.txt"), FormattableString.Invariant($"{i} {Presets.All[i].Name}: rechte Hand rel. Schulter (Becken-System x=links, y=oben, z=vorne) {d.X:F2} {d.Y:F2} {d.Z:F2}") + Environment.NewLine); }
                    double minY = m.ComputeMinY(), maxY = m.ComputeMaxY();
                    var pel = m.PelvisWorld;
                    for (int v = 0; v < yaws.Length; v++)
                    {
                        var cam = new OrbitCamera { Yaw = yaws[v], Pitch = 8, Target = new P3(pel.X, (minY + maxY) / 2, pel.Z), Distance = 4.2 };
                        double x = ((k % perRow) * yaws.Length + v) * cw, y = (k / perRow) * ch;
                        dc.DrawImage(SceneFactory.Render(m, cam, opts, cw, ch), new Rect(x, y, cw, ch));
                        if (v == 0)
                            dc.DrawText(new System.Windows.Media.FormattedText($"{i}: {Presets.All[i].Name}", System.Globalization.CultureInfo.CurrentCulture,
                                FlowDirection.LeftToRight, tf, 12, System.Windows.Media.Brushes.Black, 1.0), new Point(x + 3, y + 2));
                    }
                }
            }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W, H, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"review_{first:D3}.jpg"), 88);
        }
    }

    private static void PresetSheet(string folder, string style)
    {
        Directory.CreateDirectory(folder);
        var m = new Mannequin();
        m.SetFigure(Enum.Parse<FigureStyle>(style), true, new Proportions());
        var opts = new SceneOptions { Floor = true, Shadow = true, Light = new LightSettings { CastShadow = false } };
        const int cw = 170, ch = 250, perRow = 8;
        int rows = (Presets.All.Count + perRow - 1) / perRow;
        int W = cw * 2 * perRow, H = ch * rows;
        var dv = new System.Windows.Media.DrawingVisual();
        var tf = new System.Windows.Media.Typeface("Segoe UI");
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, W, H));
            for (int i = 0; i < Presets.All.Count; i++)
            {
                m.SetPose(Presets.All[i].ToPose()); m.GroundToFloor();
                double minY = m.ComputeMinY(), maxY = m.ComputeMaxY();
                var pel = m.PelvisWorld;
                for (int v = 0; v < 2; v++)
                {
                    var cam = new OrbitCamera { Yaw = v == 0 ? 30 : 95, Pitch = 10, Target = new P3(pel.X, (minY + maxY) / 2, pel.Z), Distance = 5.2 };
                    double x = ((i % perRow) * 2 + v) * cw, y = (i / perRow) * ch;
                    dc.DrawImage(SceneFactory.Render(m, cam, opts, cw, ch), new Rect(x, y, cw, ch));
                    if (v == 0)
                        dc.DrawText(new System.Windows.Media.FormattedText($"{i}: {Presets.All[i].Name}", System.Globalization.CultureInfo.CurrentCulture,
                            FlowDirection.LeftToRight, tf, 11, System.Windows.Media.Brushes.Black, 1.0), new Point(x + 3, y + 2));
                }
            }
        }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W, H, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"presets_{style}.jpg"), 90);
    }

    /// <summary>Alle Kulissen mit Figur, Licht und Schatten (je 3/4-Ansicht und Rückansicht).</summary>
    /// <summary>Alle Objekte × Haltungen: Ganzkörper 3/4-Ansicht und Nahaufnahme der Haupthand.</summary>
    /// <summary>Vier Figuren (ähnlich dem Beispiel aus dem anima_3dpose-Repo) als ControlNet-Bilder und normales Bild.</summary>
    /// <summary>Nahaufnahmen der Hüfte in Sitzposen (Prüfung der Gelenkübergänge).</summary>
    /// <summary>Selbsttest der Posenerkennung: eigene Renderings erkennen, auf neue Figur übertragen, vergleichen.</summary>
    /// <summary>IK-Test: rechte Hand schrittweise von der Hüfte an den Kopf, dann Ellbogen schwenken.</summary>
    private static void IkTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        var m = new Mannequin();
        m.SetFigure(FigureStyle.Male, true, new Proportions());
        m.SetPose(Presets.All[0].ToPose()); m.GroundToFloor();
        var wrist = m["wrist_r"];
        var start = wrist.World.Transform(new P3());
        var head = m["head"].World.Transform(new P3(-0.09, 0.08, 0.02)); // rechte Kopfseite
        var cams = new[] { new OrbitCamera { Yaw = 0, Pitch = 5, Distance = 2.6, Target = new P3(0, 1.3, 0) },
                           new OrbitCamera { Yaw = -70, Pitch = 10, Distance = 2.6, Target = new P3(0, 1.3, 0) } };
        const int W = 300, H = 360, steps = 5;
        var frames = new List<(string label, System.Windows.Media.Imaging.BitmapSource a, System.Windows.Media.Imaging.BitmapSource b)>();
        void Snap(string label) => frames.Add((label, SceneFactory.RenderControl(new[] { m }, cams[0], SceneFactory.ControlMode.Pose3D, W, H),
                                                      SceneFactory.RenderControl(new[] { m }, cams[1], SceneFactory.ControlMode.Pose3D, W, H)));
        Snap("Start");
        for (int s = 1; s <= 30; s++)
        {
            double tt = s / 30.0;
            // leicht nach vorne gebogener Weg (wie eine Mausbewegung vor dem Körper)
            var p = start + (head - start) * tt + new V3(0, 0, 0.18 * Math.Sin(Math.PI * tt));
            double err = m.ReachTo(wrist, p);
            if (s % (30 / steps) == 0) { Snap($"Schritt {s}"); log.AppendLine($"Schritt {s}: Abstand Hand-Ziel {err * 100:F1} cm"); }
        }
        foreach (var sw in new[] { 40, 40 })
        {
            var before = wrist.World.Transform(new P3());
            m.SwivelLimb(m["elbow_r"], sw);
            var after = wrist.World.Transform(new P3());
            log.AppendLine($"Schwenken {sw}°: Hand bewegt um {(after - before).Length * 100:F2} cm – {m.LastLimbDebug}");
            Snap($"Ellbogen +{sw}°");
        }
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int i = 0; i < frames.Count; i++)
            {
                dc.DrawImage(frames[i].a, new Rect(i * W, 0, W, H));
                dc.DrawImage(frames[i].b, new Rect(i * W, H, W, H));
                dc.DrawText(new System.Windows.Media.FormattedText(frames[i].label, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new System.Windows.Media.Typeface("Segoe UI"), 13, System.Windows.Media.Brushes.White, 1.0), new Point(i * W + 6, 4));
            }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * frames.Count, H * 2, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "ik.jpg"), 88);
        File.WriteAllText(Path.Combine(folder, "ik.txt"), log.ToString());
    }

    private static void DetectTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        using var det = new PoseStudio.Detection.PoseDetector(Path.Combine(AppContext.BaseDirectory, "Models"));
        log.AppendLine(det.ModelInfo);
        var names = new[] { "Winken", "Laufen", "Sitzen (Stuhl)", "Arme verschränkt", "Hände in den Hüften", "Ausfallschritt" };
        const int W = 360, H = 540;
        var cam = new OrbitCamera { Yaw = 20, Pitch = 5, Distance = 4.6, Target = new P3(0, 0.9, 0) };
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int i = 0; i < names.Length; i++)
            {
                var src = new Mannequin(); src.SetFigure(FigureStyle.Male, true, new Proportions());
                src.SetPose(Presets.All.First(p => p.Name == names[i]).ToPose()); src.GroundToFloor();
                var img = SceneFactory.Render(src, cam, new SceneOptions { Floor = false }, W, H);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var pose = det.Detect(img);
                log.AppendLine($"{names[i]}: {(pose == null ? "keine Person" : $"Konfidenz {pose.Confidence:F2}, Detektor {pose.DetectionScore:F2}")}, {sw.ElapsedMilliseconds} ms");
                dc.DrawImage(img, new Rect(i * W, 0, W, H));
                if (pose == null) continue;
                foreach (var p in pose.Image)
                    dc.DrawEllipse(System.Windows.Media.Brushes.Red, null, new Point(i * W + p.X, p.Y), 3, 3);
                // MediaPipe-Welt → Szene (X rechts = linke Seite der Figur, Y oben, Z zur Kamera), dann Kamerarichtung
                var P = PoseStudio.Detection.PoseDetector.ToScene(pose, cam);
                var fit = new Mannequin(); fit.SetFigure(FigureStyle.Female, true, new Proportions { HeightCm = 168 });
                fit.FitLandmarks(P); fit.GroundToFloor();
                dc.DrawImage(SceneFactory.Render(fit, cam, new SceneOptions { Floor = false, Background = System.Windows.Media.Color.FromRgb(0xD8, 0xE4, 0xF0) }, W, H), new Rect(i * W, H, W, H));
            }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * names.Length, H * 2, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "detect.jpg"), 88);
        File.WriteAllText(Path.Combine(folder, "detect.txt"), log.ToString());
    }

    /// <summary>Testmodus --rtmw3d: gerenderte Figuren mit bekannter Pose erkennen; Winkelfehler der Knochen-/Fingerrichtungen
    /// (Kamera-System) für MediaPipe und RTMW3D, je Einstellung (Tiefen-Vorzeichen, Farbreihenfolge).</summary>
    private static void Rtmw3dTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        using var det = new PoseStudio.Detection.PoseDetector(Path.Combine(AppContext.BaseDirectory, "Models"));
        var names = new[] { "Winken", "Zeigen", "Arme hoch (Jubeln)", "Telefonieren", "Kampfhaltung (Boxen)", "Heldenpose", "Laufen", "Nachdenken (Hand am Kinn)" };
        const int W = 640, H = 960;
        var cases = new List<(System.Windows.Media.Imaging.BitmapSource img, Mannequin m, OrbitCamera cam, string name)>();
        int gi = 0;
        foreach (var name in names)
            foreach (var yaw in new[] { 15.0, -40.0 })
            {
                var m = new Mannequin(); m.SetFigure(FigureStyle.Male, true, new Proportions());
                m.SetPose(Presets.All.First(p => p.Name == name).ToPose());
                var gs = HandGesture.All;
                m.ApplyGesture(1, gs[(gi * 2 + 1) % gs.Count]); m.ApplyGesture(-1, gs[(gi * 2 + 2) % gs.Count]); gi++;
                m.Update(); m.GroundToFloor();
                var cam = new OrbitCamera { Yaw = yaw, Pitch = 5, Distance = 3.6, Target = new P3(0, 0.95, 0) };
                cases.Add((SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false }, W, H), m, cam, name));
            }

        static V3 CamDir(OrbitCamera cam, P3 a, P3 b)
        {
            var d = b - a;
            var v = new V3(V3.DotProduct(d, cam.Right), -V3.DotProduct(d, cam.Up), V3.DotProduct(d, cam.LookDirection));
            v.Normalize(); return v;
        }
        static double Ang(V3 a, V3 b)
        {
            if (a.LengthSquared < 1e-12 || b.LengthSquared < 1e-12) return 90;
            a.Normalize(); b.Normalize();
            return Math.Acos(Math.Clamp(V3.DotProduct(a, b), -1, 1)) * 180 / Math.PI;
        }
        static P3 O(Mannequin m, string id) => m[id].World.Transform(new P3());
        static P3 Tip(Mannequin m, string id) => m[id].World.Transform(new P3(0, -m[id].BoneLength * m[id].UniformScale, 0));

        var body = new (string a, string b, int mpA, int mpB, int wbA, int wbB)[]
        {
            ("shoulder_l", "elbow_l", 11, 13, 5, 7), ("shoulder_r", "elbow_r", 12, 14, 6, 8), ("elbow_l", "wrist_l", 13, 15, 7, 9), ("elbow_r", "wrist_r", 14, 16, 8, 10),
            ("hip_l", "knee_l", 23, 25, 11, 13), ("hip_r", "knee_r", 24, 26, 12, 14), ("knee_l", "ankle_l", 25, 27, 13, 15), ("knee_r", "ankle_r", 26, 28, 14, 16),
        };
        foreach (var (vname, boxes) in new[] { ("RTMW3D mit MediaPipe-Rahmen", PoseStudio.Detection.PoseDetector.BoxSource.MediaPipe), ("RTMW3D mit YOLOX-Rahmen", PoseStudio.Detection.PoseDetector.BoxSource.Yolox) })
        {
            PoseStudio.Detection.PoseDetector.Boxes = boxes;
            double mpErr = 0, wbErr = 0, mpZ = 0, wbZ = 0, handErr = 0, handErr2 = 0, handScore = 0; int nb = 0, nh = 0, nhs = 0;
            var scaleRatios = new List<double>();
            foreach (var (img, m, cam, name) in cases)
            {
                var pose = det.Detect(img);
                if (pose?.Whole == null) { log.AppendLine($"  {name}: nichts erkannt"); continue; }
                var wb = pose.Whole;
                foreach (var (a, b, ma, mb, wa, wbb) in body)
                {
                    var t = CamDir(cam, O(m, a), O(m, b));
                    mpErr += Ang(pose.World[mb] - pose.World[ma], t);
                    wbErr += Ang(wb.World[wbb] - wb.World[wa], t);
                    mpZ += Math.Sign((pose.World[mb] - pose.World[ma]).Z) == Math.Sign(t.Z) ? 1 : 0;
                    wbZ += Math.Sign((wb.World[wbb] - wb.World[wa]).Z) == Math.Sign(t.Z) ? 1 : 0;
                    nb++;
                    scaleRatios.Add((wb.World[wbb] - wb.World[wa]).Length / (O(m, b) - O(m, a)).Length);
                }
                foreach (var (sfx, off) in new[] { ("_l", 91), ("_r", 112) })
                {
                    handScore += wb.HandScore(sfx == "_l"); nhs++;
                    for (int f = 0; f < 5; f++)
                    {
                        var id = HandGeometry.Ids[f];
                        var pts = new[] { O(m, id + "1" + sfx), O(m, id + "2" + sfx), O(m, id + "3" + sfx), Tip(m, id + "3" + sfx) };
                        for (int k = 0; k < 3; k++)
                        {
                            int i0 = off + 1 + f * 4 + k;
                            var dd = wb.World[i0 + 1] - wb.World[i0]; var tt = CamDir(cam, pts[k], pts[k + 1]);
                            handErr += Ang(dd, tt);
                            handErr2 += Ang(new V3(dd.X, dd.Y, 0), new V3(tt.X, tt.Y, 0));
                            nh++;
                        }
                    }
                }
            }
            scaleRatios.Sort();
            log.AppendLine($"{vname}: Körper MediaPipe {mpErr / nb:F1}° (Tiefe richtig {mpZ / nb:P0}), RTMW3D {wbErr / nb:F1}° (Tiefe richtig {wbZ / nb:P0}), " +
                           $"Längen RTMW3D/echt Median {scaleRatios[scaleRatios.Count / 2]:F2}; Finger 3D {handErr / Math.Max(1, nh):F1}°, 2D {handErr2 / Math.Max(1, nh):F1}°, Hand-Sicherheit {handScore / Math.Max(1, nhs):F2}");
        }
        PoseStudio.Detection.PoseDetector.Boxes = PoseStudio.Detection.PoseDetector.BoxSource.Yolox;

        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int i = 0; i < 4; i++)
            {
                var img = cases[i].img;
                dc.DrawImage(img, new Rect(i * W, 0, W, H));
                var pose = det.Detect(img);
                if (pose?.Whole == null) continue;
                for (int k = 0; k < pose.Whole.Image.Length; k++)
                {
                    if (k >= 23 && k <= 90) continue;
                    var p = pose.Whole.Image[k];
                    var br = k >= 91 ? System.Windows.Media.Brushes.Blue : System.Windows.Media.Brushes.Red;
                    dc.DrawEllipse(br, null, new Point(i * W + p.X, p.Y), k >= 91 ? 2 : 4, k >= 91 ? 2 : 4);
                }
            }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * 4, H, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "rtmw3d.jpg"), 88);
        File.WriteAllText(Path.Combine(folder, "rtmw3d.txt"), det.ModelInfo + "\n" + log);
    }

    /// <summary>Testmodus --photos: Beispielfotos mit MediaPipe und RTMW3D (YOLOX-Rahmen) erkennen; je Foto eine Zeile:
    /// Foto + MediaPipe-Skelett, Foto + RTMW3D-Punkte, Figur aus MediaPipe, Figur aus RTMW3D mit Fingern, Hände nah.</summary>
    private static void PhotosTest(string inDir, string folder)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        using var det = new PoseStudio.Detection.PoseDetector(Path.Combine(AppContext.BaseDirectory, "Models"));
        PoseStudio.Detection.PoseDetector.Boxes = PoseStudio.Detection.PoseDetector.BoxSource.Yolox;
        var files = Directory.GetFiles(inDir).Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f).ToList();
        const int H = 720, PW = 480, HW = 360;
        int rowW = PW * 4 + HW * 2;
        var dv = new System.Windows.Media.DrawingVisual();
        var cam = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = 3.3, Target = new P3(0, 0.9, 0) };
        var mpPen = new System.Windows.Media.Pen(System.Windows.Media.Brushes.LimeGreen, 3);
        var wbPen = new System.Windows.Media.Pen(System.Windows.Media.Brushes.OrangeRed, 3);
        var hPen = new System.Windows.Media.Pen(System.Windows.Media.Brushes.DeepSkyBlue, 1.6);
        var body17 = new (int, int)[] { (5, 6), (5, 7), (7, 9), (6, 8), (8, 10), (5, 11), (6, 12), (11, 12), (11, 13), (13, 15), (12, 14), (14, 16), (15, 17), (15, 19), (16, 20), (16, 22), (0, 3), (0, 4) };
        void Label(System.Windows.Media.DrawingContext dc, string t, double x, double y) =>
            dc.DrawText(new System.Windows.Media.FormattedText(t, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new System.Windows.Media.Typeface("Segoe UI Semibold"), 15, System.Windows.Media.Brushes.Black, 1.0), new Point(x + 6, y + 4));
        using (var dc = dv.RenderOpen())
            for (int row = 0; row < files.Count; row++)
            {
                var bi = new System.Windows.Media.Imaging.BitmapImage();
                bi.BeginInit(); bi.UriSource = new Uri(files[row]); bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bi.EndInit(); bi.Freeze();
                double y0 = row * H;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var pose = det.Detect(bi);
                long ms = sw.ElapsedMilliseconds;
                sw.Restart();
                var all = det.DetectAll(bi);
                long msAll = sw.ElapsedMilliseconds;
                double sc = Math.Min(PW / (double)bi.PixelWidth, H / (double)bi.PixelHeight);
                double ox = (PW - bi.PixelWidth * sc) / 2;
                Point M(PoseStudio.Geometry.Point p, int panel) => new(panel * PW + ox + p.X * sc, y0 + p.Y * sc);
                for (int panel = 0; panel < 2; panel++)
                    dc.DrawImage(bi, new Rect(panel * PW + ox, y0, bi.PixelWidth * sc, bi.PixelHeight * sc));
                var name = Path.GetFileName(files[row]);
                if (pose == null) { log.AppendLine($"{name}: keine Person"); continue; }
                foreach (var (a, b) in PoseStudio.Detection.PoseDetector.Bones) dc.DrawLine(mpPen, M(pose.Image[a], 0), M(pose.Image[b], 0));
                Label(dc, "MediaPipe", 0, y0);
                var wb = pose.Whole;
                if (wb != null)
                {
                    foreach (var (a, b) in body17)
                        if (wb.Score[a] > 0.3 && wb.Score[b] > 0.3) dc.DrawLine(wbPen, M(wb.Image[a], 1), M(wb.Image[b], 1));
                    foreach (var off in new[] { 91, 112 })
                        for (int f = 0; f < 5; f++)
                            for (int k = 0; k < 4; k++)
                            {
                                int a = k == 0 ? off : off + 1 + f * 4 + k - 1, b = off + 1 + f * 4 + k;
                                dc.DrawLine(hPen, M(wb.Image[a], 1), M(wb.Image[b], 1));
                            }
                    Label(dc, $"RTMW3D ({all.Count} Person{(all.Count == 1 ? "" : "en")})", PW, y0);
                }
                // Figur aus MediaPipe (nur Körper)
                var fMp = new Mannequin(); fMp.SetFigure(FigureStyle.Female, true, new Proportions { HeightCm = 165 });
                var kept = fMp.FitLandmarks(PoseStudio.Detection.PoseDetector.ToScene(pose, cam), PoseStudio.Detection.PoseDetector.Visible33(pose, bi.PixelWidth, bi.PixelHeight, false));
                fMp.GroundToFloor();
                var opts = new SceneOptions { Floor = true, Shadow = false };
                // Kamera an das Foto anpassen, Figur halbtransparent über dem Foto
                var cfit = new OrbitCamera { Yaw = cam.Yaw, Pitch = cam.Pitch, Distance = cam.Distance, Target = cam.Target, FocalLength = cam.FocalLength };
                var camErr = CameraFit.Fit(cfit, PW, H, CameraFit.Pairs(fMp, pose, bi.PixelWidth, bi.PixelHeight, PW, H));
                dc.DrawImage(bi, new Rect(2 * PW + ox, y0, bi.PixelWidth * sc, bi.PixelHeight * sc));
                dc.PushOpacity(0.6);
                dc.DrawImage(SceneFactory.Render(fMp, cfit, new SceneOptions { Floor = false, Shadow = false, Transparent = true }, PW, H), new Rect(2 * PW, y0, PW, H));
                dc.Pop();
                Label(dc, $"MediaPipe, Kamera angepasst ({camErr:F0} px)", 2 * PW, y0);
                log.AppendLine($"{name}: beibehalten: {string.Join(", ", kept)}; Kamera-Abweichung {camErr:F1} px");
                var wbi = new[] { 0, 0, 0, 0, 0, 0, 0, 3, 4, 0, 0, 5, 6, 7, 8, 9, 10, 0, 0, 0, 0, 0, 0, 11, 12, 13, 14, 15, 16, 19, 22, 17, 20 };
                foreach (var k in new[] { 0, 7, 8, 11, 12, 13, 14, 15, 16, 23, 24, 25, 26, 27, 28 })
                    log.AppendLine($"   {k}: MP vis {pose.Visibility[k]:F2} @ {pose.Image[k].X:F0},{pose.Image[k].Y:F0}" +
                                   (wb != null ? $" | RTM {wb.Score[wbi[k]]:F2} @ {wb.Image[wbi[k]].X:F0},{wb.Image[wbi[k]].Y:F0}" : ""));
                if (wb == null) continue;
                // Figur aus RTMW3D mit Fingern
                var fWb = new Mannequin(); fWb.SetFigure(FigureStyle.Female, true, new Proportions { HeightCm = 165 });
                fWb.FitLandmarks(PoseStudio.Detection.PoseDetector.ToScene(wb.ToMediaPipe33(), cam), PoseStudio.Detection.PoseDetector.Visible33(pose, bi.PixelWidth, bi.PixelHeight, true));
                var sceneAll = PoseStudio.Detection.PoseDetector.ToScene(wb.World, cam);
                int nl = fWb.FitHand(1, sceneAll.Skip(91).Take(21).ToArray(), wb.Score.Skip(91).Take(21).ToArray());
                int nr = fWb.FitHand(-1, sceneAll.Skip(112).Take(21).ToArray(), wb.Score.Skip(112).Take(21).ToArray());
                fWb.GroundToFloor();
                dc.DrawImage(SceneFactory.Render(fWb, cam, opts, PW, H), new Rect(3 * PW, y0, PW, H));
                Label(dc, "Figur aus RTMW3D + Finger", 3 * PW, y0);
                // Hände nah (Kamera wie im Foto)
                int i = 0;
                foreach (var sfx in new[] { "_r", "_l" })
                {
                    var c = fWb["wrist" + sfx].World.Transform(new P3(0, -0.07, 0));
                    var hc = new OrbitCamera { Yaw = 0, Pitch = 0, Distance = 0.7, Target = c };
                    dc.DrawImage(SceneFactory.Render(fWb, hc, new SceneOptions { Floor = false, Shadow = false }, HW, H / 2), new Rect(4 * PW + i * HW, y0, HW, H / 2));
                    Label(dc, sfx == "_r" ? "rechte Hand" : "linke Hand", 4 * PW + i * HW, y0);
                    // Ausschnitt aus dem Foto um dieselbe Hand
                    int off = sfx == "_l" ? 91 : 112;
                    var hp = Enumerable.Range(off, 21).Select(k => wb.Image[k]).ToList();
                    double cx = hp.Average(p => p.X), cy = hp.Average(p => p.Y);
                    double size = Math.Max(hp.Max(p => p.X) - hp.Min(p => p.X), hp.Max(p => p.Y) - hp.Min(p => p.Y)) * 1.8 + 20;
                    double s2 = Math.Min(HW, H / 2) / size;
                    dc.PushClip(new System.Windows.Media.RectangleGeometry(new Rect(4 * PW + i * HW, y0 + H / 2, HW, H / 2)));
                    double bx = 4 * PW + i * HW + HW / 2 - cx * s2, by = y0 + H * 0.75 - cy * s2;
                    dc.DrawImage(bi, new Rect(bx, by, bi.PixelWidth * s2, bi.PixelHeight * s2));
                    for (int f = 0; f < 5; f++)
                        for (int k = 0; k < 4; k++)
                        {
                            int a = k == 0 ? off : off + 1 + f * 4 + k - 1, b = off + 1 + f * 4 + k;
                            dc.DrawLine(hPen, new Point(bx + wb.Image[a].X * s2, by + wb.Image[a].Y * s2), new Point(bx + wb.Image[b].X * s2, by + wb.Image[b].Y * s2));
                        }
                    dc.Pop();
                    i++;
                }
                log.AppendLine($"{name}: MediaPipe {pose.Confidence:F2}, RTMW3D Körper {Enumerable.Range(0, 17).Average(k => wb.Score[k]):F2}, " +
                               $"Hand links {wb.HandScore(true):F2} ({nl} Finger), rechts {wb.HandScore(false):F2} ({nr} Finger), " +
                               $"Personen (YOLOX) {all.Count}; Zeit {ms} ms (alle: {msAll} ms)");
            }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(rowW, H * Math.Max(1, files.Count), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "photos.jpg"), 88);
        File.WriteAllText(Path.Combine(folder, "photos.txt"), det.ModelInfo + "\n" + log);
    }

    /// <summary>Testmodus --pelvis: Beckenbereich nah (vorne, schräg, seitlich, hinten) in mehreren Posen, je Figurenstil.</summary>
    /// <summary>Testmodus --anime: Anime-Figuren (normal und Cel-Shading), ganze Figur und Gesicht.</summary>
    private static void AnimeTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var poses = new[] { "Neutral stehen (A-Pose)", "Gehen", "Sitzen (Stuhl)" };
        const int W = 300;
        foreach (var style in new[] { FigureStyle.AnimeFemale, FigureStyle.AnimeMale, FigureStyle.Female })
        {
            var cols = new (double yaw, double pitch, bool face, bool toon)[]
            {
                (0, 5, false, false), (35, 5, false, true), (90, 5, false, true), (0, 0, true, false), (0, 0, true, true), (35, 5, true, true)
            };
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < poses.Length; i++)
                {
                    var m = new Mannequin(); m.SetFigure(style, true, new Proportions { HeightCm = style.IsFemale() ? 160 : 175 });
                    m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF8, 0xE2, 0xD4);
                    m.HairColor = PoseStudio.Geometry.Color.FromRgb(0x5A, 0x3A, 0x2A);
                    m.SetPose(Presets.All.First(p => p.Name == poses[i]).ToPose()); m.GroundToFloor();
                    double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
                    var head = m.NoseWorld + new V3(0, 0.04, -0.04);
                    for (int v = 0; v < cols.Length; v++)
                    {
                        var c = cols[v];
                        var cam = c.face
                            ? new OrbitCamera { Yaw = c.yaw, Pitch = c.pitch, Distance = 0.75, Target = head }
                            : new OrbitCamera { Yaw = c.yaw, Pitch = c.pitch, Distance = 3.7, Target = new P3(m.PelvisWorld.X, (top + bottom) / 2, m.PelvisWorld.Z) };
                        var light = new LightSettings { Toon = c.toon };
                        dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = !c.face, Light = light, Background = System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE) }, W, W),
                            new Rect(v * W, i * W, W, W));
                    }
                    if (i == 0)
                    {
                        // Kopfhöhen zählen: Körperhöhe / Kopfhöhe (Kinn bis Scheitel ohne Haare)
                        m.SetPose(new PoseData()); m.GroundToFloor();
                        var hj = m["head"].World;
                        double chin = hj.Transform(new P3(0, 0.03, 0.05)).Y, crown = hj.Transform(new P3(0, 0.245, 0)).Y;
                        File.AppendAllText(Path.Combine(folder, "anime.txt"), $"{style}: Höhe {m.ComputeMaxY() - m.ComputeMinY():F3} m, Kopf {crown - chin:F3} m, Kopfhöhen {(m.ComputeMaxY() - m.ComputeMinY()) / (crown - chin):F2}\n");
                    }
                }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * cols.Length, W * poses.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"anime-{style}.jpg"), 90);
        }
    }

    /// <summary>Testmodus --mh-pose-test packs ordner start: MakeHuman-Posen (12 ab start) – MakeHuman-Vorschaubild, realistische Figur, Mensch.</summary>
    private static void MhPoseTest(string packs, string folder, int start)
    {
        Directory.CreateDirectory(folder);
        var poses = MhPoses.Presets().Skip(start).Take(12).ToList();
        var thumbs = Directory.GetFiles(packs, "*.thumb", SearchOption.AllDirectories)
            .Where(f => f.Contains(Path.DirectorySeparatorChar + "poses" + Path.DirectorySeparatorChar)).ToList();
        const int W = 240;
        var real = new Mannequin(); real.SetFigure(FigureStyle.RealFemale, false, new Proportions { HeightCm = 168 });
        var hum = new Mannequin(); hum.SetFigure(FigureStyle.Female, false, new Proportions { HeightCm = 168 });
        real.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xE3, 0xBE, 0xA2); hum.BodyColor = real.BodyColor;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int i = 0; i < poses.Count; i++)
            {
                int col = i % 4, row = i / 4; double x0 = col * W * 3, y0 = row * (W + 18);
                var p = poses[i];
                string key = p.Name.Split(" (")[0].Replace(" ", "").ToLowerInvariant();
                var th = thumbs.FirstOrDefault(t => Path.GetFileNameWithoutExtension(t).Replace("_", "").Replace("-", "").ToLowerInvariant().EndsWith(key));
                if (th != null)
                    try { var bi = new System.Windows.Media.Imaging.BitmapImage(); bi.BeginInit(); bi.UriSource = new Uri(th); bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bi.EndInit(); dc.DrawImage(bi, new Rect(x0, y0, W, W)); } catch { }
                foreach (var (m, k) in new[] { (real, 1), (hum, 2) })
                {
                    m.SetPose(p.ToPose()); m.GroundToFloor();
                    double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
                    var cam = new OrbitCamera { Yaw = 20, Pitch = 8, Distance = 3.9, Target = new P3(m.PelvisWorld.X, (top + bottom) / 2, m.PelvisWorld.Z) };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings(), Background = System.Windows.Media.Colors.White }, W, W),
                        new Rect(x0 + k * W, y0, W, W));
                }
                dc.DrawText(new System.Windows.Media.FormattedText(p.Name, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new System.Windows.Media.Typeface("Segoe UI"), 12, System.Windows.Media.Brushes.Black, 1.0), new Point(x0 + 4, y0 + W + 1));
            }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * 12, (W + 18) * 3, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"mh-posen-{start:D3}.jpg"), 88);
    }

    /// <summary>Testmodus --real-hair: alle Frisuren aus Hair 01 an der realistischen Figur (vorne, schräg, hinten; Kopf groß).</summary>
    private static void RealHairTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var hairs = MhCloth.All.Where(c => c.Slot == "hair").ToList();
        var strand = new[] { "zopf", "zoepfe", "dutt", "auto" };
        if (folder.EndsWith("-straehnen")) hairs = hairs.Take(0).ToList();
        const int W = 220, cols = 4;
        var log = new System.Text.StringBuilder();
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int i = 0; i < hairs.Count; i++)
            {
                var m = new Mannequin(); m.SetFigure(FigureStyle.RealFemale, true, new Proportions { HeightCm = 168 });
                m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xE3, 0xBE, 0xA2);
                m.HairColor = PoseStudio.Geometry.Color.FromRgb(0x5A, 0x3A, 0x2A);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                m.SetHair(new HairSettings { MhHair = hairs[i].Id });
                log.AppendLine($"{hairs[i].Id}: {hairs[i].Count} Punkte, Aufbau {sw.ElapsedMilliseconds} ms");
                m.SetPose(new PoseData()); m.GroundToFloor();
                var t = m.NoseWorld + new V3(0, -0.02, -0.09);
                int col = i % cols, row = i / cols;
                var yaws = new[] { 0.0, 40, 160 };
                for (int k = 0; k < 3; k++)
                    dc.DrawImage(SceneFactory.Render(m, new OrbitCamera { Yaw = yaws[k], Pitch = 4, Distance = 1.15, Target = t }, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings(), Background = System.Windows.Media.Colors.White }, W, W),
                        new Rect((col * 3 + k) * W, row * (W + 16) + 16, W, W));
                dc.DrawText(new System.Windows.Media.FormattedText(hairs[i].Name, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new System.Windows.Media.Typeface("Segoe UI"), 13, System.Windows.Media.Brushes.Black, 1.0), new Point(col * 3 * W + 4, row * (W + 16)));
            }
        if (folder.EndsWith("-straehnen"))
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < strand.Length; i++)
                {
                    var m = new Mannequin(); m.SetFigure(FigureStyle.RealFemale, true, new Proportions { HeightCm = 168 });
                    m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xE3, 0xBE, 0xA2);
                    m.HairColor = PoseStudio.Geometry.Color.FromRgb(0x5A, 0x3A, 0x2A);
                    m.SetHair(new HairSettings { Style = strand[i], MhHair = strand[i] == "auto" ? "auto" : "none", Wind = 0 });
                    m.SetPose(new PoseData()); m.GroundToFloor(); m.Update();
                    var t = m.NoseWorld + new V3(0, -0.04, -0.09);
                    int col = i % cols, row = i / cols;
                    var yaws = new[] { 0.0, 50, 160 };
                    for (int k = 0; k < 3; k++)
                        dc.DrawImage(SceneFactory.Render(m, new OrbitCamera { Yaw = yaws[k], Pitch = 4, Distance = 1.3, Target = t }, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings(), Background = System.Windows.Media.Colors.White }, W, W),
                            new Rect((col * 3 + k) * W, row * (W + 16) + 16, W, W));
                    dc.DrawText(new System.Windows.Media.FormattedText(strand[i], System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        new System.Windows.Media.Typeface("Segoe UI"), 13, System.Windows.Media.Brushes.Black, 1.0), new Point(col * 3 * W + 4, row * (W + 16)));
                }
        int rows = Math.Max((hairs.Count + cols - 1) / cols, folder.EndsWith("-straehnen") ? 2 : 0);
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * 3 * cols, rows * (W + 16), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        var bg = new System.Windows.Media.DrawingVisual();
        using (var dc = bg.RenderOpen()) dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, W * 3 * cols, rows * (W + 16)));
        rtb.Render(bg); rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "real-frisuren.jpg"), 88);
        File.WriteAllText(Path.Combine(folder, "real-frisuren.txt"), log.ToString());
    }

    /// <summary>Testmodus --real-shape: Körperform-Regler an der realistischen Figur (je Regler Minimum, Standard, Maximum; w und m).</summary>
    private static void RealShapeTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var cases = new (string Name, Action<Proportions, double> Set, double Min, double Max)[]
        {
            ("Brust", (p, v) => p.Bust = v, 30, 220), ("Taille", (p, v) => p.Waist = v, 70, 140), ("Hüfte", (p, v) => p.Hips = v, 75, 150),
            ("Gesäß", (p, v) => p.Glutes = v, 60, 170), ("Bauch", (p, v) => p.Belly = v, 70, 180), ("Oberschenkel", (p, v) => p.Thighs = v, 70, 160),
            ("Waden", (p, v) => p.Calves = v, 70, 160), ("Oberarme", (p, v) => p.UpperArms = v, 70, 170),
        };
        const int W = 200;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int g = 0; g < 2; g++)
                for (int c = 0; c < cases.Length; c++)
                    for (int k = 0; k < 3; k++)
                    {
                        var props = new Proportions { HeightCm = g == 0 ? 168 : 180 };
                        cases[c].Set(props, k == 0 ? cases[c].Min : k == 1 ? 100 : cases[c].Max);
                        var m = new Mannequin(); m.SetFigure(g == 0 ? FigureStyle.RealFemale : FigureStyle.RealMale, false, props);
                        m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xE3, 0xBE, 0xA2);
                        m.SetPose(Presets.All[0].ToPose()); m.GroundToFloor();
                        double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
                        var cam = new OrbitCamera { Yaw = 50, Pitch = 4, Distance = 3.4, Target = new P3(m.PelvisWorld.X, (top + bottom) / 2, m.PelvisWorld.Z) };
                        double x = (c * 3 + k) * W, y = g * (W * 3 / 2 + 16);
                        dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings(), Background = System.Windows.Media.Colors.White }, W, W * 3 / 2), new Rect(x, y + 16, W, W * 3 / 2));
                        if (k == 0) dc.DrawText(new System.Windows.Media.FormattedText(cases[c].Name + " (min / 100 / max)", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                            new System.Windows.Media.Typeface("Segoe UI"), 12, System.Windows.Media.Brushes.Black, 1.0), new Point(x + 4, y));
                    }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * 3 * cases.Length, 2 * (W * 3 / 2 + 16), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "real-koerperform.jpg"), 88);
    }

    /// <summary>Testmodus --real-clothes: Outfits aus den MakeHuman-Packs an der realistischen Figur (Posen, Ansichten).</summary>
    private static void RealClothesTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var outfits = new (FigureStyle st, string top, string bottom, string legs, string shoes, string hat)[]
        {
            (FigureStyle.RealFemale, "toigo_basic_tucked_t-shirt", "toigo_wool_pants", "none", "toigo_ankle_boots_female", "none"),
            (FigureStyle.RealFemale, "none", "toigo_halter_dress_knee_length", "none", "toigo_ballet_flats", "none"),
            (FigureStyle.RealFemale, "toigo_camisole_top", "toigo_tiered_mini_skirt", "joepal_crude_high_socks", "cortu_t-bar", "aethelraed_unraed_cloche_hat"),
            (FigureStyle.RealFemale, "wolgade_female_top_01", "wolgade_female_panties_01", "marco_105_stocking01", "none", "none"),
            (FigureStyle.RealMale, "namuhekam_male_polo_shirt", "toigo_wool_pants", "none", "toigo_ankle_boots_male", "jujube_newsboy_cap"),
            (FigureStyle.RealMale, "toigo_fisherman_sweater", "cortu_jeans_shorts", "joepal_crude_low_socks", "toigo_mj_cloth_shoes", "none"),
        };
        var poses = new[] { "Neutral stehen (A-Pose)", "Gehen", "Sitzen (Stuhl)" };
        const int W = 300;
        var log = new System.Text.StringBuilder();
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int o = 0; o < outfits.Length; o++)
            {
                var of = outfits[o];
                var m = new Mannequin(); m.SetFigure(of.st, false, new Proportions { HeightCm = of.st.IsFemale() ? 168 : 180 });
                m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xE3, 0xBE, 0xA2);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                m.SetClothing(new ClothingSettings { RealTop = of.top, RealBottom = of.bottom, RealLegs = of.legs, RealShoes = of.shoes, RealHat = of.hat, TopColor = "#C8D4E8", BottomColor = "#3E4C6E" });
                long build = sw.ElapsedMilliseconds;
                for (int i = 0; i < poses.Length; i++)
                {
                    m.SetPose(Presets.All.First(p => p.Name == poses[i]).ToPose()); m.GroundToFloor();
                    if (i == 0) { sw.Restart(); for (int r = 0; r < 5; r++) m.Update(); log.AppendLine($"{of.st} {of.top}/{of.bottom}/{of.legs}/{of.shoes}/{of.hat}: Aufbau {build} ms, Update {sw.ElapsedMilliseconds / 5} ms, Teile {m.WorldMeshes().Count()}"); }
                    double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
                    var cam = new OrbitCamera { Yaw = i == 2 ? 35 : 20, Pitch = 6, Distance = 3.6, Target = new P3(m.PelvisWorld.X, (top + bottom) / 2, m.PelvisWorld.Z) };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = true, Light = new LightSettings(), Background = System.Windows.Media.Colors.White }, W, W),
                        new Rect(i * W, o * W, W, W));
                }
                var c2 = new OrbitCamera { Yaw = 0, Pitch = 3, Distance = 1.5, Target = m.PelvisWorld + new V3(0, 0.25, 0) };
                m.SetPose(Presets.All.First(p => p.Name == poses[0]).ToPose()); m.GroundToFloor();
                dc.DrawImage(SceneFactory.Render(m, c2, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings(), Background = System.Windows.Media.Colors.White }, W, W), new Rect(3 * W, o * W, W, W));
            }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * 4, W * outfits.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "real-kleidung.jpg"), 88);
        File.WriteAllText(Path.Combine(folder, "real-kleidung.txt"), log.ToString());
    }

    /// <summary>Testmodus --real: realistische Figur (MakeHuman) w/m mit allen Gesichtern, mehrere Posen und Ansichten.</summary>
    private static void RealTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var poses = new[] { "Neutral stehen (A-Pose)", "Gehen", "Sitzen (Stuhl)", "Hände hinter dem Kopf" };
        const int W = 300;
        var suit = PoseStudio.Geometry.Color.FromRgb(0xE4, 0xE3, 0xE9);
        var log = new System.Text.StringBuilder();
        foreach (var (style, face, hair) in new[] { (FigureStyle.RealFemale, FaceKinds.Real, false), (FigureStyle.RealMale, FaceKinds.Real, false),
                     (FigureStyle.RealFemale, FaceKinds.Anime, false), (FigureStyle.RealFemale, FaceKinds.Anime, true) })
        {
            var cols = new (double yaw, double pitch, bool face)[] { (0, 5, false), (35, 5, false), (90, 5, false), (200, 5, false), (25, 3, true), (90, 3, true) };
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < poses.Length; i++)
                {
                    var preset = Presets.All.FirstOrDefault(p => p.Name == poses[i]) ?? Presets.All[i];
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    var m = new Mannequin(); m.SetFace(face); m.SetFigure(style, hair, new Proportions { HeightCm = style.IsFemale() ? 168 : 180 });
                    long build = sw.ElapsedMilliseconds;
                    m.BodyColor = suit;
                    m.SetPose(preset.ToPose()); m.GroundToFloor();
                    sw.Restart(); for (int r = 0; r < 10; r++) m.Update(); long upd = sw.ElapsedMilliseconds / 10;
                    if (i == 0) log.AppendLine($"{style}/{face}: Aufbau {build} ms, Update {upd} ms, Höhe {m.ComputeMaxY() - m.ComputeMinY():F3} m, Teile {m.WorldMeshes().Count()}");
                    double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
                    var head = m.NoseWorld + new V3(0, 0.02, -0.06);
                    for (int v = 0; v < cols.Length; v++)
                    {
                        var c = cols[v];
                        var cam = c.face
                            ? new OrbitCamera { Yaw = c.yaw, Pitch = c.pitch, Distance = 1.1, Target = head + new V3(0, -0.12, 0) }
                            : new OrbitCamera { Yaw = c.yaw, Pitch = c.pitch, Distance = 3.7, Target = new P3(m.PelvisWorld.X, (top + bottom) / 2, m.PelvisWorld.Z) };
                        dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = !c.face, Light = new LightSettings(), Background = System.Windows.Media.Colors.White }, W, W),
                            new Rect(v * W, i * W, W, W));
                    }
                }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * cols.Length, W * poses.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"real-{style}-{face}{(hair ? "-haare" : "")}.jpg"), 90);
        }
        // Gesichter groß: je Gesicht vorne, schräg, seitlich (w oben, m unten)
        var fdv = new System.Windows.Media.DrawingVisual();
        const int FW = 360;
        using (var dc = fdv.RenderOpen())
            for (int g = 0; g < 2; g++)
                for (int f = 0; f < FaceKinds.All.Length; f++)
                {
                    var m = new Mannequin(); m.SetFace(FaceKinds.All[f].Id); m.SetFigure(g == 0 ? FigureStyle.RealFemale : FigureStyle.RealMale, false, new Proportions());
                    m.BodyColor = suit; m.SetPose(new PoseData()); m.GroundToFloor();
                    var t = m.NoseWorld + new V3(0, 0.0, -0.08);
                    var yaws = new[] { 0.0, 35, 90 };
                    for (int y = 0; y < 3; y++)
                        dc.DrawImage(SceneFactory.Render(m, new OrbitCamera { Yaw = yaws[y], Pitch = 2, Distance = 0.75, Target = t }, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings(), Background = System.Windows.Media.Colors.White }, FW, FW),
                            new Rect((f * 3 + y) * FW, g * FW, FW, FW));
                }
        var frtb = new System.Windows.Media.Imaging.RenderTargetBitmap(FW * 3 * FaceKinds.All.Length, FW * 2, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        frtb.Render(fdv);
        SceneFactory.SaveJpeg(frtb, Path.Combine(folder, "real-gesichter.jpg"), 90);
        File.WriteAllText(Path.Combine(folder, "real.txt"), log.ToString());
    }

    /// <summary>Testmodus --smooth: glatter Stil (w/m) in mehreren Posen, Ansichten und mit Kopf-Nahaufnahme, dazu Mensch w zum Vergleich.</summary>
    private static void SmoothTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var poses = new[] { "Neutral stehen (A-Pose)", "Gehen", "Sitzen (Stuhl)", "Hände hinter dem Kopf" };
        const int W = 300;
        var suit = PoseStudio.Geometry.Color.FromRgb(0xE4, 0xE3, 0xE9);
        foreach (var (style, hair) in new[] { (FigureStyle.SmoothFemale, false), (FigureStyle.SmoothMale, false), (FigureStyle.SmoothFemale, true), (FigureStyle.Female, false), (FigureStyle.Male, false) })
        {
            var cols = new (double yaw, double pitch, bool face)[] { (0, 5, false), (35, 5, false), (90, 5, false), (200, 5, false), (25, 3, true), (90, 3, true) };
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < poses.Length; i++)
                {
                    var preset = Presets.All.FirstOrDefault(p => p.Name == poses[i]) ?? Presets.All[i];
                    var m = new Mannequin(); m.SetFigure(style, hair, new Proportions { HeightCm = style.IsFemale() ? 168 : 180 });
                    m.BodyColor = m.Face == FaceKinds.None ? suit : PoseStudio.Geometry.Color.FromRgb(0xE3, 0xBE, 0xA2);
                    if (i == poses.Length - 1) m.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = "hose", Shoes = "none" });
                    m.SetPose(preset.ToPose()); m.GroundToFloor();
                    double top = m.ComputeMaxY(), bottom = m.ComputeMinY();
                    var head = m.NoseWorld + new V3(0, 0.02, -0.06);
                    for (int v = 0; v < cols.Length; v++)
                    {
                        var c = cols[v];
                        var cam = c.face
                            ? new OrbitCamera { Yaw = c.yaw, Pitch = c.pitch, Distance = 1.1, Target = head + new V3(0, -0.12, 0) }
                            : new OrbitCamera { Yaw = c.yaw, Pitch = c.pitch, Distance = 3.7, Target = new P3(m.PelvisWorld.X, (top + bottom) / 2, m.PelvisWorld.Z) };
                        dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = !c.face, Light = new LightSettings(), Background = System.Windows.Media.Colors.White }, W, W),
                            new Rect(v * W, i * W, W, W));
                    }
                }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * cols.Length, W * poses.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"smooth-{style}{(hair ? "-haare" : "")}.jpg"), 90);
        }
    }

    /// <summary>Testmodus --neck: Kopf/Hals/Schultern der Anime-Figuren aus mehreren Richtungen (Cel-Shading).</summary>
    private static void NeckTest(string folder)
    {
        Directory.CreateDirectory(folder);
        const int W = 300;
        var views = new (double yaw, double pitch)[] { (0, 0), (35, 0), (90, 0), (150, 0), (0, 25), (0, -20) };
        var styles = new[] { FigureStyle.AnimeFemale, FigureStyle.AnimeMale, FigureStyle.Female };
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int si = 0; si < styles.Length; si++)
            {
                var m = new Mannequin(); m.SetFigure(styles[si], true, new Proportions { HeightCm = styles[si].IsFemale() ? 160 : 175 });
                m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF8, 0xE2, 0xD4);
                m.HairColor = PoseStudio.Geometry.Color.FromRgb(0x5A, 0x3A, 0x2A);
                m.SetPose(Presets.All.First(p => p.Name == "Neutral stehen (A-Pose)").ToPose()); m.GroundToFloor();
                var t = m["neck"].World.Transform(new P3(0, 0.02, 0));
                for (int v = 0; v < views.Length; v++)
                {
                    var cam = new OrbitCamera { Yaw = views[v].yaw, Pitch = views[v].pitch, Distance = 1.0, Target = t };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings { Toon = true }, Background = System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE) }, W, W),
                        new Rect(v * W, si * W, W, W));
                }
            }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * views.Length, W * styles.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "neck.jpg"), 90);
        // Zweites Blatt: Kopfbewegungen (Hals + Kopf gemeinsam) – vorne, schräg, seitlich
        var moves = new (string name, double nb, double ns, double nt, double hb, double hs, double ht)[]
        {
            ("gerade", 0, 0, 0, 0, 0, 0), ("Kopf drehen", 0, 0, 25, 0, 0, 25), ("nach unten", 15, 0, 0, 20, 0, 0),
            ("nach oben", -20, 0, 0, -25, 0, 0), ("zur Seite neigen", 0, 12, 0, 0, 15, 0),
        };
        var yaws = new[] { 0.0, 40.0, 90.0 };
        var dv2 = new System.Windows.Media.DrawingVisual();
        using (var dc = dv2.RenderOpen())
            for (int r = 0; r < moves.Length; r++)
            {
                var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeMale, true, new Proportions { HeightCm = 175 });
                m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF8, 0xE2, 0xD4);
                var pose = Presets.All.First(p => p.Name == "Neutral stehen (A-Pose)").ToPose();
                var mv = moves[r];
                pose.Joints["neck"] = new[] { mv.nb, mv.ns, mv.nt }; pose.Joints["head"] = new[] { mv.hb, mv.hs, mv.ht };
                m.SetPose(pose); m.GroundToFloor();
                var t = m["neck"].World.Transform(new P3(0, 0.02, 0));
                for (int v = 0; v < yaws.Length; v++)
                {
                    var cam = new OrbitCamera { Yaw = yaws[v], Pitch = 0, Distance = 1.0, Target = t };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings { Toon = true }, Background = System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE) }, W, W),
                        new Rect(v * W, r * W, W, W));
                }
            }
        var rtb2 = new System.Windows.Media.Imaging.RenderTargetBitmap(W * yaws.Length, W * moves.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb2.Render(dv2);
        SceneFactory.SaveJpeg(rtb2, Path.Combine(folder, "neck-moves.jpg"), 90);
    }

    /// <summary>Testmodus --hair: alle Frisuren (Anime weiblich, Cel-Shading) bei Windstille, Brise, starkem Wind und Schwung.</summary>
    private static void HairTest(string folder)
    {
        Directory.CreateDirectory(folder);
        const int W = 260;
        var cols = new (double yaw, double wind, double dir, double lift, string pose)[]
        {
            (0, 0, 0, 0, "Neutral stehen (A-Pose)"), (35, 25, 30, 0, "Neutral stehen (A-Pose)"), (90, 70, 0, 0, "Gehen"),
            (0, 70, 90, 0, "Neutral stehen (A-Pose)"), (160, 25, 30, 0, "Neutral stehen (A-Pose)"), (20, 0, 0, 80, "Neutral stehen (A-Pose)"),
        };
        foreach (var bangs in new[] { "gerade", "seitlich", "scheitel", "offen" })
        {
            var styles = bangs == "gerade" ? HairStyleDef.All.Select(s => s.Id).ToArray() : new[] { "schulter", "lang" };
            var sw = System.Diagnostics.Stopwatch.StartNew(); int updates = 0;
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int r = 0; r < styles.Length; r++)
                    for (int c = 0; c < cols.Length; c++)
                    {
                        var col = cols[c];
                        var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
                        m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF8, 0xE2, 0xD4);
                        m.HairColor = PoseStudio.Geometry.Color.FromRgb(0x6A, 0x4A, 0x36);
                        m.SetPose(Presets.All.First(p => p.Name == col.pose).ToPose());
                        m.SetHair(new HairSettings { Style = styles[r], Bangs = bangs, Wind = col.wind, WindDirection = col.dir, Lift = col.lift });
                        m.GroundToFloor();
                        var t0 = sw.Elapsed; m.Update(); updates++;
                        var head = m.NoseWorld;
                        var cam = new OrbitCamera { Yaw = col.yaw, Pitch = 5, Distance = 2.1, Target = new P3(head.X, head.Y - 0.25, head.Z) };
                        dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings { Toon = true }, Background = System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE) }, W, W),
                            new Rect(c * W, r * W, W, W));
                    }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * cols.Length, W * styles.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"hair-{bangs}.jpg"), 90);
        }
        // Nahaufnahmen der Pony-Varianten (Schulterlang): vorne, schräg, seitlich – Windstille und Brise
        {
            var bangsIds = BangsDef.All.Select(b => b.Id).ToArray();
            var views = new (double yaw, double wind)[] { (0, 0), (35, 0), (90, 0), (0, 40), (35, 40) };
            var dvb = new System.Windows.Media.DrawingVisual();
            using (var dc = dvb.RenderOpen())
                for (int r = 0; r < bangsIds.Length; r++)
                    for (int c = 0; c < views.Length; c++)
                    {
                        var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
                        m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF8, 0xE2, 0xD4);
                        m.HairColor = PoseStudio.Geometry.Color.FromRgb(0x6A, 0x4A, 0x36);
                        m.SetPose(Presets.All.First(p => p.Name == "Neutral stehen (A-Pose)").ToPose());
                        m.SetHair(new HairSettings { Style = "schulter", Bangs = bangsIds[r], Wind = views[c].wind });
                        var nose = m.NoseWorld;
                        var cam = new OrbitCamera { Yaw = views[c].yaw, Pitch = 3, Distance = 0.9, Target = new P3(nose.X, nose.Y + 0.01, nose.Z) };
                        dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings { Toon = true }, Background = System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE) }, W, W),
                            new Rect(c * W, r * W, W, W));
                    }
            var rb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * views.Length, W * bangsIds.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rb.Render(dvb);
            SceneFactory.SaveJpeg(rb, Path.Combine(folder, "bangs.jpg"), 90);
        }
        // Zeitmessung: Update mit Haaren (beim Ziehen von Gelenken)
        var mt = new Mannequin(); mt.SetFigure(FigureStyle.AnimeFemale, true, new Proportions());
        mt.SetHair(new HairSettings { Style = "sehrlang" });
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 50; i++) mt.Update();
        File.WriteAllText(Path.Combine(folder, "hair.txt"), $"Update mit sehr langen Haaren: {watch.Elapsed.TotalMilliseconds / 50:F1} ms\n");
    }

    /// <summary>Testmodus --clothes: Outfits (Anime weiblich, Cel-Shading) in verschiedenen Posen, bei Wind und Schwung.</summary>
    private static void ClothesTest(string folder)
    {
        Directory.CreateDirectory(folder);
        const int W = 260;
        var outfits = new (string top, string bottom, string shoes, double full)[]
        {
            ("tshirt", "shorts", "schuhe", 100), ("langarm", "hose", "stiefel", 100), ("bandeau", "minirock", "socken", 100),
            ("tanktop", "rock", "schuhe", 100), ("none", "minikleid", "schuhe", 130), ("tshirt", "kleid", "socken", 100),
            ("langarm", "langkleid", "schuhe", 100), ("none", "langkleid", "none", 200),
        };
        var cols = new (double yaw, double wind, double dir, double lift, string pose)[]
        {
            (0, 0, 0, 0, "Neutral stehen (A-Pose)"), (35, 25, 30, 0, "Neutral stehen (A-Pose)"), (90, 25, 0, 0, "Gehen"),
            (35, 0, 0, 0, "Sitzen (Stuhl)"), (0, 70, 90, 0, "Neutral stehen (A-Pose)"), (20, 10, 0, 85, "Neutral stehen (A-Pose)"),
        };
        var sw = new System.Diagnostics.Stopwatch();
        int updates = 0;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int r = 0; r < outfits.Length; r++)
                for (int c = 0; c < cols.Length; c++)
                {
                    var o = outfits[r]; var col = cols[c];
                    var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
                    m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF8, 0xE2, 0xD4);
                    m.HairColor = PoseStudio.Geometry.Color.FromRgb(0x6A, 0x4A, 0x36);
                    m.SetPose(Presets.All.First(p => p.Name == col.pose).ToPose());
                    m.SetHair(new HairSettings { Style = "schulter", Wind = col.wind, WindDirection = col.dir, Lift = col.lift });
                    m.SetClothing(new ClothingSettings { Top = o.top, Bottom = o.bottom, Shoes = o.shoes, Fullness = o.full, TopColor = "#EDE7DA", BottomColor = r % 2 == 0 ? "#3E4C6E" : "#8A3346" });
                    m.GroundToFloor();
                    sw.Start(); m.Update(); sw.Stop(); updates++;
                    var pel = m.PelvisWorld;
                    var cam = new OrbitCamera { Yaw = col.yaw, Pitch = 5, Distance = 3.3, Target = new P3(pel.X, (m.ComputeMinY() + m.ComputeMaxY()) / 2, pel.Z) };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = true, Light = new LightSettings { Toon = true }, Background = System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE) }, W, W),
                        new Rect(c * W, r * W, W, W));
                }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * cols.Length, W * outfits.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "clothes.jpg"), 90);
        // Sitzen aus der Nähe (Rock knielang): vorne, schräg, seitlich, von oben, von unten
        {
            var views = new (double yaw, double pitch)[] { (0, 5), (45, 10), (90, 5), (20, 70), (0, -40) };
            var dvs = new System.Windows.Media.DrawingVisual();
            using (var dc = dvs.RenderOpen())
                for (int c = 0; c < views.Length; c++)
                {
                    var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
                    m.SetPose(Presets.All.First(p => p.Name == "Sitzen (Stuhl)").ToPose());
                    m.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = "rock", Shoes = "schuhe", BottomColor = "#8A3346" });
                    m.GroundToFloor();
                    var pel = m.PelvisWorld;
                    var cam = new OrbitCamera { Yaw = views[c].yaw, Pitch = views[c].pitch, Distance = 1.6, Target = new P3(pel.X, pel.Y - 0.1, pel.Z + 0.15) };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings { Toon = true }, Background = System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE) }, W, W),
                        new Rect(c * W, 0, W, W));
                }
            var rs = new System.Windows.Media.Imaging.RenderTargetBitmap(W * views.Length, W, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rs.Render(dvs);
            SceneFactory.SaveJpeg(rs, Path.Combine(folder, "sitting.jpg"), 90);
            var md = new Mannequin(); md.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
            md.SetPose(Presets.All.First(p => p.Name == "Sitzen (Stuhl)").ToPose());
            md.SetClothing(new ClothingSettings { Bottom = "rock" }); md.GroundToFloor();
            File.WriteAllText(Path.Combine(folder, "skirt-debug.txt"), md.DebugSkirt());
        }
        File.WriteAllText(Path.Combine(folder, "clothes.txt"), $"Update mit Kleidung und Haaren: {sw.Elapsed.TotalMilliseconds / updates:F1} ms\n");
    }

    /// <summary>Testmodus --seat: Sitzblock bei allen Sitz-/Knie-Vorlagen und beim Stehen (mit und ohne Rock).</summary>
    private static void SeatTest(string folder)
    {
        Directory.CreateDirectory(folder);
        const int W = 260;
        var poses = new[] { "Sitzen (Stuhl)", "Lässig sitzen (Bein überschlagen)", "Sitzen am Boden (Knie angezogen)", "Schneidersitz", "Fersensitz", "Knien (ein Knie)", "Hocke", "Neutral stehen (A-Pose)" };
        var rows = new (string bottom, double yaw)[] { ("none", 40), ("kleid", 40), ("langkleid", 90) };
        var log = new System.Text.StringBuilder();
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int r = 0; r < rows.Length; r++)
                for (int c = 0; c < poses.Length; c++)
                {
                    var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
                    m.SetPose(Presets.All.First(p => p.Name == poses[c]).ToPose());
                    m.SetHair(new HairSettings { Style = "schulter", Wind = 0 });
                    m.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = rows[r].bottom, Shoes = "schuhe", BottomColor = "#8A3346" });
                    m.GroundToFloor();
                    if (r == 0) log.AppendLine($"{poses[c]}: Block {(m.HasSeat ? "ja" : "nein")}");
                    var pel = m.PelvisWorld;
                    var cam = new OrbitCamera { Yaw = rows[r].yaw, Pitch = 8, Distance = 3.0, Target = new P3(pel.X, (m.ComputeMinY() + m.ComputeMaxY()) / 2, pel.Z) };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = true, Shadow = true, Light = new LightSettings { Toon = true }, Background = System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE) }, W, W),
                        new Rect(c * W, r * W, W, W));
                }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * poses.Length, W * rows.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "seat.jpg"), 90);
        File.WriteAllText(Path.Combine(folder, "seat.txt"), log.ToString());
    }

    /// <summary>Testmodus --perf: Rechenzeit von Mannequin.Update je Ausstattung (Mittel über 40 Aufrufe).</summary>
    private static void PerfTest(string file)
    {
        var sb = new System.Text.StringBuilder();
        var cases = new (string name, bool hair, string hairStyle, string bottom, bool seat, string pose)[]
        {
            ("nackt, ohne Haare, ohne Block", false, "kurz", "none", false, "Neutral stehen (A-Pose)"),
            ("Haare kurz", true, "kurz", "none", false, "Neutral stehen (A-Pose)"),
            ("Haare lang", true, "lang", "none", false, "Neutral stehen (A-Pose)"),
            ("Haare sehr lang", true, "sehrlang", "none", false, "Neutral stehen (A-Pose)"),
            ("Rock knielang (ohne Haare)", false, "kurz", "rock", false, "Neutral stehen (A-Pose)"),
            ("Kleid lang (ohne Haare)", false, "kurz", "langkleid", false, "Neutral stehen (A-Pose)"),
            ("Sitzblock, sitzend (ohne Haare)", false, "kurz", "none", true, "Sitzen (Stuhl)"),
            ("Haare lang + Kleid lang + Block, sitzend", true, "lang", "langkleid", true, "Sitzen (Stuhl)"),
        };
        foreach (var c in cases)
        {
            var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, c.hair, new Proportions());
            m.SetHair(new HairSettings { Style = c.hairStyle });
            m.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = c.bottom });
            m.SetSeatBlock(c.seat);
            m.SetPose(Presets.All.First(p => p.Name == c.pose).ToPose());
            m.Update();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 40; i++) m.Update();
            m.FreezeDynamics = true; m.Update();
            var swf = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 40; i++) m.Update();
            m.FreezeDynamics = false;
            sb.AppendLine($"{c.name}: {sw.Elapsed.TotalMilliseconds / 40:F1} ms, eingefroren {swf.Elapsed.TotalMilliseconds / 40:F1} ms");
            // Schatten/Konturen wie in der Vorschau nach jeder Änderung
            var cam = new OrbitCamera();
            foreach (var toon in new[] { false, true })
            {
                var light = new LightSettings { Toon = toon };
                var o = new SceneOptions { Light = light, ShadowResolution = 640 };
                var figs = new[] { m };
                SelfShadow.Apply(figs, cam, light); Outline.Create(figs, cam, light); SceneFactory.CreateFloor(o, figs, cam);
                double tS = 0, tO = 0, tF = 0;
                for (int i = 0; i < 5; i++)
                {
                    var s1 = System.Diagnostics.Stopwatch.StartNew(); SelfShadow.Apply(figs, cam, light); tS += s1.Elapsed.TotalMilliseconds;
                    s1.Restart(); Outline.Create(figs, cam, light); tO += s1.Elapsed.TotalMilliseconds;
                    s1.Restart(); SceneFactory.CreateFloor(o, figs, cam); tF += s1.Elapsed.TotalMilliseconds;
                }
                sb.AppendLine($"    {(toon ? "Cel" : "normal")}: Eigenschatten {tS / 5:F0} ms, Konturen {tO / 5:F0} ms, Bodenschatten {tF / 5:F0} ms, Punkte {m.WorldMeshes().Sum(x => x.Mesh.Positions.Count)}");
            }
        }
        File.WriteAllText(file, sb.ToString());
    }

    /// <summary>Testmodus --look: dieselbe Szene in allen Darstellungen (Normal, Cel, 2D flach, Strichzeichnung).</summary>
    private static void LookTest(string folder)
    {
        Directory.CreateDirectory(folder);
        const int W = 320;
        var poses = new[] { "Kontrapost", "Sitzen (Stuhl)", "Tanzen" };
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int r = 0; r < poses.Length; r++)
                for (int c = 0; c < 4; c++)
                {
                    var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
                    m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF8, 0xE2, 0xD4);
                    m.HairColor = PoseStudio.Geometry.Color.FromRgb(0xC9, 0x8A, 0x4E);
                    m.SetPose(Presets.All.First(p => p.Name == poses[r]).ToPose());
                    m.SetHair(new HairSettings { Style = "lang", Wind = 30 });
                    m.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = r == 1 ? "rock" : "kleid", Shoes = "socken", TopColor = "#F2EEE6", BottomColor = "#5B6FA8" });
                    m.GroundToFloor();
                    var pel = m.PelvisWorld;
                    var cam = new OrbitCamera { Yaw = 25, Pitch = 5, Distance = 3.1, Target = new P3(pel.X, (m.ComputeMinY() + m.ComputeMaxY()) / 2, pel.Z) };
                    var light = new LightSettings { Toon = c > 0, ToonStyle = Math.Max(0, c - 1) };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = c < 2, Light = light, Background = System.Windows.Media.Colors.White }, W, W),
                        new Rect(c * W, r * W, W, W));
                }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * 4, W * poses.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "looks.jpg"), 92);
    }

    /// <summary>Testmodus --shape: Körperform-Regler (Anime weiblich/männlich, 2D flach) mit und ohne Kleidung.</summary>
    private static void ShapeTest(string folder)
    {
        Directory.CreateDirectory(folder);
        const int W = 260;
        var cases = new (string name, Action<Proportions> set)[]
        {
            ("Standard", p => { }), ("Brust 50", p => p.Bust = 50), ("Brust 170", p => p.Bust = 170),
            ("Taille 75, Hüfte 135", p => { p.Waist = 75; p.Hips = 135; }), ("Gesäß 150", p => p.Glutes = 150),
            ("Bauch 160", p => p.Belly = 160), ("Oberschenkel 140, Waden 130", p => { p.Thighs = 140; p.Calves = 130; }),
            ("Oberarme 160", p => p.UpperArms = 160), ("Hals 140, Hände 125", p => { p.Neck = 140; p.Hands = 125; }),
        };
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int r = 0; r < 2; r++)
                for (int c = 0; c < cases.Length; c++)
                {
                    var props = new Proportions { HeightCm = 160 }; cases[c].set(props);
                    var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, props);
                    m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF8, 0xE2, 0xD4);
                    m.SetHair(new HairSettings { Style = "zopf", Wind = 0 });
                    if (r == 1) m.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = "minirock", Shoes = "socken" });
                    m.SetPose(Presets.All.First(p => p.Name == "Kontrapost").ToPose()); m.GroundToFloor();
                    var pel = m.PelvisWorld;
                    var cam = new OrbitCamera { Yaw = 35, Pitch = 5, Distance = 3.0, Target = new P3(pel.X, (m.ComputeMinY() + m.ComputeMaxY()) / 2, pel.Z) };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings { Toon = true, ToonStyle = 1 }, Background = System.Windows.Media.Colors.White }, W, W * 3 / 2),
                        new Rect(c * W, r * W * 3 / 2, W, W * 3 / 2));
                    if (r == 0)
                        dc.DrawText(new System.Windows.Media.FormattedText(cases[c].name, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                            new System.Windows.Media.Typeface("Segoe UI"), 12, System.Windows.Media.Brushes.Black, 1.0), new Point(c * W + 4, 2));
                }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * cases.Length, W * 3, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "shape.jpg"), 90);
    }

    /// <summary>Testmodus --bust: Oberkörper-Nahaufnahmen (vorne, schräg, seitlich) bei Brust 60/100/150, nackt und mit Shirt, Normal und Cel.</summary>
    private static void BustTest(string folder)
    {
        Directory.CreateDirectory(folder);
        const int W = 240;
        var views = new[] { 0.0, 35.0, 90.0 };
        var rows = new (double bust, bool shirt, bool toon, FigureStyle style)[]
        {
            (100, false, false, FigureStyle.AnimeFemale), (60, false, true, FigureStyle.AnimeFemale), (100, false, true, FigureStyle.AnimeFemale),
            (150, false, true, FigureStyle.AnimeFemale), (100, true, true, FigureStyle.AnimeFemale), (100, false, false, FigureStyle.Female),
        };
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int r = 0; r < rows.Length; r++)
            {
                var row = rows[r];
                var m = new Mannequin(); m.SetFigure(row.style, true, new Proportions { HeightCm = 160, Bust = row.bust });
                m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF2, 0xD6, 0xC4);
                m.SetHair(new HairSettings { Style = "zopf", Wind = 0 });
                if (row.shirt) m.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = "rock" });
                m.SetPose(Presets.All.First(p => p.Name == "Neutral stehen (A-Pose)").ToPose());
                var t = m["chest"].World.Transform(new P3(0, 0.12, 0.05));
                for (int c = 0; c < views.Length; c++)
                {
                    var cam = new OrbitCamera { Yaw = views[c], Pitch = 5, Distance = 1.1, Target = t };
                    dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings { Toon = row.toon }, Background = System.Windows.Media.Color.FromRgb(0xF4, 0xF4, 0xF4) }, W, W),
                        new Rect(c * W, r * W, W, W));
                }
            }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * views.Length, W * rows.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "bust.jpg"), 90);
    }

    /// <summary>Testmodus --swarm-test &lt;Ordner&gt; &lt;URL&gt;: Verbindung, Listen, Übernahme aus der Historie, ein kleines Bild generieren, Historie prüfen, nachbessern.</summary>
    private static async Task SwarmTest(string folder, string url)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        void L(string s) { log.AppendLine(s); File.WriteAllText(Path.Combine(folder, "swarm.txt"), log.ToString()); }
        using var c = new PoseStudio.Swarm.SwarmClient(url);
        try
        {
            L("Version: " + await c.ConnectAsync());
            var models = await c.ListModelsAsync("Stable-Diffusion"); var loras = await c.ListModelsAsync("LoRA");
            L($"Modelle {models.Count}, LoRAs {loras.Count}, mit Vorschaubild {models.Count(m => m.PreviewUrl != null)}/{loras.Count(m => m.PreviewUrl != null)}, LoRAs mit Trigger {loras.Count(l => !string.IsNullOrWhiteSpace(l.Trigger))}");
            var thumb = await PoseStudio.Swarm.ThumbCache.LoadAsync(loras[0].PreviewUrl!, 128);
            L($"Vorschaubild geladen: {thumb != null} ({loras[0].Name})");
            var hist = await c.ListHistoryAsync(5);
            L($"Historie: {hist.Count} Bilder, neuestes {hist[0].Src}");
            var s = new PoseStudio.Swarm.SwarmSettings { Url = url, SideLength = 768, Count = 1, Creativity = 0.6 };
            s.ImportFrom(hist[0].Params!, hist[0].OriginalPrompt);
            s.SideLength = 768; s.Count = 1;
            L($"Übernommen: Modell {s.Model}, LoRAs {string.Join(", ", s.Loras.Select(l => l.Name + "@" + l.Weight))}, Steps {s.Steps}, Sampler {s.Sampler}, weitere {s.Base?.Count}: {string.Join(", ", s.Base!.Select(x => x.Key))}");
            L($"Refiner-Vorgabe: {s.RefinerMethod}, Anteil {s.RefinerControl}, ×{s.RefinerUpscale}, {s.RefinerUpscaleMethod}");
            // Szene: Anime-Figur, Cel-Shading, sitzend mit Rock
            var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
            m.BodyColor = PoseStudio.Geometry.Color.FromRgb(0xF8, 0xE2, 0xD4);
            m.SetHair(new HairSettings { Style = "lang", Wind = 30 });
            m.SetClothing(new ClothingSettings { Top = "tshirt", Bottom = "rock", Shoes = "socken" });
            m.SetPose(Presets.All.First(p => p.Name == "Peace-Zeichen").ToPose()); m.GroundToFloor();
            var (w, h) = s.SizeFor(16.0 / 9);
            var pel = m.PelvisWorld;
            var cam = new OrbitCamera { Yaw = 15, Pitch = 5, Distance = 3.2, Target = new P3(pel.X, (m.ComputeMinY() + m.ComputeMaxY()) / 2, pel.Z) };
            var bmp = SceneFactory.Render(m, cam, new SceneOptions { Floor = true, Shadow = true, Light = new LightSettings { Toon = true }, Background = System.Windows.Media.Color.FromRgb(0xEE, 0xEE, 0xEE) }, w, h);
            SceneFactory.SavePng(bmp, Path.Combine(folder, "init.png"));
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(new System.Windows.Media.Imaging.FormatConvertedBitmap(bmp, System.Windows.Media.PixelFormats.Bgr24, null, 0)));
            using var ms = new MemoryStream(); enc.Save(ms);
            var p = s.BuildParams("data:image/png;base64," + Convert.ToBase64String(ms.ToArray()), w, h, null);
            L($"Auftrag: {w}x{h}, Schlüssel: {string.Join(", ", p.Select(x => x.Key))}");
            p["seed"] = (long)Random.Shared.Next(1, int.MaxValue); long sent = p["seed"]!.GetValue<long>();
            var sw = System.Diagnostics.Stopwatch.StartNew(); int prog = 0;
            var res = await c.GenerateAsync(p, new Progress<PoseStudio.Swarm.SwarmProgress>(_ => prog++), CancellationToken.None);
            L($"Generiert in {sw.Elapsed.TotalSeconds:F0} s, Fortschrittsmeldungen {prog}, Bilder {res.Count}: {string.Join(", ", res.Select(r => r.Path))}");
            var bytes = await c.DownloadAsync(res[0].Path);
            File.WriteAllBytes(Path.Combine(folder, "result.png"), bytes);
            long seed = -1;
            if (res[0].Metadata != null && System.Text.Json.Nodes.JsonNode.Parse(res[0].Metadata!) is System.Text.Json.Nodes.JsonObject meta) seed = long.Parse(meta["sui_image_params"]!["seed"]!.ToString());
            var looked = await c.LookupSeedAsync(res[0].Path);
            L($"Heruntergeladen {bytes.Length} Bytes, Seed gesendet {sent}, aus Rückmeldung {seed}, aus Historie {looked}");
            seed = looked ?? sent;
            var hist2 = await c.ListHistoryAsync(3);
            L($"In der Historie: {hist2.Any(x => res[0].Path.Contains(x.Src.Replace(" ", "%20")) || res[0].Path.EndsWith(x.Src))} (neuestes jetzt {hist2[0].Src})");
            s.RefinerUpscale = 1.5;
            var r2 = await c.GenerateAsync(s.BuildRefine(p, seed), null, CancellationToken.None);
            var b2 = await c.DownloadAsync(r2[0].Path);
            File.WriteAllBytes(Path.Combine(folder, "refined.png"), b2);
            var bi = PoseStudio.Swarm.ThumbCache.Decode(b2, 0);
            L($"Nachgebessert: {r2[0].Path}, {bi.PixelWidth}x{bi.PixelHeight}, Seed laut Historie {await c.LookupSeedAsync(r2[0].Path)}");
        }
        catch (Exception ex) { L("FEHLER: " + ex); }
    }

    /// <summary>Testmodus --swarm-cn &lt;Ordner&gt; &lt;URL&gt; [Pose] [Stärke]: gleiche Seed/Prompt ohne und mit anima_3dpose (ohne Init Image).</summary>
    private static async Task SwarmCnTest(string folder, string url, string pose, double strength)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        void L(string s) { log.AppendLine(s); File.WriteAllText(Path.Combine(folder, "cn.txt"), log.ToString()); }
        using var c = new PoseStudio.Swarm.SwarmClient(url);
        try
        {
            await c.ConnectAsync();
            var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
            m.SetPose(Presets.All.First(p => p.Name == pose).ToPose()); m.GroundToFloor();
            const int w = 832, h = 1216;
            var pel = m.PelvisWorld;
            var cam = new OrbitCamera { Yaw = 10, Pitch = 5, Distance = 3.6, Target = new P3(pel.X, (m.ComputeMinY() + m.ComputeMaxY()) / 2, pel.Z) };
            var ctl = SceneFactory.RenderControl(new[] { m }, cam, SceneFactory.ControlMode.Pose3D, w, h);
            SceneFactory.SavePng(ctl, Path.Combine(folder, "control.png"));
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(new System.Windows.Media.Imaging.FormatConvertedBitmap(ctl, System.Windows.Media.PixelFormats.Bgr24, null, 0)));
            using var ms = new MemoryStream(); enc.Save(ms);
            string dataUrl = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            var baseP = new System.Text.Json.Nodes.JsonObject
            {
                ["prompt"] = "1girl, solo, white dress, simple background, full body, anime", ["negativeprompt"] = "worst quality, bad quality, lowres",
                ["model"] = "ghostbubblemango", ["images"] = 1, ["seed"] = 777, ["steps"] = 21, ["cfgscale"] = 4.0, ["width"] = w, ["height"] = h, ["aspectratio"] = "Custom",
            };
            foreach (var withCn in new[] { false, true })
            {
                var p = (System.Text.Json.Nodes.JsonObject)baseP.DeepClone();
                if (withCn) { p["controlnetimageinput"] = dataUrl; p["controlnetmodel"] = "anima_3dpose_6200"; p["controlnetstrength"] = strength; p["controlnetstart"] = 0.0; p["controlnetend"] = 1.0; p["controlnetpreprocessor"] = "None"; }
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var res = await c.GenerateAsync(p, null, CancellationToken.None);
                File.WriteAllBytes(Path.Combine(folder, withCn ? "mit_cn.png" : "ohne_cn.png"), await c.DownloadAsync(res[0].Path));
                L($"{(withCn ? "mit" : "ohne")} ControlNet: {sw.Elapsed.TotalSeconds:F0} s, {res[0].Path}");
            }
        }
        catch (Exception ex) { L("FEHLER: " + ex.Message); }
    }

    private static async Task NoiseSwarmTest(string folder, string url, double creativity, string? spec)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        void L(string s) { log.AppendLine(s); File.WriteAllText(Path.Combine(folder, "noise.txt"), log.ToString()); }
        using var c = new PoseStudio.Swarm.SwarmClient(url);
        try
        {
            await c.ConnectAsync();
            var m = new Mannequin(); m.SetFigure(FigureStyle.AnimeFemale, true, new Proportions { HeightCm = 160 });
            m.SetPose(Presets.All.First(p => p.Name == "Neutral stehen (A-Pose)").ToPose()); m.GroundToFloor();
            const int w = 832, h = 1216;
            var pel = m.PelvisWorld;
            var cam = new OrbitCamera { Yaw = 15, Pitch = 8, Distance = 4.2, Target = new P3(pel.X, (m.ComputeMinY() + m.ComputeMaxY()) / 2, pel.Z) };
            var bg = System.Windows.Media.Color.FromRgb(0xB8, 0xC4, 0xD0);
            var baseImg = SceneFactory.Render(m, cam, new SceneOptions { Background = bg, FloorBase = bg, Floor = true, Shadow = true, ShadowResolution = 2048 }, w, h);
            var mask = SceneFactory.Render(m, cam, new SceneOptions { Background = System.Windows.Media.Colors.Transparent, Transparent = true, Floor = false, Shadow = false, ShadowResolution = 512 }, w, h);
            var maskBytes = SceneFactory.AlphaMask(mask); double hz = SceneFactory.HorizonRow(cam, h);
            System.Windows.Media.Imaging.BitmapSource N(double op, bool mono, int g, double? floorOp = null, int? floorG = null) =>
                SceneFactory.ApplyNoise(baseImg, maskBytes, hz, new PoseStudio.Swarm.NoiseSettings(op, g, floorOp ?? op, floorG ?? g, mono), 5);
            var variants = new (string Name, System.Windows.Media.Imaging.BitmapSource Img, double SwarmNoise)[]
            {
                ("1 ohne Rauschen", baseImg, 0),
                ("2 fein bunt 0.5", N(0.5, false, 1), 0),
                ("3 fein sw 0.5", N(0.5, true, 1), 0),
                ("4 grob 8px bunt 0.6", N(0.6, false, 8), 0),
                ("5 grob 32px bunt 0.6", N(0.6, false, 32), 0),
                ("6 SwarmUI Init Image Noise 1", baseImg, 1.0),
            };
            if (spec != null)
            {
                // z. B. "f0.2,m0.2,g16:0.3" – f = fein bunt, m = fein s/w, gN:x = Körnung N px bunt, Deckkraft x
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                variants = spec.Split(',').Select((t, i) =>
                {
                    if (t[0] == 's')   // sG:x:G:x = Hintergrund Körnung/Deckkraft, Boden Körnung/Deckkraft
                    {
                        var q = t[1..].Split(':');
                        return ($"r{i + 1} {t.Replace(':', '_')}", N(double.Parse(q[1], inv), false, int.Parse(q[0], inv), double.Parse(q[3], inv), int.Parse(q[2], inv)), 0.0);
                    }
                    int grain = 1; bool mono = t[0] == 'm'; double op;
                    if (t[0] == 'g') { var parts = t[1..].Split(':'); grain = int.Parse(parts[0], inv); op = double.Parse(parts[1], inv); }
                    else op = double.Parse(t[1..], inv);
                    return ($"r{i + 1} {t.Replace(':', '_')}", N(op, mono, grain), 0.0);
                }).ToArray();
            }
            foreach (var v in variants)
            {
                SceneFactory.SaveJpeg(v.Img, Path.Combine(folder, $"init {v.Name}.jpg"), 92);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(new System.Windows.Media.Imaging.FormatConvertedBitmap(v.Img, System.Windows.Media.PixelFormats.Bgr24, null, 0)));
                using var ms = new MemoryStream(); enc.Save(ms);
                var p = new System.Text.Json.Nodes.JsonObject
                {
                    ["prompt"] = "1girl, solo, standing, full body, detailed background, anime", ["negativeprompt"] = "worst quality, bad quality, lowres, simple background",
                    ["model"] = "ghostbubblemango", ["images"] = 1, ["seed"] = 777, ["steps"] = 24, ["cfgscale"] = 4.5, ["width"] = w, ["height"] = h, ["aspectratio"] = "Custom",
                    ["initimage"] = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray()), ["initimagecreativity"] = creativity,
                };
                if (v.SwarmNoise > 0) p["initimagenoise"] = v.SwarmNoise;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var res = await c.GenerateAsync(p, null, CancellationToken.None);
                File.WriteAllBytes(Path.Combine(folder, $"ergebnis {v.Name}.png"), await c.DownloadAsync(res[0].Path));
                L($"{v.Name}: {sw.Elapsed.TotalSeconds:F0} s, {res[0].Path}");
            }
        }
        catch (Exception ex) { L("FEHLER: " + ex); }
    }

    private static void PelvisTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var poses = new[] { "Neutral stehen (A-Pose)", "Gehen", "Sitzen (Stuhl)", "Ausfallschritt" };
        var yaws = new[] { 0.0, 35.0, 90.0, 180.0 };
        const int W = 260;
        foreach (var style in new[] { FigureStyle.Female, FigureStyle.Male })
        {
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen())
                for (int i = 0; i < poses.Length; i++)
                {
                    var m = new Mannequin(); m.SetFigure(style, true, new Proportions());
                    m.SetPose(Presets.All.First(p => p.Name == poses[i]).ToPose()); m.GroundToFloor();
                    var pel = m.PelvisWorld;
                    for (int v = 0; v < yaws.Length; v++)
                    {
                        var cam = new OrbitCamera { Yaw = yaws[v], Pitch = 5, Distance = 1.3, Target = new P3(pel.X, pel.Y - 0.08, pel.Z) };
                        dc.DrawImage(SceneFactory.Render(m, cam, new SceneOptions { Floor = false, Shadow = true }, W, W), new Rect(v * W, i * W, W, W));
                    }
                }
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W * yaws.Length, W * poses.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            rtb.Render(dv);
            SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"pelvis-{style}.jpg"), 88);
        }
    }

    /// <summary>Testmodus --hands: alle Handhaltungen als Nahaufnahme, Griff um ein Objekt, Prüfwerte in hands.txt.</summary>
    private static void HandsTest(string folder, FigureStyle style)
    {
        Directory.CreateDirectory(folder);
        var log = new System.Text.StringBuilder();
        var m = new Mannequin();
        m.SetFigure(style, true, new Proportions { HeightCm = 178 });
        var basePose = new PoseData();
        basePose.Joints["shoulder_l"] = new double[] { 70, 20, 0 };
        basePose.Joints["elbow_l"] = new double[] { 30, 0, 0 };
        basePose.Joints["shoulder_r"] = new double[] { 70, 20, 0 };
        basePose.Joints["elbow_r"] = new double[] { 30, 0, 0 };
        var opts = new SceneOptions { Floor = false, Shadow = false };
        var gestures = HandGesture.All;
        const int W = 300;
        int cols = 4, rows = (gestures.Count + 1) / 2 + 1;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            for (int i = 0; i < gestures.Count; i++)
            {
                m.SetPose(basePose);
                m.ApplyGesture(1, gestures[i]);
                m.ApplyGesture(-1, gestures[i]);
                m.Update();
                var w = m["wrist_l"].World;
                var c = w.Transform(new P3(0, -0.07, 0));
                for (int v = 0; v < 2; v++)
                {
                    var cam = new OrbitCamera { Yaw = v == 0 ? -60 : 120, Pitch = 15, Distance = 0.55, Target = c };
                    var rect = new Rect(((i % 2) * 2 + v) * W, (i / 2) * W, W, W);
                    dc.DrawImage(SceneFactory.Render(m, cam, opts, W, W), rect);
                }
                dc.DrawText(new System.Windows.Media.FormattedText(gestures[i].Name, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new System.Windows.Media.Typeface("Segoe UI"), 16, System.Windows.Media.Brushes.Black, 1.0), new Point((i % 2) * 2 * W + 6, (i / 2) * W + 4));
                // Spiegelgleichheit links/rechts: Fingerspitzen relativ zum Handgelenk
                double asym = 0;
                foreach (var f in new[] { "thumb3", "index3", "pinky3" })
                {
                    var pl = m[f + "_l"].World.Transform(new P3()) - m["wrist_l"].World.Transform(new P3());
                    var pr = m[f + "_r"].World.Transform(new P3()) - m["wrist_r"].World.Transform(new P3());
                    asym = Math.Max(asym, Math.Abs(pl.Length - pr.Length));
                }
                log.AppendLine($"{gestures[i].Name}: Asymmetrie {asym * 1000:F2} mm");
            }
            // Griff um ein Schwert (rechte Hand) und Stab beidhändig
            int gi = gestures.Count;
            foreach (var (type, hold, k) in new[] { (PropType.Sword, HoldMode.Right, 0), (PropType.Staff, HoldMode.BothRightTop, 1) })
            {
                m.SetPose(basePose);
                var p = new PropSettings { Type = type, Hold = hold };
                p.ApplyDefaultPlacement();
                m.SetProp(p);
                m.Update();
                var c = m["wrist_r"].World.Transform(new P3(0, -0.07, 0));
                for (int v = 0; v < 2; v++)
                {
                    var cam = new OrbitCamera { Yaw = v == 0 ? 60 : -120, Pitch = 15, Distance = 0.6, Target = c };
                    dc.DrawImage(SceneFactory.Render(m, cam, opts, W, W), new Rect((k * 2 + v) * W, ((gi + 1) / 2) * W, W, W));
                }
                log.AppendLine($"Griff {type}: Abstand Hand–Griff {m.LastGripError * 1000:F1} mm, Zeigefinger-Beugen {m["index1_r"].SideValue:F0}/{m["index2_r"].SideValue:F0}/{m["index3_r"].SideValue:F0}, Daumen {m["thumb1_r"].BendValue:F0}/{m["thumb1_r"].SideValue:F0}/{m["thumb2_r"].SideValue:F0}/{m["thumb3_r"].SideValue:F0}");
            }
            m.SetProp(new PropSettings());
            log.AppendLine($"Nach Loslassen: Zeigefinger {m["index2_r"].SideValue:F0}");
        }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(cols * W, rows * W, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"hands-{style}.jpg"), 90);

        // Daumen abspreizen: Spitze soll sich vom Zeigefinger-Grundgelenk entfernen
        m.SetPose(basePose);
        double Dist() => (m["thumb3_l"].World.Transform(new P3()) - m["index1_l"].World.Transform(new P3())).Length;
        double d0 = Dist();
        m.SetThumbSpread(1, 60); m.Update();
        log.AppendLine($"Daumen abspreizen: Abstand Daumen–Zeigefinger {d0 * 1000:F0} → {Dist() * 1000:F0} mm");
        // Spiegeln
        m.SetPose(basePose); m.ApplyGesture(1, gestures.First(g => g.Name == "Zeigen")); m.Mirror();
        log.AppendLine($"Spiegeln: rechter Zeigefinger {m["index2_r"].SideValue:F0}, Mittelfinger {m["middle2_r"].SideValue:F0}, linker Mittelfinger {m["middle2_l"].SideValue:F0}");
        File.AppendAllText(Path.Combine(folder, "hands.txt"), $"== {style}\n" + log);
    }

    private static void SittingTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var names = new[] { "Sitzen (Stuhl)", "Sitzen am Boden (Knie angezogen)", "Schneidersitz", "Hocke" };
        var m = new Mannequin();
        m.SetFigure(FigureStyle.Female, false, new Proportions { HeightCm = 168 });
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int i = 0; i < names.Length; i++)
            {
                m.SetPose(Presets.All.First(p => p.Name == names[i]).ToPose()); m.GroundToFloor();
                var pel = m.PelvisWorld;
                for (int v = 0; v < 2; v++)
                {
                    var cam = new OrbitCamera { Yaw = v == 0 ? 40 : 110, Pitch = 12, Distance = 1.9, Target = new P3(pel.X, pel.Y - 0.05, pel.Z + 0.1) };
                    dc.DrawImage(SceneFactory.RenderControl(new[] { m }, cam, SceneFactory.ControlMode.Pose3D, 400, 400), new Rect(v * 400, i * 400, 400, 400));
                }
            }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(800, 1600, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "sitting.jpg"), 90);
    }

    private static void ControlNetTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var setup = new[]
        {
            (FigureStyle.Female, 11, -0.95, 0.2, 15.0),   // Hände hinter dem Kopf
            (FigureStyle.Female, 35, -0.2, -0.3, 0.0),    // Tanzen
            (FigureStyle.Female, 8, 0.75, -0.6, -20.0),   // Hände in den Hüften
            (FigureStyle.Male, 22, 0.45, 0.5, -25.0),     // am Boden sitzen
        };
        var figs = new List<Mannequin>();
        foreach (var (style, preset, x, z, rot) in setup)
        {
            var m = new Mannequin();
            m.SetFigure(style, true, new Proportions { HeightCm = style == FigureStyle.Female ? 168 : 180 });
            var pose = Presets.All[preset].ToPose();
            pose.Joints["pelvis"] = new[] { pose.Joints.TryGetValue("pelvis", out var pv) ? pv[0] : 0, pv?[1] ?? 0, rot };
            m.SetPose(pose);
            m.RootPosition = new V3(x, m.RootPosition.Y, z);
            m.GroundToFloor();
            figs.Add(m);
        }
        var cam = new OrbitCamera { Yaw = 0, Pitch = 6, Distance = 7.6, Target = new P3(0, 0.85, 0) };
        SceneFactory.SavePng(SceneFactory.RenderControl(figs, cam, SceneFactory.ControlMode.Pose3D, 768, 1152), Path.Combine(folder, "cn_3dpose.png"));
        SceneFactory.SavePng(SceneFactory.RenderControl(figs, cam, SceneFactory.ControlMode.Regions, 768, 1152), Path.Combine(folder, "cn_regions.png"));
        SceneFactory.SaveJpeg(SceneFactory.Render(figs, cam, new SceneOptions(), 768, 1152), Path.Combine(folder, "normal.jpg"), 90);
    }

    private static void PropSheet(string folder, string style)
    {
        Directory.CreateDirectory(folder);
        var m = new Mannequin();
        m.SetFigure(Enum.Parse<FigureStyle>(style), true, new Proportions());
        var types = Enum.GetValues<PropType>().Where(t => t != PropType.None).ToList();
        var holds = new[] { HoldMode.Right, HoldMode.BothRightTop };
        const int cw = 260, ch = 340;
        var opts = new SceneOptions { Floor = true, Shadow = true, Light = new LightSettings { CastShadow = false } };
        var dv = new System.Windows.Media.DrawingVisual();
        var log = new System.Text.StringBuilder();
        using (var dc = dv.RenderOpen())
            for (int i = 0; i < types.Count; i++)
                for (int h = 0; h < holds.Length; h++)
                {
                    m.SetPose(Presets.All[0].ToPose());
                    var p = new PropSettings { Type = types[i], Hold = holds[h] };
                    p.ApplyDefaultPlacement();
                    m.SetProp(p);
                    m.GroundToFloor();
                    log.AppendLine($"{types[i]} {holds[h]}: Griff-Fehler {m.LastGripError * 100:F1} cm");
                    var pel = m.PelvisWorld;
                    var cam = new OrbitCamera { Yaw = 30, Pitch = 8, Target = new P3(pel.X, 1.0, pel.Z), Distance = 5.6 };
                    double x = (h * 2) * cw, y = i * ch;
                    dc.DrawImage(SceneFactory.Render(m, cam, opts, cw, ch), new Rect(x, y, cw, ch));
                    var hand = m["wrist_r"].World.Transform(new P3(0, -0.08, 0));
                    var cam2 = new OrbitCamera { Yaw = 50, Pitch = 10, Target = hand, Distance = 0.9 };
                    dc.DrawImage(SceneFactory.Render(m, cam2, opts, cw, ch), new Rect(x + cw, y, cw, ch));
                    dc.DrawText(new System.Windows.Media.FormattedText($"{types[i]} / {holds[h]}", System.Globalization.CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Segoe UI"), 12, System.Windows.Media.Brushes.Black, 1.0), new Point(x + 4, y + 2));
                }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(cw * 4, ch * types.Count, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, $"props_{style}.jpg"), 88);
        File.WriteAllText(Path.Combine(folder, "props.txt"), log.ToString());
    }

    private static void SetSheet(string folder)
    {
        Directory.CreateDirectory(folder);
        var m = new Mannequin();
        m.SetFigure(FigureStyle.Male, true, new Proportions());
        m.SetPose(Presets.All[2].ToPose()); m.GroundToFloor();
        var types = Enum.GetValues<SetType>().Where(t => t != SetType.None).ToList();
        const int cw = 640, ch = 360;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
            for (int i = 0; i < types.Count; i++)
                for (int v = 0; v < 2; v++)
                {
                    var set = new SetSettings { Type = types[i], Floor = i % 2 == 0 ? "Wood" : "Tiles" };
                    var o = new SceneOptions { Floor = false, Shadow = true, ShadowResolution = 1024, Set = set,
                        Light = new LightSettings { Azimuth = v == 0 ? 50 : -60, Elevation = 40, Softness = 25 } };
                    var cam = new OrbitCamera { Yaw = v == 0 ? 25 : 160, Pitch = 8, Distance = 5.2, Target = new P3(0, 1.0, 0) };
                    dc.DrawImage(SceneFactory.Render(m, cam, o, cw, ch), new Rect(v * cw, i * ch, cw, ch));
                    dc.DrawText(new System.Windows.Media.FormattedText(types[i].ToString(), System.Globalization.CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight, new System.Windows.Media.Typeface("Segoe UI"), 14, System.Windows.Media.Brushes.Black, 1.0), new Point(v * cw + 6, i * ch + 4));
                }
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(cw * 2, ch * types.Count, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "sets.jpg"), 88);
    }

    private static void SelfTest(string folder)
    {
        Directory.CreateDirectory(folder);
        var m = new Mannequin();
        var opts = new SceneOptions { Floor = false, Shadow = true };
        int[] presets = { 0, 2, 4, 6, 8, 3 };
        var styles = new[] { FigureStyle.Mannequin, FigureStyle.Male, FigureStyle.Female };
        const int cw = 240, ch = 360;
        var dv = new System.Windows.Media.DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(System.Windows.Media.Brushes.White, null, new Rect(0, 0, cw * presets.Length * 2, ch * styles.Length + 320));
            for (int si = 0; si < styles.Length; si++)
            {
                m.SetFigure(styles[si], true, new Proportions { HeightCm = styles[si] == FigureStyle.Female ? 168 : 180 });
                for (int pi = 0; pi < presets.Length; pi++)
                {
                    m.SetPose(Presets.All[presets[pi]].ToPose());
                    m.GroundToFloor();
                    for (int v = 0; v < 2; v++)
                    {
                        var cam = new OrbitCamera { Yaw = v == 0 ? 25 : 100, Target = new P3(0, 0.9, 0), Distance = 4.6 };
                        var bmp = SceneFactory.Render(m, cam, opts, cw, ch);
                        dc.DrawImage(bmp, new Rect((pi * 2 + v) * cw, si * ch, cw, ch));
                    }
                }
            }
            // Gesichter in Nahaufnahme
            int x = 0;
            foreach (var st in new[] { FigureStyle.Male, FigureStyle.Female })
            {
                m.SetFigure(st, true, new Proportions());
                m.SetPose(Presets.All[0].ToPose()); m.GroundToFloor();
                foreach (var yaw in new[] { 0.0, 35.0, 90.0 })
                {
                    var head = m["head"].World.Transform(new P3(0, 0.1, 0));
                    var cam = new OrbitCamera { Yaw = yaw, Pitch = 0, Target = head, Distance = 1.1 };
                    dc.DrawImage(SceneFactory.Render(m, cam, opts, 320, 320), new Rect(x, styles.Length * ch, 320, 320));
                    x += 320;
                }
            }
            // Proportionen-Test: lange Beine, kurze Arme, großer Kopf
            m.SetFigure(FigureStyle.Male, false, new Proportions { HeightCm = 150, Leg = 125, Arm = 80, Head = 130, Build = 140 });
            m.SetPose(Presets.All[1].ToPose()); m.GroundToFloor();
            dc.DrawImage(SceneFactory.Render(m, new OrbitCamera(), opts, 320, 320), new Rect(x, styles.Length * ch, 320, 320));
        }
        int W = cw * presets.Length * 2, Hh = ch * styles.Length + 320;
        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(W, Hh, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        rtb.Render(dv);
        SceneFactory.SaveJpeg(rtb, Path.Combine(folder, "styles_sheet.jpg"), 90);

        // Licht & Schattenwurf inkl. Eigenschatten
        var lights = new[] { (35.0, 50.0, 30.0), (90.0, 25.0, 10.0), (180.0, 35.0, 60.0), (20.0, 85.0, 30.0) };
        var rows = new[] { (FigureStyle.Male, 8), (FigureStyle.Mannequin, 7), (FigureStyle.Female, 3) };
        var lv = new System.Windows.Media.DrawingVisual();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (var dc = lv.RenderOpen())
            for (int row = 0; row < rows.Length; row++)
            {
                m.SetFigure(rows[row].Item1, true, new Proportions());
                m.SetPose(Presets.All[rows[row].Item2].ToPose()); m.GroundToFloor();
                for (int i = 0; i < lights.Length; i++)
                {
                    var lo = new SceneOptions { Floor = true, Shadow = true, ShadowResolution = 1024,
                        Light = new LightSettings { Azimuth = lights[i].Item1, Elevation = lights[i].Item2, Softness = lights[i].Item3 } };
                    var cam = new OrbitCamera { Yaw = 30, Pitch = 12, Distance = 4.4, Target = new P3(0, 0.9, 0) };
                    dc.DrawImage(SceneFactory.Render(m, cam, lo, 480, 560), new Rect(i * 480, row * 560, 480, 560));
                }
            }
        var lr = new System.Windows.Media.Imaging.RenderTargetBitmap(1920, 560 * rows.Length, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        lr.Render(lv);
        SceneFactory.SaveJpeg(lr, Path.Combine(folder, "light_sheet.jpg"), 90);
        sw.Stop();
        m.SetFigure(FigureStyle.Male, true, new Proportions()); m.SetPose(Presets.All[8].ToPose()); m.GroundToFloor();
        foreach (var cast in new[] { false, true })
        {
            var lo = new SceneOptions { Floor = false, Shadow = false, Light = new LightSettings { Azimuth = 35, Elevation = 50, CastShadow = cast } };
            var cam = new OrbitCamera { Yaw = 30, Pitch = 5, Distance = 1.6, Target = new P3(0, 1.25, 0) };
            SceneFactory.SaveJpeg(SceneFactory.Render(m, cam, lo, 700, 700), Path.Combine(folder, cast ? "torso_shadow.jpg" : "torso_plain.jpg"), 92);
        }
        var sw2 = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 10; i++) SelfShadow.Apply(m, new OrbitCamera(), new LightSettings());
        File.WriteAllText(Path.Combine(folder, "timing.txt"), $"12 Renderings: {sw.ElapsedMilliseconds} ms, Eigenschatten: {sw2.ElapsedMilliseconds / 10} ms je Berechnung");
    }
}

/// <summary>Windows 11 drosselt Apps, die es für Hintergrundarbeit hält (Effizienzmodus/EcoQoS) und hält sie zeitweise sogar an –
/// Klicks wirken dann wie eingefroren. Pose Studio ist eine Bedien-App und meldet deshalb ausdrücklich: nicht drosseln.</summary>
internal static class PowerThrottling
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE { public uint Version, ControlMask, StateMask; }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PROCESS_POWER_THROTTLING_STATE info, int size);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    private const int ProcessPowerThrottling = 4;
    private const uint ExecutionSpeed = 0x1, IgnoreTimerResolution = 0x4;

    public static void OptOut()
    {
        try
        {
            // ControlMask = diese Arten der Drosselung selbst steuern, StateMask = 0 → aus
            var st = new PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = ExecutionSpeed | IgnoreTimerResolution, StateMask = 0 };
            SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref st, System.Runtime.InteropServices.Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            if (self.PriorityClass is System.Diagnostics.ProcessPriorityClass.Idle or System.Diagnostics.ProcessPriorityClass.BelowNormal)
                self.PriorityClass = System.Diagnostics.ProcessPriorityClass.Normal;
        }
        catch { }
    }
}

/// <summary>Protokolliert Hänger der Oberfläche: dauert eine Aufgabe auf dem UI-Thread länger als 0,5 s, kommt eine Zeile mit Uhrzeit,
/// Dauer, Art der Aufgabe und aktivem Fenster in %APPDATA%\PoseStudio\haenger.log (höchstens 256 KB, dann neu).</summary>
internal static class HangLog
{
    private static readonly Dictionary<System.Windows.Threading.DispatcherOperation, long> Started = new();
    private static readonly System.Reflection.FieldInfo? MethodField =
        typeof(System.Windows.Threading.DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
    public static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PoseStudio", "haenger.log");

    public static void Start(System.Windows.Threading.Dispatcher d)
    {
        d.Hooks.OperationStarted += (_, e) => Started[e.Operation] = System.Diagnostics.Stopwatch.GetTimestamp();
        d.Hooks.OperationAborted += (_, e) => Started.Remove(e.Operation);
        d.Hooks.OperationCompleted += (_, e) =>
        {
            if (!Started.Remove(e.Operation, out long t)) return;
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms < 500) return;
            try
            {
                string what = MethodField?.GetValue(e.Operation) is Delegate del ? del.Method.DeclaringType?.FullName + "." + del.Method.Name : "?";
                string win = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)?.Title ?? "-";
                string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {ms,6:0} ms  {e.Operation.Priority,-12} {what}  [Fenster: {win}]{Environment.NewLine}";
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 256 * 1024) File.Delete(FilePath);
                File.AppendAllText(FilePath, line);
            }
            catch { }
        };
    }
}
