using System.Reflection;
using System.Windows;
using System.Windows.Threading;

namespace L12.App;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnUnhandledException;
    }

    /// <summary>Open the shell (home screen); a command-line project path opens straight into its device view.</summary>
    private void OnStartup(object sender, StartupEventArgs e)
    {
        ForceLeftToRightMenus();

        var shell = new ShellWindow();
        shell.Show();

        string? path = e.Args.Length > 0 && System.IO.Directory.Exists(e.Args[0]) ? e.Args[0] : null;
        if (path != null) shell.OpenProject(path);
    }

    /// <summary>
    /// Windows' "MenuDropAlignment" (right-aligned menus — often on where pen/tablet input has been
    /// configured) makes WPF drop every menu to the LEFT of its target, which puts the take list on
    /// top of the track labels instead of beside the filename. WPF caches the setting in a private
    /// field and offers no public override, so clear it for this process.
    /// </summary>
    private static void ForceLeftToRightMenus()
    {
        if (!SystemParameters.MenuDropAlignment) return;
        try
        {
            typeof(SystemParameters)
                .GetField("_menuDropAlignment", BindingFlags.NonPublic | BindingFlags.Static)
                ?.SetValue(null, false);
        }
        catch { /* cosmetic only — menus just keep opening to the left */ }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        MessageBox.Show(e.Exception.Message, "エラー", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
