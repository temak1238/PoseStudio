using System.Runtime.InteropServices;
using Silk.NET.OpenGLES;

namespace PoseStudio.Render;

/// <summary>OpenGL-ES-3-Kontext ohne Fenster (Pbuffer) – für Bild-Export und Tests.
/// Windows: ANGLE (OpenGL ES über Direct3D 11, ohne Grafikkarte über WARP in Software; DLL av_libglesv2 aus
/// Avalonia.Angle.Windows.Natives, EGL-Einstiege heißen dort „EGL_…“). Android: System-EGL (libEGL.so).</summary>
/// <remarks>Unter Windows nie aus zwei Threads gleichzeitig zeichnen, auch nicht mit getrennten Kontexten: ANGLE stürzt dann ab (0xC0000005).</remarks>
public sealed unsafe class EglOffscreen : IDisposable
{
    private const int EGL_NONE = 0x3038, EGL_RED_SIZE = 0x3024, EGL_GREEN_SIZE = 0x3023, EGL_BLUE_SIZE = 0x3022, EGL_ALPHA_SIZE = 0x3021,
        EGL_DEPTH_SIZE = 0x3025, EGL_SURFACE_TYPE = 0x3033, EGL_PBUFFER_BIT = 0x0001, EGL_RENDERABLE_TYPE = 0x3040, EGL_OPENGL_ES3_BIT = 0x0040,
        EGL_WIDTH = 0x3057, EGL_HEIGHT = 0x3056, EGL_CONTEXT_CLIENT_VERSION = 0x3098, EGL_OPENGL_ES_API = 0x30A0,
        EGL_PLATFORM_ANGLE_ANGLE = 0x3202, EGL_PLATFORM_ANGLE_TYPE_ANGLE = 0x3203, EGL_PLATFORM_ANGLE_TYPE_D3D11_ANGLE = 0x3208,
        EGL_PLATFORM_ANGLE_DEVICE_TYPE_ANGLE = 0x3209, EGL_PLATFORM_ANGLE_DEVICE_TYPE_HARDWARE_ANGLE = 0x320A, EGL_PLATFORM_ANGLE_DEVICE_TYPE_WARP_ANGLE = 0x320B;

    private readonly IntPtr _lib, _display, _surface, _context;
    private readonly delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, int> _makeCurrent;
    private readonly delegate* unmanaged<IntPtr, int> _terminate;
    private readonly delegate* unmanaged<IntPtr, IntPtr, int> _destroyContext, _destroySurface;

    // Alle Kontexte teilen sich eine EGL-Anzeige. Terminate beendet sie für alle, deshalb erst mit dem letzten Kontext
    private static readonly Lock Gate = new();
    private static readonly Dictionary<IntPtr, int> Users = new();
    private bool _closed;

    public GL Gl { get; }
    /// <summary>Grafikchip laut OpenGL (z. B. „ANGLE (… Direct3D11 …)“ oder „Adreno (TM) 725“).</summary>
    public string Renderer { get; }

    private EglOffscreen(bool preferWarp)
    {
        bool win = OperatingSystem.IsWindows();
        _lib = NativeLibrary.Load(win ? "av_libglesv2" : "libEGL.so", typeof(EglOffscreen).Assembly, null);
        IntPtr F(string name) => NativeLibrary.GetExport(_lib, win ? "EGL_" + name : "egl" + name);

        var getProc = (delegate* unmanaged<byte*, IntPtr>)F("GetProcAddress");
        var initialize = (delegate* unmanaged<IntPtr, int*, int*, int>)F("Initialize");
        var bindApi = (delegate* unmanaged<int, int>)F("BindAPI");
        var chooseConfig = (delegate* unmanaged<IntPtr, int*, IntPtr*, int, int*, int>)F("ChooseConfig");
        var createPbuffer = (delegate* unmanaged<IntPtr, IntPtr, int*, IntPtr>)F("CreatePbufferSurface");
        var createContext = (delegate* unmanaged<IntPtr, IntPtr, IntPtr, int*, IntPtr>)F("CreateContext");
        var getError = (delegate* unmanaged<int>)F("GetError");
        _makeCurrent = (delegate* unmanaged<IntPtr, IntPtr, IntPtr, IntPtr, int>)F("MakeCurrent");
        _terminate = (delegate* unmanaged<IntPtr, int>)F("Terminate");
        _destroyContext = (delegate* unmanaged<IntPtr, IntPtr, int>)F("DestroyContext");
        _destroySurface = (delegate* unmanaged<IntPtr, IntPtr, int>)F("DestroySurface");

        if (win)
        {
            var getPlatformDisplay = (delegate* unmanaged<int, IntPtr, int*, IntPtr>)F("GetPlatformDisplayEXT");
            var attribs = stackalloc int[] { EGL_PLATFORM_ANGLE_TYPE_ANGLE, EGL_PLATFORM_ANGLE_TYPE_D3D11_ANGLE,
                EGL_PLATFORM_ANGLE_DEVICE_TYPE_ANGLE, preferWarp ? EGL_PLATFORM_ANGLE_DEVICE_TYPE_WARP_ANGLE : EGL_PLATFORM_ANGLE_DEVICE_TYPE_HARDWARE_ANGLE, EGL_NONE };
            _display = getPlatformDisplay(EGL_PLATFORM_ANGLE_ANGLE, IntPtr.Zero, attribs);
        }
        else
        {
            var getDisplay = (delegate* unmanaged<IntPtr, IntPtr>)F("GetDisplay");
            _display = getDisplay(IntPtr.Zero);
        }
        int major, minor;
        lock (Gate)
        {
            if (initialize(_display, &major, &minor) == 0) throw new InvalidOperationException($"EGL: Initialize fehlgeschlagen (0x{getError():X})");
            Users[_display] = Users.GetValueOrDefault(_display) + 1;
        }
        bindApi(EGL_OPENGL_ES_API);
        var cfgAttr = stackalloc int[] { EGL_RED_SIZE, 8, EGL_GREEN_SIZE, 8, EGL_BLUE_SIZE, 8, EGL_ALPHA_SIZE, 8, EGL_DEPTH_SIZE, 24,
            EGL_SURFACE_TYPE, EGL_PBUFFER_BIT, EGL_RENDERABLE_TYPE, EGL_OPENGL_ES3_BIT, EGL_NONE };
        IntPtr config; int count;
        if (chooseConfig(_display, cfgAttr, &config, 1, &count) == 0 || count == 0) throw new InvalidOperationException("EGL: keine passende Konfiguration (OpenGL ES 3)");
        var pbAttr = stackalloc int[] { EGL_WIDTH, 16, EGL_HEIGHT, 16, EGL_NONE };
        _surface = createPbuffer(_display, config, pbAttr);
        var ctxAttr = stackalloc int[] { EGL_CONTEXT_CLIENT_VERSION, 3, EGL_NONE };
        _context = createContext(_display, config, IntPtr.Zero, ctxAttr);
        if (_context == IntPtr.Zero) throw new InvalidOperationException($"EGL: CreateContext fehlgeschlagen (0x{getError():X})");
        MakeCurrent();
        Gl = GL.GetApi(name =>
        {
            var bytes = System.Text.Encoding.ASCII.GetBytes(name + "\0");
            fixed (byte* p = bytes) return getProc(p);
        });
        Renderer = Gl.GetStringS(StringName.Renderer) ?? "?";
    }

    /// <summary>Kontext anlegen (Windows: erst Grafikkarte, sonst WARP-Software).</summary>
    public static EglOffscreen Create()
    {
        try { return new EglOffscreen(false); }
        catch when (OperatingSystem.IsWindows()) { return new EglOffscreen(true); }
    }

    public void MakeCurrent()
    {
        if (_makeCurrent(_display, _surface, _surface, _context) == 0) throw new InvalidOperationException("EGL: MakeCurrent fehlgeschlagen");
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _makeCurrent(_display, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        _destroyContext(_display, _context);
        _destroySurface(_display, _surface);
        lock (Gate) { if (--Users[_display] > 0) return; Users.Remove(_display); _terminate(_display); }
    }
}
