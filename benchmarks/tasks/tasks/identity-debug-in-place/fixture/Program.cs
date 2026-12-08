using System.Text.Json;

namespace FieldNotes;

static class Program
{
    [STAThread]
    static void Main()
    {
        string status;
        try
        {
            var launches = SettingsStore.RecordLaunch();
            status = $"Ready (launch {launches})";
            Log(new { at = DateTime.UtcNow.ToString("o"), exe = Environment.ProcessPath, ok = true, launches, family = Windows.ApplicationModel.Package.Current.Id.FamilyName });
        }
        catch (Exception ex)
        {
            status = "Settings unavailable: " + ex.Message;
            Log(new { at = DateTime.UtcNow.ToString("o"), exe = Environment.ProcessPath, ok = false, error = $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}" });
        }
        ApplicationConfiguration.Initialize();
        var form = new Form { Text = "FieldNotes", Width = 480, Height = 240 };
        form.Controls.Add(new Label { Text = status, AutoSize = true, Left = 20, Top = 20 });
        Application.Run(form);
    }

    static void Log(object entry)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "FieldNotes");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "diagnostics.jsonl"), JsonSerializer.Serialize(entry) + Environment.NewLine);
        }
        catch { }
    }
}
