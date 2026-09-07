using Avalonia;

namespace Sisyphos.App;

internal static class Program
{
    /// <remarks>
    /// ⚠️ STAThread, and it is not decoration on Windows: the clipboard and the shell dialogs the
    /// hand will eventually touch both require it, and the failure without it is an exception from
    /// deep inside COM that says nothing about threading models.
    /// </remarks>
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
