using System.Runtime.InteropServices;
using Silk.NET.OpenGLES;

namespace PoseStudio.Render;

/// <summary>OpenGL-ES-Funktionen des gerade aktiven Kontexts laden (z. B. aus einer Android-GLSurfaceView).</summary>
public static unsafe class GlLoader
{
    /// <summary>Android: Funktionen direkt aus libGLESv3.so, sonst über eglGetProcAddress (Erweiterungen).</summary>
    public static GL ForAndroid()
    {
        var gles = NativeLibrary.Load("libGLESv3.so");
        var egl = NativeLibrary.Load("libEGL.so");
        var getProc = (delegate* unmanaged<byte*, IntPtr>)NativeLibrary.GetExport(egl, "eglGetProcAddress");
        return GL.GetApi(name =>
        {
            if (NativeLibrary.TryGetExport(gles, name, out var p)) return p;
            var bytes = System.Text.Encoding.ASCII.GetBytes(name + "\0");
            fixed (byte* b = bytes) return getProc(b);
        });
    }
}
