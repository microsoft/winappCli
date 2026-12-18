using System;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace FieldNotes;

/// <summary>Watches the Downloads folder and shows a Windows notification for each new file.</summary>
public sealed class DownloadWatcher
{
    private static readonly string[] Ignored = { ".tmp", ".crdownload", ".part" };
    private readonly MainWindow _window;
    private FileSystemWatcher? _watcher;

    public DownloadWatcher(MainWindow window) => _window = window;

    public void Start()
    {
        var folder = DownloadsFolder();
        if (!Directory.Exists(folder)) return;
        _watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName, EnableRaisingEvents = true };
        _watcher.Created += (_, e) => OnArrived(e.FullPath);
        _watcher.Renamed += (_, e) => OnArrived(e.FullPath);
    }

    private void OnArrived(string path)
    {
        var name = Path.GetFileName(path);
        if (Array.Exists(Ignored, x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase))) return;
        _window.DispatcherQueue.TryEnqueue(() => _window.AddDownload(name));
        Notify(name);
    }

    private void Notify(string name)
    {
        try
        {
            var xml = new XmlDocument();
            xml.LoadXml("<toast><visual><binding template=\"ToastGeneric\"><text>New download</text><text></text></binding></visual></toast>");
            xml.GetElementsByTagName("text")[1].AppendChild(xml.CreateTextNode(name));
            ToastNotificationManager.CreateToastNotifier().Show(new ToastNotification(xml));
        }
        catch (Exception ex)
        {
            _window.DispatcherQueue.TryEnqueue(() => _window.ShowError($"Couldn't show a notification for {name}: {ex.Message}"));
        }
    }

    private static string DownloadsFolder()
    {
        var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        if (SHGetKnownFolderPath(downloads, 0, IntPtr.Zero, out var path) == 0) return path;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint flags, IntPtr token, out string path);
}
