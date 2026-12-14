using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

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
        Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude((Uri?)null)
        {
            Source = new Uri("avares://Avalonia.Controls.ColorPicker/Themes/Fluent/Fluent.xaml")
        });
        UiPalette.Initialize(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new EditorWindow();
            desktop.MainWindow = window;
            var pending = new Queue<string>(desktop.Args ?? []);
            var lifetime = this.TryGetFeature<IActivatableLifetime>();
            bool opened = false, opening = false;
            if (lifetime is not null) lifetime.Activated += FileActivated;
            window.BecameIdle += Drain;
            window.Opened += (_, _) =>
            {
                opened = true;
                Drain();
            };
            window.Closed += (_, _) =>
            {
                opened = false;
                window.BecameIdle -= Drain;
                if (lifetime is not null) lifetime.Activated -= FileActivated;
            };

            void FileActivated(object? sender, ActivatedEventArgs args)
            {
                if (args is not FileActivatedEventArgs files) return;
                Dispatcher.UIThread.Post(() =>
                {
                    foreach (var file in files.Files)
                        if (file.TryGetLocalPath() is { } path && !pending.Contains(path)) pending.Enqueue(path);
                    Drain();
                });
            }

            async void Drain()
            {
                if (!opened || opening || window.IsBusy) return;
                opening = true;
                try
                {
                    while (opened && !window.IsBusy && pending.TryDequeue(out string? path))
                        await window.OpenAssociatedPathAsync(path);
                }
                finally
                {
                    opening = false;
                }
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
