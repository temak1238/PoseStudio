using Android.App;
using Android.Runtime;

namespace PoseStudio.Tablet;

[Application]
public class MainApplication : MauiApplication
{
	public MainApplication(IntPtr handle, JniHandleOwnership ownership)
		: base(handle, ownership)
	{
	}

	/// <summary>Größe der Bedienung: MAUI merkt sich die Bildschirmdichte beim ersten Zugriff für die ganze Laufzeit, also zuerst mit der eigenen Dichte
	/// zugreifen. (AttachBaseContext geht hier nicht: Es läuft, bevor .NET gestartet ist.)</summary>
	public override void OnCreate()
	{
		if (PoseStudio.Mobile.UiScale.Wrap(this) is { } scaled) Microsoft.Maui.Platform.ContextExtensions.ToPixels(scaled, 1);
		base.OnCreate();
	}

	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
}
