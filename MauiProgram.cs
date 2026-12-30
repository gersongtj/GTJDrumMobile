using Microsoft.Extensions.Logging;
using GTJDrumMobile.Services;

#if ANDROID
using GTJDrumMobile.Platforms.Android.Services;
#endif

namespace GTJDrumMobile
{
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

#if DEBUG
    		builder.Logging.AddDebug();
#endif
            builder.Services.AddSingleton<KitImportService>();
            builder.Services.AddSingleton<RecordingService>();
            builder.Services.AddSingleton<DrumSessionService>();
#if ANDROID
            builder.Services.AddSingleton<IAudioService, AudioService>();
            builder.Services.AddSingleton<IMidiService, MidiService>();
            builder.Services.AddSingleton<IPlayAlongService, PlayAlongService>();
#endif
            return builder.Build();
        }
    }
}
