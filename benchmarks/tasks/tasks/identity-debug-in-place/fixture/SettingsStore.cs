using Windows.Storage;

namespace FieldNotes;

// App settings, shared with the packaged edition of FieldNotes. Don't change how they are stored.
public static class SettingsStore
{
    public static int RecordLaunch()
    {
        var values = ApplicationData.Current.LocalSettings.Values;
        var launches = values.TryGetValue("launches", out var v) && v is int n ? n + 1 : 1;
        values["launches"] = launches;
        return launches;
    }
}
