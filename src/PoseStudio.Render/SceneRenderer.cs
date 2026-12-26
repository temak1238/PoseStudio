using System.Numerics;
using Silk.NET.OpenGLES;
using PoseStudio.Model;
using PoseStudio.Rendering;
using G = PoseStudio.Geometry;

namespace PoseStudio.Render;

/// <summary>Wie ein Hintergrundbild in das Bild eingepasst wird (wie WPF-Stretch).</summary>
public enum ImageStretch { None, Fill, Uniform, UniformToFill }

/// <summary>Bild im Speicher (RGBA, Zeile 0 oben), z. B. Hintergrundbild.</summary>
public sealed class GlImage
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required byte[] Rgba { get; init; }
}

/// <summary>Einstellungen eines Bildes (wie SceneOptions im Windows-Programm).</summary>
public sealed class GlSceneOptions
{
    public G.Color Background { get; set; } = G.Color.FromRgb(0xEE, 0xEE, 0xEE);
    /// <summary>Basisfarbe des Bodens (sonst aus dem Hintergrund).</summary>
    public G.Color? FloorBase { get; set; }
    public bool Floor { get; set; } = true;
    public bool Shadow { get; set; } = true;
    public LightSettings Light { get; set; } = new();
    /// <summary>3D-Kulisse (Studio, Landschaft, Raum, Straße).</summary>
    public SetSettings Set { get; set; } = new();
    /// <summary>Durchsichtiger Hintergrund (PNG): kein Himmel, keine Hintergrundfarbe.</summary>
    public bool Transparent { get; set; }
    public GlImage? BackgroundImage { get; set; }
    public ImageStretch BackgroundStretch { get; set; } = ImageStretch.UniformToFill;
    /// <summary>Mehrfachabtastung gegen Treppenkanten (0 = aus).</summary>
    public int Samples { get; set; } = 4;
    /// <summary>Zusätzliche Netze in Weltkoordinaten, unbeleuchtet in ihrer Farbe (z. B. Markierung der Lichtquelle).</summary>
    public IReadOnlyList<(G.MeshGeometry3D Mesh, G.Color Color)> Extras { get; set; } = Array.Empty<(G.MeshGeometry3D, G.Color)>();
}

/// <summary>Zeichnet Figuren aus dem Kern mit OpenGL ES 3.0: je Pixel beleuchtet, Eigen- und Bodenschatten über eine
/// Schattenkarte aus Sicht des Hauptlichts, Cel-Shading/2D/Strichzeichnung mit Konturen, Kulissen, Himmel und
/// Hintergrundbild, dazu ControlNet-Bilder und Figurmasken. Läuft unter Android und – über ANGLE – unter Windows.
/// Netze werden nur bei Änderung neu hochgeladen (Änderungszähler der Kern-Netze).</summary>
public sealed unsafe class SceneRenderer : IDisposable
{
    private const int ShadowRes = 2048;
    private readonly GL _gl;
    private readonly uint _figProg, _depthProg, _floorProg;
    // Kulisse und Himmel: je Oberfläche bzw. Silhouette ein eigenes kleines Programm, übersetzt erst bei Bedarf. In einem Stück dauerte
    // das unter Windows (Direct3D) über 10 s – bei jedem Programmstart, auch ohne Kulisse.
    private readonly Dictionary<int, uint> _setProgs = new(), _backProgs = new();
    private uint _setProg, _backProg;
    private readonly uint _floorVao, _floorVbo, _emptyVao;
    private readonly uint _shadowFbo, _shadowTex, _noiseTex;
    private readonly Dictionary<Part, GpuMesh> _meshes = new();
    private readonly Dictionary<G.MeshGeometry3D, GpuMesh> _extras = new(ReferenceEqualityComparer.Instance);
    private readonly List<GpuMesh> _extraMeshes = new();
    private readonly Dictionary<(uint, string), int> _uni = new();
    private readonly Dictionary<object, uint> _textures = new(ReferenceEqualityComparer.Instance);
    private SetScene3D? _setScene;
    private readonly List<(GpuMesh Mesh, SetPart Part)> _setMeshes = new();
    private uint _fbo, _msFbo, _colorRb, _msColorRb, _depthRb, _msDepthRb;
    private int _fbW, _fbH, _fbSamples = -1;

    private enum Kind { Scene, Mask, ControlPose, ControlRegions }

    private sealed class GpuMesh
    {
        public uint Vao, Vbo, Ibo;
        public int Count;
        public nuint VboBytes, IboBytes;
        public long Shape = -1, Index = -1;
        public bool Used;
    }

    public SceneRenderer(GL gl)
    {
        _gl = gl;
        _figProg = Program(Shaders.FigureVs, Shaders.FigureFs);
        _depthProg = Program(Shaders.FigureVs, Shaders.DepthFs);
        _floorProg = Program(Shaders.FloorVs, Shaders.FloorFs);
        _emptyVao = _gl.GenVertexArray();

        // Boden: 40 × 40 m bei y = 0
        const float h = 20;
        float[] floor = { -h, 0, -h, h, 0, -h, h, 0, h, -h, 0, -h, h, 0, h, -h, 0, h };
        _floorVao = _gl.GenVertexArray(); _gl.BindVertexArray(_floorVao);
        _floorVbo = _gl.GenBuffer(); _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _floorVbo);
        fixed (float* p = floor) _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(floor.Length * 4), p, BufferUsageARB.StaticDraw);
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 12, (void*)0);
        _gl.EnableVertexAttribArray(0);
        _gl.BindVertexArray(0);

        _noiseTex = NoiseTexture();

        // Schattenkarte (Tiefentextur mit Vergleich → Hardware-PCF)
        _shadowTex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, _shadowTex);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.DepthComponent24, ShadowRes, ShadowRes, 0, PixelFormat.DepthComponent, PixelType.UnsignedInt, null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureCompareMode, (int)GLEnum.CompareRefToTexture);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureCompareFunc, (int)GLEnum.Lequal);
        _shadowFbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowFbo);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, _shadowTex, 0);
        var none = GLEnum.None;
        _gl.DrawBuffers(1, &none);
        _gl.ReadBuffer(GLEnum.None);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    // ================================================================= Öffentliche Aufrufe

    /// <summary>Bild ohne Fenster rendern; Ergebnis RGBA (nicht vormultipliziert), Zeilen von oben nach unten.</summary>
    public byte[] RenderImage(IReadOnlyList<Mannequin> figures, OrbitCamera cam, GlSceneOptions o, int width, int height) =>
        Offscreen(width, height, o.Samples, o.Transparent, () => DrawScene(figures, cam, o, width, height, Kind.Scene, false));

    /// <summary>Wie RenderImage, aber BGRA (für WPF/Windows); vormultipliziert = für die Anzeige über anderem Inhalt.</summary>
    public byte[] RenderBgra(IReadOnlyList<Mannequin> figures, OrbitCamera cam, GlSceneOptions o, int width, int height, bool premultiplied) =>
        Offscreen(width, height, o.Samples, o.Transparent && !premultiplied, () => DrawScene(figures, cam, o, width, height, Kind.Scene, false), bgra: true);

    /// <summary>ControlNet-Bild als BGRA.</summary>
    public byte[] RenderControlBgra(IReadOnlyList<Mannequin> figures, OrbitCamera cam, bool regions, int width, int height, bool includeProps = false) =>
        Offscreen(width, height, 4, false, () => DrawScene(figures, cam, new GlSceneOptions { Background = G.Colors.Black, Floor = false, Shadow = false },
            width, height, regions ? Kind.ControlRegions : Kind.ControlPose, includeProps), bgra: true);

    /// <summary>ControlNet-Eingabebild: Figuren einfarbig (je Figur eigene Farbe) auf Schwarz. Pose = glänzend
    /// schattiert (anima_3dpose), Regionen = flache Farbflächen (anima_regional). Ohne Boden, Kulisse, Schatten,
    /// Haare, Kleidung und Objekte.</summary>
    public byte[] RenderControl(IReadOnlyList<Mannequin> figures, OrbitCamera cam, bool regions, int width, int height, bool includeProps = false) =>
        Offscreen(width, height, 4, false, () => DrawScene(figures, cam, new GlSceneOptions { Background = G.Colors.Black, Floor = false, Shadow = false },
            width, height, regions ? Kind.ControlRegions : Kind.ControlPose, includeProps));

    /// <summary>Maske der Figuren (mit Haaren und Objekten, ohne Boden, Schatten und Kulisse): 1 Byte Deckung je Pixel.</summary>
    public byte[] RenderMask(IReadOnlyList<Mannequin> figures, OrbitCamera cam, LightSettings light, int width, int height)
    {
        var o = new GlSceneOptions { Transparent = true, Floor = false, Shadow = false, Light = light };
        var rgba = Offscreen(width, height, 4, true, () => DrawScene(figures, cam, o, width, height, Kind.Mask, true));
        var a = new byte[width * height];
        for (int i = 0; i < a.Length; i++) a[i] = rgba[i * 4 + 3];
        return a;
    }

    /// <summary>Auf den Bildschirm (Framebuffer <paramref name="screenFbo"/>) zeichnen – mit Kantenglättung über einen
    /// eigenen Mehrfachabtastungs-Puffer, da Fensterpuffer auf Android meist ohne MSAA kommen. <paramref name="quality"/> unter 1 rechnet
    /// mit weniger Bildpunkten und vergrößert (während einer Bewegung auf langsamen Geräten).</summary>
    public void DrawToScreen(IReadOnlyList<Mannequin> figures, OrbitCamera cam, GlSceneOptions o, int width, int height, uint screenFbo = 0, double quality = 1)
    {
        bool full = quality >= 0.999;
        if (o.Samples <= 0 && full)
        {
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, screenFbo);
            DrawScene(figures, cam, o, width, height, Kind.Scene, false);
            return;
        }
        int w = full ? width : Math.Max(1, (int)(width * quality)), h = full ? height : Math.Max(1, (int)(height * quality));
        EnsureTarget(w, h, o.Samples);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _fbSamples > 0 ? _msFbo : _fbo);
        DrawScene(figures, cam, o, w, h, Kind.Scene, false);
        bool direct = full && _fbSamples > 0 && !_twoStep;
        if (direct)
        {
            if (!_blitChecked) while (_gl.GetError() != GLEnum.NoError) { }
            Blit(_msFbo, screenFbo, w, h, width, height);
            // Mehrfachabtastung lässt sich nur in das gleiche Farbformat auflösen; andere Zielpuffer (z. B. BGRA von Avalonia) brauchen einen Zwischenschritt
            if (!_blitChecked) { _blitChecked = true; _twoStep = _gl.GetError() == GLEnum.InvalidOperation; }
        }
        if (!direct || _twoStep)
        {
            if (_fbSamples > 0) Blit(_msFbo, _fbo, w, h, w, h);
            Blit(_fbo, screenFbo, w, h, width, height);
        }
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, screenFbo);
    }

    private bool _blitChecked, _twoStep;

    private void Blit(uint from, uint to, int w, int h, int toW, int toH)
    {
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, from);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, to);
        _gl.BlitFramebuffer(0, 0, w, h, 0, 0, toW, toH, ClearBufferMask.ColorBufferBit, w == toW && h == toH ? BlitFramebufferFilter.Nearest : BlitFramebufferFilter.Linear);
    }

    /// <summary>Szene in den aktuell gebundenen Framebuffer zeichnen.</summary>
    public void Draw(IReadOnlyList<Mannequin> figures, OrbitCamera cam, GlSceneOptions o, int width, int height) =>
        DrawScene(figures, cam, o, width, height, Kind.Scene, false);

    private byte[] Offscreen(int width, int height, int samples, bool unpremultiply, Action draw, bool bgra = false)
    {
        EnsureTarget(width, height, samples);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _fbSamples > 0 ? _msFbo : _fbo);
        draw();
        if (_fbSamples > 0)
        {
            _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _msFbo);
            _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _fbo);
            _gl.BlitFramebuffer(0, 0, width, height, 0, 0, width, height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        }
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        var px = new byte[width * height * 4];
        fixed (byte* p = px) _gl.ReadPixels(0, 0, (uint)width, (uint)height, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        // OpenGL liefert die unterste Zeile zuerst
        var flipped = new byte[px.Length];
        int row = width * 4;
        for (int y = 0; y < height; y++) System.Buffer.BlockCopy(px, y * row, flipped, (height - 1 - y) * row, row);
        if (bgra)
            for (int i = 0; i < flipped.Length; i += 4) (flipped[i], flipped[i + 2]) = (flipped[i + 2], flipped[i]);
        if (unpremultiply)
            for (int i = 0; i < flipped.Length; i += 4)
            {
                int a = flipped[i + 3];
                if (a is 0 or 255) continue;
                if (a >= 250) { flipped[i + 3] = 255; continue; }   // Rundung an Kanten: voll deckend (wie WPF-Export)
                flipped[i] = (byte)Math.Min(255, flipped[i] * 255 / a);
                flipped[i + 1] = (byte)Math.Min(255, flipped[i + 1] * 255 / a);
                flipped[i + 2] = (byte)Math.Min(255, flipped[i + 2] * 255 / a);
            }
        return flipped;
    }

    // ================================================================= Zeichnen

    private void DrawScene(IReadOnlyList<Mannequin> figures, OrbitCamera cam, GlSceneOptions o, int width, int height, Kind kind, bool includeProps)
    {
        var l = o.Light;
        bool control = kind is Kind.ControlPose or Kind.ControlRegions;
        bool toon = !control && l.Toon;
        bool flat = toon && l.ToonStyle >= 1;
        bool lineart = toon && l.ToonStyle == 2;
        bool shadows = kind == Kind.Scene && o.Shadow && l.CastShadow && l.ShadowStrength > 0 && l.Intensity > 0;
        var set = kind == Kind.Scene && o.Set.Type != SetType.None ? SetGeometry.Get(o.Set) : null;

        var day = DayLight.For(l, set == null ? SetType.None : o.Set.Type, cam);
        var skyCol = set?.Sky is { } sk ? day.Sky(sk) : default;

        // ---- Netze aktualisieren
        foreach (var m in _meshes.Values) m.Used = false;
        foreach (var fig in figures)
            foreach (var p in fig.Parts) Sync(p).Used = true;
        foreach (var (p, m) in _meshes.Where(kv => !kv.Value.Used).ToList()) { Delete(m); _meshes.Remove(p); }
        if (set != null) SyncSet(set);

        // ---- Licht (wie im Windows-Programm: Hauptlicht, Aufheller von der Kamera, Kantenlicht, Umgebung)
        var look = V(cam.LookDirection); var right = V(cam.Right); var up = V(cam.Up);
        Vector3 keyDir, fillDir, rimDir, keyCol, fillCol, rimCol, amb, figTint = Vector3.One;
        // Kulisse: weißes Licht (die Tageszeit färbt über uTint), flache Sonne zum Schattieren etwas angehoben
        Vector3 setKeyDir = Vector3.UnitY, setKeyCol = Vector3.One, setAmb = Vector3.One;
        if (kind == Kind.ControlPose)
        {
            // Studiolicht relativ zur Kamera (wie SceneFactory.RenderControl): oben links, Aufheller, Kante
            keyDir = Vector3.Normalize(-(look + right * 0.55f - up * 0.75f)); keyCol = new Vector3(0xC8 / 255f);
            fillDir = Vector3.Normalize(-(look - right * 0.8f + up * 0.2f)); fillCol = new Vector3(0x50 / 255f);
            rimDir = Vector3.Normalize(look + up * 0.3f); rimCol = new Vector3(0x38 / 255f);
            amb = new Vector3(0x46 / 255f);
        }
        else
        {
            keyDir = V(day.Key);
            fillDir = Vector3.Normalize(-(look - right * 0.9f + up * 0.1f));
            rimDir = Vector3.Normalize(look + up * 0.5f);
            float k = Math.Clamp((float)(225 * l.Intensity / 100), 0, 255) / 255f, a = Math.Clamp((float)(2.2 * l.Ambient), 0, 255) / 255f;
            float f = (float)day.KeyStrength; figTint = V(day.Ambient);
            keyCol = V(day.KeyColor) * k * f; amb = figTint * (a + k * (1 - f) * 0.22f);
            fillCol = new Vector3(0x38, 0x38, 0x40) / 255f * figTint * (float)(1 - 0.35 * day.Night); rimCol = new Vector3(0x28) / 255f * figTint;
            var flatDir = new Vector3(keyDir.X, 0, keyDir.Z); float y = Math.Max(keyDir.Y, 0.5f);
            setKeyDir = keyDir.Y >= 0.5f || !DayLight.Natural(o.Set.Type) || flatDir.Length() < 1e-4f ? keyDir : Vector3.Normalize(flatDir) * MathF.Sqrt(1 - y * y) + Vector3.UnitY * y;
            setKeyCol = new Vector3(k * f); setAmb = new Vector3(a + k * (1 - f) * 0.5f);
        }
        float toonShadow = (float)(0.6 + 0.3 * l.Ambient / 100);

        // ---- Schattenkarte aus Sicht des Hauptlichts
        Matrix4x4 lightVP = Matrix4x4.Identity;
        float texel = 0.001f;
        int radius = 1 + (int)Math.Round(l.Softness / 100 * 3);
        if (shadows) (lightVP, texel) = DrawShadowMap(figures, keyDir);
        // Weichheit in Metern (Halbschatten 2–14 cm), umgerechnet in Kartenzellen je Probenschritt
        float spread = (float)Math.Max(1, (0.02 + l.Softness / 100 * 0.12) / 2 / Math.Max(1e-4, texel));
        float setShadow = (float)(Math.Clamp(l.ShadowStrength / 100, 0, 1) * day.KeyStrength * (1 - 0.35 * day.Night));
        float groundStrength = (float)Math.Clamp(l.ShadowStrength / 100 * 0.8, 0, 1);
        int blobs = kind == Kind.Scene && o.Shadow ? Math.Min(8, figures.Count) : 0;
        float blobOpacity = l.CastShadow ? 0.45f : 1f;

        // ---- Hintergrund
        _gl.Viewport(0, 0, (uint)width, (uint)height);
        var bg = o.Background;
        if (o.Transparent) _gl.ClearColor(0, 0, 0, 0);
        else _gl.ClearColor(bg.R / 255f, bg.G / 255f, bg.B / 255f, 1f);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        _gl.Disable(EnableCap.DepthTest);
        _gl.BindVertexArray(_emptyVao);
        // Himmel erst hinter allem anderen: verdeckte Bildpunkte kosten dann nichts. Mit Hintergrundbild muss er vor dem Bild kommen.
        bool lateSky = set?.Sky != null && !o.Transparent && o.BackgroundImage == null;
        void DrawSky()
        {
            if (set?.Sky is { } sky)
            {
                UseBack(sky.Ridge); Noise(_backProg);
                _gl.Uniform4(Loc(_backProg, "uRect"), -1f, -1f, 1f, 1f);
                Vec(_backProg, "uTop", C(skyCol.Top)); Vec(_backProg, "uHorizon", C(skyCol.Horizon));
                Vec(_backProg, "uLook", look); Vec(_backProg, "uRight", right); Vec(_backProg, "uUp", up);
                float ty = (float)Math.Tan(cam.VerticalFov * Math.PI / 360);
                _gl.Uniform2(Loc(_backProg, "uTan"), ty * width / height, ty);
                Flt(_backProg, "uClouds", (float)sky.Clouds); Vec(_backProg, "uRidgeCol", C(skyCol.Ridge));
                Flt(_backProg, "uEve", (float)day.Evening); Flt(_backProg, "uNight", (float)day.Night); Vec(_backProg, "uSun", V(day.Sun)); Vec(_backProg, "uMoon", V(day.Moon));
                _gl.BindVertexArray(_emptyVao);
                _gl.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
            }
            else if (set?.Backdrop is { } bd)
            {
                _gl.ClearColor(bd.R / 255f, bd.G / 255f, bd.B / 255f, 1f);
                _gl.Clear(ClearBufferMask.ColorBufferBit);
            }
        }
        if (set != null && !o.Transparent && !lateSky) DrawSky();
        if (kind == Kind.Scene && o.BackgroundImage is { } img) DrawImage(img, o.BackgroundStretch, width, height);

        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthFunc(DepthFunction.Lequal);
        var view = Matrix4x4.CreateLookAt(V(cam.Position), V(cam.Position) + look, Vector3.UnitY);
        var proj = Perspective((float)(cam.VerticalFov * Math.PI / 180), (float)width / height, 0.05f, 800f);
        var viewProj = view * proj;
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _shadowTex);

        // ---- Kulisse (nach den Figuren, dann Himmel, zuletzt die Flecken unter Bäumen und Gegenständen)
        void DrawSet(SetScene3D set)
        {
            void Common(SetScene3D set)
            {
            Mat(_setProg, "uViewProj", viewProj);
            Lights(_setProg, setAmb, setKeyDir, setKeyCol, fillDir, fillCol, rimDir, rimCol);
            Int(_setProg, "uShadowMap", 0); Noise(_setProg);
            Vec(_setProg, "uCamPos", V(cam.Position)); Vec(_setProg, "uLook", look);
            // Gegenstände vor der vordersten Figur ausblenden
            Flt(_setProg, "uFigDist", figures.Count == 0 ? 0 : figures.Min(f => Vector3.Dot(V(f.PelvisWorld) - V(cam.Position), look)));
            Vec(_setProg, "uTint", V(day.SetTint)); Flt(_setProg, "uEve", (float)day.Evening); Flt(_setProg, "uNight", (float)day.Night); Flt(_setProg, "uLamps", (float)day.Lamps);
            Vec(_setProg, "uFogCol", set.Sky != null ? C(skyCol.Horizon) : Vector3.One); Vec(_setProg, "uSkyTop", set.Sky != null ? C(skyCol.Top) : Vector3.One);
            Flt(_setProg, "uFogDist", set.Sky is { } fd ? (float)fd.FogDistance : 0);
            Flt(_setProg, "uWinOn", set.Window != null ? (float)(1 - day.Evening) : 0);
            if (set.Window is { } win) { _gl.Uniform4(Loc(_setProg, "uWin"), (float)win.X0, (float)win.X1, (float)win.Y0, (float)win.Y1); Flt(_setProg, "uWinZ", (float)win.Z); }
            Mat(_setProg, "uLightVP", lightVP);
            Flt(_setProg, "uShadowOn", shadows ? 1 : 0);
            Flt(_setProg, "uShadowStrength", setShadow);
            Flt(_setProg, "uShadowSpread", spread);
            Blobs(_setProg, figures, blobs, blobOpacity);
            }
            var ready = new HashSet<uint>();
            void DrawPart(GpuMesh gm, SetMaterial mat)
            {
                // hängt an einer Wand, hinter der die Kamera steht: unsichtbar
                if (mat.Wall is { } wall && Vector3.Dot(V(cam.Position), V(wall.N)) < (float)wall.D) return;
                UseSet((int)mat.Surface, mat.Prop);
                if (ready.Add(_setProg)) Common(set);
                Vec(_setProg, "uColor", C(mat.Color));
                Vec(_setProg, "uColor2", C(mat.Color2)); Flt(_setProg, "uSeed", (float)mat.Seed);
                Flt(_setProg, "uSpot", mat.Spot ? 1 : 0);
                if (mat.TwoSided) _gl.Disable(EnableCap.CullFace); else _gl.Enable(EnableCap.CullFace);
                _gl.BindVertexArray(gm.Vao);
                _gl.DrawElements(PrimitiveType.Triangles, (uint)gm.Count, DrawElementsType.UnsignedInt, null);
            }
            _gl.Enable(EnableCap.CullFace); _gl.CullFace(TriangleFace.Back);
            // Gegenstände zuerst, dann der große Boden: was sie verdecken, muss nicht berechnet werden
            foreach (var (gm, part) in _setMeshes) if (part.Material is { Spot: false, Prop: true }) DrawPart(gm, part.Material);
            foreach (var (gm, part) in _setMeshes) if (part.Material is { Spot: false, Prop: false }) DrawPart(gm, part.Material);
            _gl.Disable(EnableCap.CullFace);
            if (lateSky) DrawSky();
            // Flecken liegen auf gleicher Höhe übereinander. Der jeweils dunkelste gewinnt – so ist die Reihenfolge egal und nichts flackert.
            _gl.Enable(EnableCap.Blend); _gl.BlendEquation(BlendEquationModeEXT.Min); _gl.DepthMask(false);
            foreach (var (gm, part) in _setMeshes) if (part.Material.Spot) DrawPart(gm, part.Material);
            _gl.DepthMask(true); _gl.BlendEquation(BlendEquationModeEXT.FuncAdd); _gl.Disable(EnableCap.Blend);
            _gl.Disable(EnableCap.CullFace);
        }

        // ---- Boden (ohne Kulisse): Raster, Schatten, Kontaktschatten
        if (set == null && kind == Kind.Scene && (o.Floor || o.Shadow))
        {
            _gl.UseProgram(_floorProg);
            Mat(_floorProg, "uViewProj", viewProj);
            var fb = o.FloorBase ?? o.Background;
            double lum = (0.299 * fb.R + 0.587 * fb.G + 0.114 * fb.B) / 255;
            Vector3 floorCol = lum > 0.35 ? C(fb) * 0.92f : C(fb) + new Vector3(18 / 255f);
            Vector3 lineCol = lum > 0.35 ? C(fb) * 0.78f : C(fb) + new Vector3(45 / 255f);
            Vec(_floorProg, "uFloorCol", Vector3.Min(floorCol, Vector3.One));
            Vec(_floorProg, "uLineCol", Vector3.Min(lineCol, Vector3.One));
            Flt(_floorProg, "uGrid", o.Floor ? 1 : 0);
            Lights(_floorProg, amb, keyDir, keyCol, fillDir, fillCol, rimDir, rimCol);
            Int(_floorProg, "uShadowMap", 0);
            Mat(_floorProg, "uLightVP", lightVP);
            Flt(_floorProg, "uShadowOn", shadows ? 1 : 0);
            Flt(_floorProg, "uShadowStrength", groundStrength);
            Int(_floorProg, "uShadowRadius", 2);
            Flt(_floorProg, "uShadowSpread", spread);
            Blobs(_floorProg, figures, blobs, blobOpacity);
            bool alphaOut = !o.Floor && o.Transparent;
            Flt(_floorProg, "uAlphaOut", alphaOut ? 1 : 0);
            if (alphaOut)
            {
                _gl.Enable(EnableCap.Blend);
                _gl.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
            }
            else if (!o.Floor) { _gl.Enable(EnableCap.Blend); _gl.BlendFunc(BlendingFactor.Zero, BlendingFactor.SrcColor); }
            _gl.DepthMask(o.Floor);
            _gl.BindVertexArray(_floorVao);
            _gl.DrawArrays(PrimitiveType.Triangles, 0, 6);
            _gl.DepthMask(true);
            _gl.Disable(EnableCap.Blend);
        }

        // ---- Figuren
        _gl.UseProgram(_figProg);
        Mat(_figProg, "uViewProj", viewProj);
        Flt(_figProg, "uExtrude", 0);
        Vec(_figProg, "uCamPos", V(cam.Position));
        Vec(_figProg, "uLook", look);
        Lights(_figProg, amb, keyDir, keyCol, fillDir, fillCol, rimDir, rimCol);
        Int(_figProg, "uShadowMap", 0);
        Mat(_figProg, "uLightVP", lightVP);
        Flt(_figProg, "uShadowOn", shadows && !flat ? 1 : 0);
        Flt(_figProg, "uShadowStrength", (float)Math.Min(1, l.ShadowStrength / 50));
        Flt(_figProg, "uShadowTexel", texel);
        Int(_figProg, "uShadowRadius", radius);
        Flt(_figProg, "uToonShadow", toonShadow);
        Vec(_figProg, "uFigTint", control || lineart ? Vector3.One : figTint); Flt(_figProg, "uKeyOn", control || day.KeyStrength > 0.35 ? 1 : 0);
        Vec(_figProg, "uFormDir", Vector3.Normalize(-look * 0.62f + up * 0.70f - right * 0.36f));
        Flt(_figProg, "uSpecPower", kind == Kind.ControlPose ? 22 : 40);
        for (int fi = 0; fi < figures.Count; fi++)
        {
            var fig = figures[fi];
            var sel = kind == Kind.Scene ? fig.Selected : null;
            var face = V(fig["head"].World.Transform(new G.Point3D(0, 0.05, 0)));
            _gl.Uniform4(Loc(_figProg, "uFace"), face.X, face.Y, face.Z, 0.15f);
            foreach (var p in fig.Parts)
            {
                if (control)
                {
                    if (p.Kind is MaterialKind.Hair or MaterialKind.Seat || Mannequin.IsCloth(p.Kind)) continue;
                    if (fig.IsPropPart(p) && !includeProps) continue;
                    Vec(_figProg, "uColor", C(ControlPalette.Figures[fi % ControlPalette.Figures.Length]));
                    Flt(_figProg, "uSpec", 0xB0 / 255f);
                    Int(_figProg, "uMode", kind == Kind.ControlRegions ? 2 : 0);
                    DrawPart(_figProg, p, cull: !p.TwoSided);
                    continue;
                }
                bool hl = kind == Kind.Scene && ((sel != null && ReferenceEquals(p.Joint, sel)) || (fig.PropSelected && fig.IsPropPart(p)));
                var col = hl ? Mannequin.HighlightColor : fig.ColorOf(p.Kind);
                if (lineart && !hl && !Mannequin.KeepsColorInLineArt(p.Kind)) col = G.Colors.White;
                Vec(_figProg, "uColor", C(col));
                Flt(_figProg, "uSpec", Mannequin.SpecularOf(hl ? MaterialKind.Body : p.Kind) / 255f);
                Flt(_figProg, "uForm", p.Kind is MaterialKind.Body or MaterialKind.Joint || Mannequin.IsCloth(p.Kind) ? 1 : 0);
                Int(_figProg, "uMode", hl ? 0 : flat ? 2 : toon ? 1 : 0);
                DrawPart(_figProg, p, cull: !p.TwoSided);
            }
        }

        // ---- Zusatznetze (unbeleuchtet)
        if (kind == Kind.Scene && o.Extras.Count > 0)
        {
            foreach (var m in _extraMeshes) m.Used = false;
            Flt(_figProg, "uShadowOn", 0);
            Int(_figProg, "uMode", 2); Vec(_figProg, "uFigTint", Vector3.One);
            Mat(_figProg, "uModel", Matrix4x4.Identity);
            var n9 = stackalloc float[] { 1, 0, 0, 0, 1, 0, 0, 0, 1 };
            _gl.UniformMatrix3(Loc(_figProg, "uNormalMat"), 1, false, n9);
            _gl.Disable(EnableCap.CullFace);
            foreach (var (mesh, color) in o.Extras)
            {
                if (!_extras.TryGetValue(mesh, out var gm)) { gm = NewMesh(false); _extras[mesh] = gm; _extraMeshes.Add(gm); }
                gm.Used = true;
                Upload(gm, mesh, false);
                Vec(_figProg, "uColor", C(color));
                _gl.BindVertexArray(gm.Vao);
                _gl.DrawElements(PrimitiveType.Triangles, (uint)gm.Count, DrawElementsType.UnsignedInt, null);
            }
            foreach (var (mesh, gm) in _extras.Where(kv => !kv.Value.Used).ToList()) { Delete(gm); _extras.Remove(mesh); _extraMeshes.Remove(gm); }
        }

        // ---- Konturen (Cel-Shading): aufgeblähte Rückseiten in Tinte
        if (toon && l.OutlineWidth > 0)
        {
            double perMeter = l.OutlineWidth * (l.ToonStyle == 2 ? 1.4 : 1.0) / 1000 * 2 * Math.Tan(cam.VerticalFov * Math.PI / 360);
            Flt(_figProg, "uExtrude", (float)perMeter);
            Int(_figProg, "uMode", 3);
            Vec(_figProg, "uColor", new Vector3(0x24, 0x1C, 0x1E) / 255f);
            _gl.Enable(EnableCap.CullFace);
            _gl.CullFace(TriangleFace.Front);
            foreach (var fig in figures)
                foreach (var p in fig.Parts)
                    if (Mannequin.HasOutline(p)) DrawPart(_figProg, p, cull: false, keepCull: true);
            _gl.CullFace(TriangleFace.Back);
            Flt(_figProg, "uExtrude", 0);
        }
        if (set != null) DrawSet(set);
        _gl.Disable(EnableCap.CullFace);
        _gl.BindVertexArray(0);
    }

    private void Blobs(uint prog, IReadOnlyList<Mannequin> figures, int count, float opacity)
    {
        Int(prog, "uBlobCount", count);
        for (int i = 0; i < count; i++)
        {
            var pel = figures[i].PelvisWorld;
            _gl.Uniform2(Loc(prog, $"uBlobs[{i}]"), (float)pel.X, (float)pel.Z);
        }
        Flt(prog, "uBlobOpacity", opacity);
    }

    /// <summary>Hintergrundbild eingepasst und mittig (wie WPF-Image im Hintergrund des Exports).</summary>
    private void DrawImage(GlImage img, ImageStretch stretch, int width, int height)
    {
        double w = img.Width, h = img.Height;
        double sx = width / w, sy = height / h;
        (double dw, double dh) = stretch switch
        {
            ImageStretch.Fill => (width, height),
            ImageStretch.Uniform => (w * Math.Min(sx, sy), h * Math.Min(sx, sy)),
            ImageStretch.UniformToFill => (w * Math.Max(sx, sy), h * Math.Max(sx, sy)),
            _ => (w, h),
        };
        float x0 = (float)(-dw / width), x1 = (float)(dw / width), y0 = (float)(-dh / height), y1 = (float)(dh / height);
        UseBack(-1);
        Int(_backProg, "uTex", 1);
        _gl.Uniform4(Loc(_backProg, "uRect"), x0, y0, x1, y1);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, Texture(img, img.Width, img.Height, img.Rgba, false));
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.Enable(EnableCap.Blend);
        _gl.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        _gl.DrawArrays(PrimitiveType.TriangleStrip, 0, 4);
        _gl.Disable(EnableCap.Blend);
    }

    /// <summary>Tiefe aller Figuren aus Lichtrichtung; orthografischer Ausschnitt um Figuren und ihre Bodenschatten.</summary>
    private (Matrix4x4 VP, float Texel) DrawShadowMap(IReadOnlyList<Mannequin> figures, Vector3 toLight)
    {
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var fig in figures)
            foreach (var p in fig.Parts)
            {
                var pos = p.Mesh.Positions; var t = p.Transform;
                for (int i = 0; i < pos.Count; i += 4)
                {
                    var w = V(t.Transform(pos[i]));
                    min = Vector3.Min(min, w); max = Vector3.Max(max, w);
                }
            }
        if (min.X > max.X) return (Matrix4x4.Identity, 0.001f);
        var center = (min + max) / 2;
        var upv = MathF.Abs(toLight.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX;
        var lightView = Matrix4x4.CreateLookAt(center + toLight * 50, center, upv);
        var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
        for (int c = 0; c < 8; c++)
        {
            var q = new Vector3((c & 1) != 0 ? max.X : min.X, (c & 2) != 0 ? max.Y : min.Y, (c & 4) != 0 ? max.Z : min.Z);
            foreach (var pt in new[] { q, q - toLight * (q.Y / Math.Max(0.05f, toLight.Y)) })
            {
                var v = Vector3.Transform(pt, lightView);
                lo = Vector3.Min(lo, v); hi = Vector3.Max(hi, v);
            }
        }
        float pad = 0.05f;
        var proj = Ortho(lo.X - pad, hi.X + pad, lo.Y - pad, hi.Y + pad, -hi.Z - 1, -lo.Z + 1);
        var vp = lightView * proj;

        int prevFbo; _gl.GetInteger(GetPName.DrawFramebufferBinding, &prevFbo);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _shadowFbo);
        _gl.Viewport(0, 0, ShadowRes, ShadowRes);
        _gl.Clear(ClearBufferMask.DepthBufferBit);
        _gl.Enable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.PolygonOffsetFill);
        _gl.PolygonOffset(2f, 4f);
        _gl.UseProgram(_depthProg);
        Mat(_depthProg, "uViewProj", vp);
        Flt(_depthProg, "uExtrude", 0);
        foreach (var fig in figures)
            foreach (var p in fig.Parts) DrawPart(_depthProg, p, cull: false);
        _gl.Disable(EnableCap.PolygonOffsetFill);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)prevFbo);
        return (vp, Math.Max(hi.X - lo.X, hi.Y - lo.Y) / ShadowRes);
    }

    private void DrawPart(uint prog, Part p, bool cull, bool keepCull = false)
    {
        if (!_meshes.TryGetValue(p, out var m) || m.Count == 0) return;
        var model = M(p.Transform);
        Mat(prog, "uModel", model);
        // Normalen: inverse Transponierte (Teile sind teils ungleichmäßig skaliert)
        var m3 = model; m3.M41 = m3.M42 = m3.M43 = 0;
        Matrix4x4.Invert(m3, out var inv);
        var nm = Matrix4x4.Transpose(inv);
        var n9 = stackalloc float[] { nm.M11, nm.M12, nm.M13, nm.M21, nm.M22, nm.M23, nm.M31, nm.M32, nm.M33 };
        _gl.UniformMatrix3(Loc(prog, "uNormalMat"), 1, false, n9);
        if (!keepCull)
        {
            if (cull) { _gl.Enable(EnableCap.CullFace); _gl.CullFace(TriangleFace.Back); }
            else _gl.Disable(EnableCap.CullFace);
        }
        _gl.BindVertexArray(m.Vao);
        _gl.DrawElements(PrimitiveType.Triangles, (uint)m.Count, DrawElementsType.UnsignedInt, null);
    }

    // ================================================================= Netze und Bilder

    private GpuMesh Sync(Part p)
    {
        if (!_meshes.TryGetValue(p, out var m))
        {
            m = NewMesh(false);
            _meshes[p] = m;
        }
        Upload(m, p.Mesh, false);
        return m;
    }

    private GpuMesh NewMesh(bool withUv)
    {
        var m = new GpuMesh { Vao = _gl.GenVertexArray(), Vbo = _gl.GenBuffer(), Ibo = _gl.GenBuffer() };
        uint stride = withUv ? 32u : 24u;
        _gl.BindVertexArray(m.Vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, m.Vbo);
        _gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, stride, (void*)12);
        _gl.EnableVertexAttribArray(0); _gl.EnableVertexAttribArray(1);
        if (withUv) { _gl.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, stride, (void*)24); _gl.EnableVertexAttribArray(2); }
        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, m.Ibo);
        _gl.BindVertexArray(0);
        return m;
    }

    private void Upload(GpuMesh m, G.MeshGeometry3D mesh, bool withUv)
    {
        if (mesh.ShapeVersion != m.Shape)
        {
            var pos = mesh.Positions; var nrm = mesh.Normals; var uv = mesh.TextureCoordinates;
            int n = pos.Count, f = withUv ? 8 : 6;
            var data = new float[n * f];
            for (int i = 0; i < n; i++)
            {
                var q = pos[i]; var v = i < nrm.Count ? nrm[i] : new G.Vector3D(0, 1, 0);
                int o = i * f;
                data[o] = (float)q.X; data[o + 1] = (float)q.Y; data[o + 2] = (float)q.Z;
                data[o + 3] = (float)v.X; data[o + 4] = (float)v.Y; data[o + 5] = (float)v.Z;
                if (withUv && i < uv.Count) { data[o + 6] = (float)uv[i].X; data[o + 7] = (float)uv[i].Y; }
            }
            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, m.Vbo);
            var bytes = (nuint)(data.Length * 4);
            // Gleiche Größe (Pose geändert): vorhandenen Puffer überschreiben statt neu anzulegen
            fixed (float* d = data)
                if (bytes == m.VboBytes) _gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, bytes, d);
                else { _gl.BufferData(BufferTargetARB.ArrayBuffer, bytes, d, BufferUsageARB.DynamicDraw); m.VboBytes = bytes; }
            m.Shape = mesh.ShapeVersion;
        }
        if (mesh.IndexVersion != m.Index)
        {
            var idx = mesh.TriangleIndices.Select(i => (uint)i).ToArray();
            _gl.BindVertexArray(m.Vao);
            _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, m.Ibo);
            var ib = (nuint)(idx.Length * 4);
            fixed (uint* d = idx)
                if (ib == m.IboBytes) _gl.BufferSubData(BufferTargetARB.ElementArrayBuffer, 0, ib, d);
                else { _gl.BufferData(BufferTargetARB.ElementArrayBuffer, ib, d, BufferUsageARB.StaticDraw); m.IboBytes = ib; }
            _gl.BindVertexArray(0);
            m.Count = idx.Length;
            m.Index = mesh.IndexVersion;
        }
    }

    private void SyncSet(SetScene3D set)
    {
        if (ReferenceEquals(set, _setScene)) return;
        foreach (var (m, _) in _setMeshes) Delete(m);
        _setMeshes.Clear();
        foreach (var part in set.Parts)
        {
            var m = NewMesh(true);
            Upload(m, part.Mesh, true);
            _setMeshes.Add((m, part));
        }
        _setScene = set;
    }

    /// <summary>Bild als Textur (einmal hochgeladen, Schlüssel = Objekt); Muster wiederholt, sonst Rand festgehalten.</summary>
    private uint Texture(object key, int w, int h, byte[] rgba, bool repeat)
    {
        if (_textures.TryGetValue(key, out var id)) return id;
        id = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, id);
        _gl.PixelStore(PixelStoreParameter.UnpackAlignment, 1);
        fixed (byte* p = rgba) _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)w, (uint)h, 0, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        _gl.GenerateMipmap(TextureTarget.Texture2D);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        var wrap = (int)(repeat ? TextureWrapMode.Repeat : TextureWrapMode.ClampToEdge);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, wrap);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, wrap);
        _textures[key] = id;
        return id;
    }

    /// <summary>Zufallswerte für das Muster-Rauschen der Kulissen: je Zelle die vier Ecken in einem Bildpunkt. Ein Zugriff statt vier Berechnungen –
    /// am Tablet war das Rechnen der Muster die Bremse. Wiederholt sich alle 256 Zellen; Werte wie hash() im Shader.</summary>
    private uint NoiseTexture()
    {
        const int n = 256;
        static float Hash(int x, int y)
        {
            unchecked
            {
                if (x >= n / 2) x -= n; if (y >= n / 2) y -= n;
                uint h = (uint)(x + 32768) * 374761393u + (uint)(y + 32768) * 668265263u; h = (h ^ (h >> 13)) * 1274126177u;
                return ((h ^ (h >> 16)) & 0xffffffu) / 16777215f;
            }
        }
        var d = new float[n * n * 4];
        for (int y = 0, k = 0; y < n; y++)
            for (int x = 0; x < n; x++) { int x1 = (x + 1) % n, y1 = (y + 1) % n; d[k++] = Hash(x, y); d[k++] = Hash(x1, y); d[k++] = Hash(x, y1); d[k++] = Hash(x1, y1); }
        uint id = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, id);
        fixed (float* p = d) _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba16f, n, n, 0, PixelFormat.Rgba, PixelType.Float, p);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        return id;
    }

    private void Noise(uint prog)
    {
        Int(prog, "uNoise", 2);
        _gl.ActiveTexture(TextureUnit.Texture2); _gl.BindTexture(TextureTarget.Texture2D, _noiseTex); _gl.ActiveTexture(TextureUnit.Texture0);
    }

    /// <summary>Hintergrundbild freigeben (z. B. wenn ein neues gewählt wurde).</summary>
    public void ForgetImage(GlImage img)
    {
        if (_textures.Remove(img, out var id)) _gl.DeleteTexture(id);
    }

    private void Delete(GpuMesh m)
    {
        _gl.DeleteVertexArray(m.Vao); _gl.DeleteBuffer(m.Vbo); _gl.DeleteBuffer(m.Ibo);
    }

    // ================================================================= Bildpuffer

    private void EnsureTarget(int w, int h, int samples)
    {
        int maxSamples; _gl.GetInteger((GetPName)GLEnum.MaxSamples, &maxSamples);
        samples = Math.Min(samples, maxSamples);
        if (w == _fbW && h == _fbH && samples == _fbSamples) return;
        DeleteTarget();
        _fbW = w; _fbH = h; _fbSamples = samples;
        (_fbo, _colorRb, _depthRb) = MakeTarget(w, h, 0);
        if (samples > 0) (_msFbo, _msColorRb, _msDepthRb) = MakeTarget(w, h, samples);
    }

    private (uint Fbo, uint Color, uint Depth) MakeTarget(int w, int h, int samples)
    {
        uint fbo = _gl.GenFramebuffer(), color = _gl.GenRenderbuffer(), depth = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, color);
        if (samples > 0) _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)samples, InternalFormat.Rgba8, (uint)w, (uint)h);
        else _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.Rgba8, (uint)w, (uint)h);
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, depth);
        if (samples > 0) _gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)samples, InternalFormat.DepthComponent24, (uint)w, (uint)h);
        else _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.DepthComponent24, (uint)w, (uint)h);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, color);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, depth);
        var status = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        if (status != GLEnum.FramebufferComplete) throw new InvalidOperationException($"Bildpuffer unvollständig ({status})");
        return (fbo, color, depth);
    }

    private void DeleteTarget()
    {
        foreach (var f in new[] { _fbo, _msFbo }) if (f != 0) _gl.DeleteFramebuffer(f);
        foreach (var r in new[] { _colorRb, _depthRb, _msColorRb, _msDepthRb }) if (r != 0) _gl.DeleteRenderbuffer(r);
        _fbo = _msFbo = _colorRb = _depthRb = _msColorRb = _msDepthRb = 0;
    }

    public void Dispose()
    {
        foreach (var m in _meshes.Values) Delete(m);
        _meshes.Clear();
        foreach (var (m, _) in _setMeshes) Delete(m);
        _setMeshes.Clear();
        foreach (var id in _textures.Values) _gl.DeleteTexture(id);
        _textures.Clear();
        DeleteTarget();
        _gl.DeleteFramebuffer(_shadowFbo); _gl.DeleteTexture(_shadowTex); _gl.DeleteTexture(_noiseTex);
        _gl.DeleteVertexArray(_floorVao); _gl.DeleteBuffer(_floorVbo); _gl.DeleteVertexArray(_emptyVao);
        foreach (var p in new[] { _figProg, _depthProg, _floorProg }.Concat(_setProgs.Values).Concat(_backProgs.Values)) _gl.DeleteProgram(p);
    }

    // ================================================================= Hilfen

    /// <summary>cut = Gegenstand, der vor der Figur ausgeblendet wird. Ohne dieses Verwerfen kann die Grafikkarte verdeckte Flächen früh aussortieren.</summary>
    private void UseSet(int kind, bool cut)
    {
        int key = kind * 2 + (cut ? 1 : 0);
        if (!_setProgs.TryGetValue(key, out _setProg)) _setProgs[key] = _setProg = Program(Shaders.SetVs, Define(Shaders.SetFs, $"#define uKind {kind}\n#define uCut {(cut ? 1 : 0)}"));
        _gl.UseProgram(_setProg);
    }

    /// <summary>ridge = Silhouette am Horizont, -1 = Bild statt Himmel.</summary>
    private void UseBack(int ridge)
    {
        if (!_backProgs.TryGetValue(ridge, out _backProg))
            _backProgs[ridge] = _backProg = Program(Shaders.BackVs, Define(Shaders.BackFs, $"#define uMode {(ridge < 0 ? 1 : 0)}\n#define uRidge {Math.Max(0, ridge)}"));
        _gl.UseProgram(_backProg);
    }

    private static string Define(string src, string lines) { int i = src.IndexOf('\n') + 1; return src[..i] + lines + "\n" + src[i..]; }

    private uint Program(string vs, string fs)
    {
        uint Compile(ShaderType t, string src)
        {
            uint s = _gl.CreateShader(t);
            _gl.ShaderSource(s, src);
            _gl.CompileShader(s);
            _gl.GetShader(s, ShaderParameterName.CompileStatus, out int ok);
            if (ok == 0) throw new InvalidOperationException($"Shader ({t}): {_gl.GetShaderInfoLog(s)}");
            return s;
        }
        uint v = Compile(ShaderType.VertexShader, vs), f = Compile(ShaderType.FragmentShader, fs);
        uint p = _gl.CreateProgram();
        _gl.AttachShader(p, v); _gl.AttachShader(p, f);
        _gl.LinkProgram(p);
        _gl.GetProgram(p, ProgramPropertyARB.LinkStatus, out int linked);
        if (linked == 0) throw new InvalidOperationException($"Shader-Programm: {_gl.GetProgramInfoLog(p)}");
        _gl.DeleteShader(v); _gl.DeleteShader(f);
        return p;
    }

    private int Loc(uint prog, string name)
    {
        if (!_uni.TryGetValue((prog, name), out var l)) _uni[(prog, name)] = l = _gl.GetUniformLocation(prog, name);
        return l;
    }

    private void Mat(uint prog, string name, Matrix4x4 m) => _gl.UniformMatrix4(Loc(prog, name), 1, false, (float*)&m);
    private void Vec(uint prog, string name, Vector3 v) => _gl.Uniform3(Loc(prog, name), v.X, v.Y, v.Z);
    private void Flt(uint prog, string name, float v) => _gl.Uniform1(Loc(prog, name), v);
    private void Int(uint prog, string name, int v) => _gl.Uniform1(Loc(prog, name), v);

    private void Lights(uint prog, Vector3 amb, Vector3 keyDir, Vector3 keyCol, Vector3 fillDir, Vector3 fillCol, Vector3 rimDir, Vector3 rimCol)
    {
        Vec(prog, "uAmb", amb);
        Vec(prog, "uKeyDir", keyDir); Vec(prog, "uKeyCol", keyCol);
        Vec(prog, "uFillDir", fillDir); Vec(prog, "uFillCol", fillCol);
        Vec(prog, "uRimDir", rimDir); Vec(prog, "uRimCol", rimCol);
    }

    private static Vector3 V(G.Vector3D v) => new((float)v.X, (float)v.Y, (float)v.Z);
    private static Vector3 V(G.Point3D p) => new((float)p.X, (float)p.Y, (float)p.Z);
    private static Vector3 C(G.Color c) => new(c.R / 255f, c.G / 255f, c.B / 255f);

    /// <summary>Kern-Matrix (Zeilenvektoren) → System.Numerics (ebenfalls Zeilenvektoren). OpenGL liest sie als
    /// Spaltenmatrix, also transponiert – damit ergibt M·v im Shader genau v·M.</summary>
    private static Matrix4x4 M(G.Matrix3D m) => new(
        (float)m.M11, (float)m.M12, (float)m.M13, (float)m.M14, (float)m.M21, (float)m.M22, (float)m.M23, (float)m.M24,
        (float)m.M31, (float)m.M32, (float)m.M33, (float)m.M34, (float)m.OffsetX, (float)m.OffsetY, (float)m.OffsetZ, (float)m.M44);

    /// <summary>Perspektive für OpenGL (Tiefe −1..1), Zeilenvektoren.</summary>
    private static Matrix4x4 Perspective(float fovY, float aspect, float near, float far)
    {
        float f = 1 / MathF.Tan(fovY / 2);
        return new Matrix4x4(f / aspect, 0, 0, 0, 0, f, 0, 0, 0, 0, (far + near) / (near - far), -1, 0, 0, 2 * far * near / (near - far), 0);
    }

    /// <summary>Orthografische Projektion für OpenGL (Tiefe −1..1), Zeilenvektoren.</summary>
    private static Matrix4x4 Ortho(float l, float r, float b, float t, float n, float f) => new(
        2 / (r - l), 0, 0, 0, 0, 2 / (t - b), 0, 0, 0, 0, -2 / (f - n), 0,
        -(r + l) / (r - l), -(t + b) / (t - b), -(f + n) / (f - n), 1);
}
