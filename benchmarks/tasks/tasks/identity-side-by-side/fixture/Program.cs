using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace NoteSync;

static class Program
{
    // Identifies this checkout's build; the build scripts stamp it.
    public const string Build = "dev";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder? name);

    [STAThread]
    static void Main()
    {
        var length = 0;
        string? family = null;
        if (GetCurrentPackageFamilyName(ref length, null) == 122)
        {
            var sb = new StringBuilder(length);
            if (GetCurrentPackageFamilyName(ref length, sb) == 0) family = sb.ToString();
        }
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NoteSync");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "launches.jsonl"), JsonSerializer.Serialize(new { at = DateTime.UtcNow.ToString("o"), build = Build, family, exe = Environment.ProcessPath }) + Environment.NewLine);
        }
        catch { }
        ApplicationConfiguration.Initialize();
        var form = new Form { Text = $"NoteSync ({Build})", Width = 480, Height = 240 };
        form.Controls.Add(new Label { Text = family is null ? "No identity: sync is off" : $"Syncing as {family}", AutoSize = true, Left = 20, Top = 20 });
        Application.Run(form);
    }
}
