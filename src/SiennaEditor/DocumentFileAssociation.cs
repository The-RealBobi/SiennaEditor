using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SiennaEditor;

internal static class DocumentFileAssociation
{
    private const string LaunchServicesTool = "/System/Library/Frameworks/CoreServices.framework/Frameworks/LaunchServices.framework/Support/lsregister";
    private const string LinuxDesktopId = "com.bobi.siennaeditor";
    private const string DocumentMime = "application/x-level5-cfgbin";
    private const string BatchMime = "application/x-sienna-batchcfg";

    private static string? PackagedExecutable
    {
        get
        {
            string? executable = Environment.ProcessPath;
            string name = OperatingSystem.IsWindows() ? "Sienna Editor.exe" : "Sienna Editor";
            if (executable is null || !Path.GetFileName(executable).Equals(name, StringComparison.OrdinalIgnoreCase)
                || File.Exists(Path.ChangeExtension(executable, ".dll")))
                return null;
            return executable;
        }
    }

    private static DirectoryInfo? MacBundle(string executable)
    {
        var macOS = new FileInfo(executable).Directory;
        var contents = macOS?.Parent;
        var bundle = contents?.Parent;
        return macOS?.Name == "MacOS" && contents?.Name == "Contents"
            && bundle?.Extension == ".app" && File.Exists(Path.Combine(contents.FullName, "Info.plist"))
            ? bundle : null;
    }

    internal static bool CanRegister => PackagedExecutable is { } executable &&
        (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() ||
            (OperatingSystem.IsMacOS() && MacBundle(executable) is not null));

    internal static Task RegisterAsync() => Task.Run(() =>
    {
        if (PackagedExecutable is not { } executable)
            throw new InvalidOperationException("File associations require a packaged application.");
        if (OperatingSystem.IsWindows())
            RegisterWindows(executable);
        else if (OperatingSystem.IsMacOS() && MacBundle(executable) is { } bundle)
            RunDesktopTool(LaunchServicesTool, "-f", bundle.FullName);
        else if (OperatingSystem.IsLinux())
            RegisterLinux(executable);
        else
            throw new InvalidOperationException("File associations are unavailable for this distribution.");
    });

    [SupportedOSPlatform("windows")]
    private static void RegisterWindows(string executable)
    {
        const string id = "SiennaEditor.Document";
        const string capabilitiesPath = @"Software\SiennaEditor\Capabilities";
        string command = $"\"{executable}\" \"%1\"";
        using var classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes");
        using var application = classes.CreateSubKey($@"Applications\{Path.GetFileName(executable)}");
        application.SetValue("FriendlyAppName", "Sienna Editor");
        using (var open = application.CreateSubKey(@"shell\open\command"))
            open.SetValue("", command);
        using var supported = application.CreateSubKey("SupportedTypes");
        using var capabilities = Registry.CurrentUser.CreateSubKey(capabilitiesPath);
        capabilities.SetValue("ApplicationName", "Sienna Editor");
        capabilities.SetValue("ApplicationDescription", "Level-5 CFG, BIN and batchCFG editor");
        using var fileAssociations = capabilities.CreateSubKey("FileAssociations");
        using var document = classes.CreateSubKey(id);
        document.SetValue("", "Sienna Editor document");
        using (var open = document.CreateSubKey(@"shell\open\command"))
            open.SetValue("", command);
        foreach (string extension in DocumentFiles.AssociatedExtensions.Append(DocumentFiles.BatchExtension))
        {
            supported.SetValue(extension, "");
            fileAssociations.SetValue(extension, id);
            using var choices = classes.CreateSubKey($@"{extension}\OpenWithProgids");
            choices.SetValue(id, Array.Empty<byte>(), RegistryValueKind.None);
        }
        using var registered = Registry.CurrentUser.CreateSubKey(@"Software\RegisteredApplications");
        registered.SetValue("Sienna Editor", capabilitiesPath);
        NotifyAssociationChanged(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    private static void RegisterLinux(string executable)
    {
        string? configuredDataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        string dataHome = Path.IsPathFullyQualified(configuredDataHome ?? "")
            ? configuredDataHome!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        var mime = new StringBuilder($"""
            <?xml version="1.0" encoding="UTF-8"?>
            <mime-info xmlns="http://www.freedesktop.org/standards/shared-mime-info">
              <mime-type type="{DocumentMime}">
                <comment>Level-5 CFG or BIN document</comment>
                <glob pattern="*.cfg.bin"/>
                <magic priority="70"><match type="string" value="RDBNP" offset="0"/></magic>
            """);
        // Generic .bin also covers formats unrelated to the editor. Use the compound suffix and known magic.
        foreach (string extension in DocumentFiles.AssociatedExtensions.Where(extension => extension != ".bin"))
            mime.AppendLine().Append($"""    <glob pattern="*{extension}"/>""");
        mime.AppendLine().Append($"""
              </mime-type>
              <mime-type type="{BatchMime}">
                <comment>Sienna Editor batchCFG</comment>
                <glob pattern="*{DocumentFiles.BatchExtension}"/>
              </mime-type>
            </mime-info>
            """);
        var staging = Directory.CreateTempSubdirectory("sienna-associations-");
        try
        {
            string definition = Path.Combine(staging.FullName, "the-realbobi-sienna-editor.xml");
            File.WriteAllText(definition, mime.ToString());
            RunDesktopTool("xdg-mime", "install", "--mode", "user", definition);
        }
        finally
        {
            staging.Delete(recursive: true);
        }

        // A Desktop Entry decodes escapes both in the string value and in the quoted Exec argument.
        string exec = executable.Replace("\\", "\\\\\\\\").Replace("\"", "\\\\\"")
            .Replace("$", "\\\\$").Replace("\x60", "\\\\\x60").Replace("%", "%%")
            .Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");
        string applications = Directory.CreateDirectory(Path.Combine(dataHome, "applications")).FullName;
        File.WriteAllText(Path.Combine(applications, LinuxDesktopId + ".desktop"), $"""
            [Desktop Entry]
            Type=Application
            Name=Sienna Editor
            Exec="{exec}" %f
            MimeType={DocumentMime};{BatchMime};
            Terminal=false

            """);
        try { RunDesktopTool("update-desktop-database", applications); }
        catch (System.ComponentModel.Win32Exception error) when (error.NativeErrorCode == 2)
        {
            // Some desktops discover desktop entries without this optional cache.
        }
    }

    private static void RunDesktopTool(string path, params string[] arguments)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false, RedirectStandardError = true };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException($"Could not start {Path.GetFileName(path)}.");
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
            throw new IOException($"{Path.GetFileName(path)} returned {process.ExitCode}: {error.Trim()}");
    }

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify")]
    private static extern void NotifyAssociationChanged(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
