using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using CFGBINManager;

namespace SiennaEditor;

public sealed partial class EditorWindow
{
    private async void ExportBatchClicked(object? sender, RoutedEventArgs args)
    {
        if (busy) return;
        try { ApplyFields(); }
        catch (Exception error) { Status.Text = Translate("Ui.CannotExport") + error.Message; return; }
        var dialog = new Window
        {
            Title = Translate("Ui.ExportBatch"), Width = 620, Height = 520, MinWidth = 560, MinHeight = 460,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background, Foreground = Foreground, FontFamily = FontFamily
        };
        var input = new TextBox { IsReadOnly = true, PlaceholderText = Translate("Ui.SelectAFolderContainingBINFiles") };
        var output = new TextBox { IsReadOnly = true, PlaceholderText = Translate("Ui.SelectAnOutputFolder") };
        var browse = new Button { Content = Translate("Ui.Browse") };
        var browseOutput = new Button { Content = Translate("Ui.Browse") };
        var recursive = new CheckBox { Content = Translate("Ui.RecursiveBatch") };
        var custom = new CheckBox { Content = Translate("Ui.CustomOutputFolder") };
        var outputRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, IsVisible = false };
        outputRow.Children.Add(output); Grid.SetColumn(browseOutput, 1); outputRow.Children.Add(browseOutput);
        custom.IsCheckedChanged += (_, _) => outputRow.IsVisible = custom.IsChecked == true;
        var sourceRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        sourceRow.Children.Add(input); Grid.SetColumn(browse, 1); sourceRow.Children.Add(browse);
        DocumentExportFormat[] formats = [DocumentExportFormat.Cfg, DocumentExportFormat.Json, DocumentExportFormat.Xml, DocumentExportFormat.Yaml];
        var format = new ComboBox { ItemsSource = formats.Select(DocumentFiles.ExportLabel).ToArray(), SelectedIndex = 0 };
        Avalonia.Automation.AutomationProperties.SetName(format, Translate("Ui.ExportFormat"));
        Avalonia.Automation.AutomationProperties.SetAutomationId(format, "batch-export-format");
        var formatRow = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
            Children = { new TextBlock { Text = Translate("Ui.Format"), VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, format }
        };
        var options = new StackPanel { Spacing = 12, Children = { sourceRow, recursive, custom, outputRow, formatRow } };
        var progress = new ProgressBar { Minimum = 0, Maximum = 1, Height = 7 };
        var summary = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var details = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 120 };
        var export = new Button { Content = Translate("Ui.Export"), IsEnabled = false };
        var close = new Button { Content = Translate("Ui.Close") };
        bool running = false; CancellationTokenSource? cancellation = null;
        async Task PickFolder(TextBox destination)
        {
            try
            {
                var folders = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Translate("Ui.SelectFolder"), AllowMultiple = false });
                if (folders.Count == 1) destination.Text = folders[0].TryGetLocalPath() ?? throw new IOException(Translate("Ui.ChooseALocalFolder"));
                export.IsEnabled = !string.IsNullOrEmpty(input.Text);
            }
            catch (Exception error) { summary.Text = Translate("Ui.CannotSelectFolder") + error.Message; }
        }
        browse.Click += async (_, _) => await PickFolder(input);
        browseOutput.Click += async (_, _) => await PickFolder(output);
        close.Click += (_, _) => { if (running) cancellation?.Cancel(); else dialog.Close(); };
        dialog.Closing += (_, e) => { if (running) { e.Cancel = true; cancellation?.Cancel(); summary.Text = Translate("Ui.CancellingAfterTheCurrentFile"); } };
        export.Click += async (_, _) =>
        {
            if (running) return;
            if (custom.IsChecked == true && string.IsNullOrEmpty(output.Text)) { summary.Text = Translate("Ui.SelectTheOutputFolderFirst"); return; }
            string source = Path.GetFullPath(input.Text!);
            string destination = Path.GetFullPath(custom.IsChecked == true ? output.Text! : source);
            bool recurse = recursive.IsChecked == true;
            var exportFormat = formats[format.SelectedIndex];
            var root = StructureCatalog.Parse(catalogRoot.ToText());
            var selected = catalog.ProfileName is null ? root : root.ForProfile(catalog.ProfileName);
            var protectedPaths = sessions.Select(session => session.SourcePath).Concat(structureFiles.Select(file => file.Path))
                .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            running = true; busy = true; options.IsEnabled = false; export.IsEnabled = false; close.Content = Translate("Ui.Cancel");
            cancellation = new CancellationTokenSource(); var token = cancellation.Token;
            try
            {
                var result = await Task.Run(() => DocumentFiles.ExportBatch(source, destination, recurse, exportFormat, selected, protectedPaths,
                    update => Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        progress.Maximum = Math.Max(1, update.Total); progress.Value = update.Visited;
                        summary.Text = $"{update.Visited:N0} / {update.Total:N0} · {update.File}";
                    }).GetAwaiter().GetResult(), token));
                summary.Text = result.ToString();
                details.Text = string.Join(Environment.NewLine, result.Failures);
            }
            catch (Exception error) { summary.Text = Translate("Ui.BatchExportFailed") + error.Message; }
            finally { running = false; busy = false; options.IsEnabled = true; export.IsEnabled = true; close.Content = Translate("Ui.Close"); cancellation.Dispose(); cancellation = null; }
        };
        var body = new Grid { Margin = new Thickness(20), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto"), RowSpacing = 14 };
        Grid.SetRow(options, 0); body.Children.Add(options); Grid.SetRow(progress, 1); body.Children.Add(progress);
        Grid.SetRow(summary, 2); body.Children.Add(summary); Grid.SetRow(details, 3); body.Children.Add(details);
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Spacing = 10, Children = { export, close } };
        Grid.SetRow(buttons, 4); body.Children.Add(buttons); dialog.Content = body;
        await dialog.ShowDialog(this);
    }

}
