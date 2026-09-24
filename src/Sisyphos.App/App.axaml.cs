using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Sisyphos.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // ⚠️ The window no longer aims at the folder it was started from. It lists every session
            // on this machine and the operator picks — which is what they asked for on 24/09/2026, and
            // what ends the double click inside bin\Debug that showed SISYPHOS itself because the walk
            // up to a .git landed there. --cli says where the command line is (start.bat passes it);
            // --root opens on one session (the elevated restart passes it).
            var args = desktop.Args ?? [];
            desktop.MainWindow = new MainWindow(Argument(args, "--cli"), Argument(args, "--root"));
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static string? Argument(string[] args, string name)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }
}
