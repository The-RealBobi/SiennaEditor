using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;

namespace SiennaEditor;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        RegisterMacBundleLibraries();
        UiText.Initialize();
        if (CommandLine.IsCommand(args)) return CommandLine.Run(args);
        return AppBuilder.Configure<App>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    private static void RegisterMacBundleLibraries()
    {
        if (!OperatingSystem.IsMacOS() || Path.GetDirectoryName(Environment.ProcessPath) is not { } executableDirectory)
            return;
        string libraries = Path.GetFullPath(Path.Combine(executableDirectory, "..", "Resources", "lib"));
        if (!Directory.Exists(libraries)) return;
        // The signed macOS bundle stores managed sidecars as resources, separate from the native host.
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            if (name.Name is not ("CriFsV2Lib" or "CriFsV2Lib.Definitions")) return null;
            string path = Path.Combine(libraries, name.Name + ".dll");
            return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
        };
    }
}

public sealed class App : Application
{
    public override void Initialize()
    {
        Name = "Sienna Editor";
        UiText.InstallResources(this);
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new EditorWindow();
            desktop.MainWindow = window;
            if (desktop.Args is [var path, ..])
                window.Opened += async (_, _) => await window.OpenPathAsync(path);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
