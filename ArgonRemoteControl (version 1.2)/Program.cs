using Avalonia;
using System.Globalization;

namespace ArgonRemoteControl;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        var russianCulture = CultureInfo.GetCultureInfo("ru-RU");
        CultureInfo.DefaultThreadCurrentCulture = russianCulture;
        CultureInfo.DefaultThreadCurrentUICulture = russianCulture;
        Thread.CurrentThread.CurrentCulture = russianCulture;
        Thread.CurrentThread.CurrentUICulture = russianCulture;

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .ConfigureFonts(fontManager =>
            {
                fontManager.AddFontCollection(new FiveKaFontCollection());
            })
            .LogToTrace();
}
