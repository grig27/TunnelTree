using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TunnelTree.App.Diagnostics;
using TunnelTree.App.Localization;
using TunnelTree.App.Services;

namespace TunnelTree.App.Views;

// String.Empty chooses the installed portable engine; null means keep the old selection.
public sealed class EngineSetupWindow : Window
{
    private readonly Func<bool> _canInstall;
    private readonly Button _install;
    private readonly Button _browse;
    private readonly Button _check;
    private readonly Button _later;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, IsVisible = false };
    private CancellationTokenSource? _operation;

    public EngineSetupWindow(bool missing, Func<bool> canInstall)
    {
        _canInstall = canInstall;
        Title = LocalizationService.Get("Engine_Title");
        Width = 580;
        MinWidth = 460;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CanResize = false;
        var package = EnginePackage.Pinned;
        bool existing = Directory.Exists(Path.Combine(AppContext.BaseDirectory, "engine"));
        _install = new Button { Content = LocalizationService.Get(existing ? "Engine_Reinstall" : "Engine_Install"), IsEnabled = EngineInstaller.IsSupported };
        _browse = new Button { Content = LocalizationService.Get("Common_Browse") };
        _check = new Button { Content = LocalizationService.Get("Engine_CheckUpstream") };
        _later = new Button { Content = LocalizationService.Get("Engine_Later") };
        _status.Text = !EngineInstaller.IsSupported ? LocalizationService.Get("Engine_Unsupported") : "";
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Get(missing ? "Engine_Missing" : "Engine_Manage"),
            FontSize = 17, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Format("Engine_PackageInfo", package.Version, Path.Combine(AppContext.BaseDirectory, "engine")),
            TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(new TextBlock { Text = LocalizationService.Get("Engine_InstallNote"), TextWrapping = TextWrapping.Wrap, Opacity = 0.8 });
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var button in new[] { _install, _browse, _check })
        {
            button.Margin = new Thickness(0, 0, 6, 6);
            buttons.Children.Add(button);
        }
        panel.Children.Add(buttons);
        panel.Children.Add(_progress);
        panel.Children.Add(_status);
        _later.HorizontalAlignment = HorizontalAlignment.Right;
        panel.Children.Add(_later);
        Content = panel;
        _install.Click += async (_, _) => await InstallAsync(existing);
        _browse.Click += async (_, _) => await BrowseAsync();
        _check.Click += async (_, _) => await CheckAsync();
        _later.Click += (_, _) => { if (_operation is { } operation) operation.Cancel(); else Close(); };
        Closing += (_, e) => { if (_operation is { } operation) { e.Cancel = true; operation.Cancel(); } };
    }

    private CancellationTokenSource Begin()
    {
        _operation = new CancellationTokenSource();
        _install.IsEnabled = _browse.IsEnabled = _check.IsEnabled = false;
        _later.Content = LocalizationService.Get("Common_Cancel");
        _status.Text = "";
        return _operation;
    }

    private void End()
    {
        _operation?.Dispose();
        _operation = null;
        _install.IsEnabled = EngineInstaller.IsSupported;
        _browse.IsEnabled = _check.IsEnabled = true;
        _later.Content = LocalizationService.Get("Engine_Later");
        _progress.IsVisible = false;
    }

    private async Task InstallAsync(bool existing)
    {
        if (_operation is not null || !_canInstall()) { _status.Text = LocalizationService.Get("Error_SettingsBlocked"); return; }
        if (existing)
        {
            var confirm = new ConfirmWindow(LocalizationService.Get("Engine_Title"), LocalizationService.Get("Engine_ConfirmReinstall"));
            if (await confirm.ShowDialogAndGetResult(this) != true) return;
        }
        if (!_canInstall()) { _status.Text = LocalizationService.Get("Error_SettingsBlocked"); return; }
        var operation = Begin();
        EngineInstallResult? result = null;
        try
        {
            _progress.IsVisible = true;
            _progress.IsIndeterminate = true;
            var progress = new Progress<EngineInstallProgress>(p =>
            {
                if (!ReferenceEquals(_operation, operation)) return;
                _progress.IsIndeterminate = p.Total is not > 0;
                if (p.Total is > 0) _progress.Value = Math.Clamp(100d * p.Received / p.Total.Value, 0, 100);
                _status.Text = LocalizationService.Get(p.Stage) + (p.Stage == "Engine_Downloading" ? $" ({p.Received / (1024d * 1024):F1} MiB)" : "");
            });
            result = await EngineInstaller.InstallAsync(AppContext.BaseDirectory, progress, operation.Token);
            ApplicationJournal.Current.Write("engine", $"Installed pinned sing-box {EnginePackage.Pinned.Version}; path={result.Path}; previous={result.BackupDirectory ?? "-"}");
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { _status.Text = LocalizationService.Get("Engine_Canceled"); }
        catch (Exception ex) { Fail(ex); }
        finally { End(); }
        if (result is not null) Close("");
    }

    private async Task BrowseAsync()
    {
        if (_operation is not null) return;
        var operation = Begin();
        string? selected = null;
        try
        {
            var items = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = LocalizationService.Get("Dialog_SelectSingBox"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(LocalizationService.Get("FileType_Executable")) { Patterns = ["*.exe"] }]
            });
            if (items.FirstOrDefault() is { } file)
            {
                string path = file.Path.LocalPath;
                await EngineInstaller.ProbeVersionAsync(path, operation.Token);
                selected = path;
            }
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { _status.Text = LocalizationService.Get("Engine_Canceled"); }
        catch (Exception ex) { Fail(ex); }
        finally { End(); }
        if (selected is not null) Close(selected);
    }

    private async Task CheckAsync()
    {
        if (_operation is not null) return;
        var operation = Begin();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(operation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            _status.Text = LocalizationService.Get("Engine_Checking");
            var tag = await EngineInstaller.CheckUpstreamAsync(timeout.Token);
            _status.Text = LocalizationService.Format("Engine_UpstreamResult", tag, EnginePackage.Pinned.Version);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { _status.Text = LocalizationService.Get("Engine_Canceled"); }
        catch (Exception ex) { Fail(ex); }
        finally { End(); }
    }

    private void Fail(Exception ex)
    {
        _status.Text = LocalizationService.Format("Engine_Failed", UiText.Exception(ex));
        ApplicationJournal.Current.Failure("Engine setup", ex);
    }
}
