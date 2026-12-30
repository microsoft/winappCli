using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.Storage;

namespace FieldNotes;

public partial class App : Application
{
    private MainWindow? _window;
    private DownloadWatcher? _watcher;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();

        // Opened from File Explorer: show that file.
        var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
        if (activation.Kind == ExtendedActivationKind.File && activation.Data is IFileActivatedEventArgs fileArgs)
        {
            var file = fileArgs.Files.OfType<IStorageFile>().FirstOrDefault();
            if (file is not null) _window.OpenFile(file.Path);
        }
        else if (Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(a => a.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) is { } path)
        {
            _window.OpenFile(path);
        }

        SignIn.EnsureRegistered();
        _watcher = new DownloadWatcher(_window);
        _watcher.Start();
    }
}
