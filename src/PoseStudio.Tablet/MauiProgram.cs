using Microsoft.Extensions.Logging;

namespace PoseStudio.Tablet;

public static class MauiProgram
{
	public static MauiApp CreateMauiApp()
	{
		var builder = MauiApp.CreateBuilder();
		builder
			.UseMauiApp<App>()
			.ConfigureFonts(fonts =>
			{
				fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
				fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
			});

#if ANDROID
		EditorScrollFix.Register();
#endif

#if DEBUG
		builder.Logging.AddDebug();
#endif

		PromptAssistPage.RegisterKeys();
		return builder.Build();
	}
}
