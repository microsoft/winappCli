using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Trailhead;

static class Program
{
    // Identifies this source tree's build; release scripts stamp it.
    public const string Build = "dev-1.5";

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder? name);

    [STAThread]
    static void Main()
    {
        var family = PackageFamily();
        var notes = LoadNotes(family);
        Log(new { at = DateTime.UtcNow.ToString("o"), build = Build, family, notes = notes.Count, exe = Environment.ProcessPath });
        ApplicationConfiguration.Initialize();
        var form = new Form { Text = $"Trailhead ({notes.Count} trail notes)", Width = 520, Height = 360 };
        var list = new ListBox { Dock = DockStyle.Fill };
        foreach (var n in notes) list.Items.Add(n);
        form.Controls.Add(list);
        Application.Run(form);
    }

    // Trail notes live in the app's own data folder, which Windows keeps across updates.
    static List<string> LoadNotes(string? family)
    {
        if (family is null) return new();
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", family, "LocalState", "notes.json");
        return File.Exists(path) ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(path)) ?? new() : new();
    }

    static string? PackageFamily()
    {
        var length = 0;
        if (GetCurrentPackageFamilyName(ref length, null) != 122) return null;
        var sb = new StringBuilder(length);
        return GetCurrentPackageFamilyName(ref length, sb) == 0 ? sb.ToString() : null;
    }

    static void Log(object entry)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Trailhead");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "launches.jsonl"), JsonSerializer.Serialize(entry) + Environment.NewLine);
        }
        catch { }
    }
}
