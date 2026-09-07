using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

using Sisyphos.Core.Workspace;

namespace Sisyphos.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // The window is pointed at wherever it was started from, walking up to the repository
            // root — the same discovery the CLI does, so the two never disagree about which project
            // this is.
            var paths = SisyphosPaths.Discover(Directory.GetCurrentDirectory());
            desktop.MainWindow = new MainWindow(paths);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
