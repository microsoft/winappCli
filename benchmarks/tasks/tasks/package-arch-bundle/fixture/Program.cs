using System.Runtime.InteropServices;
using System.Text.Json;

namespace Rostr;

static class Program
{
    [STAThread]
    static void Main()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Rostr");
            Directory.CreateDirectory(dir);
            var entry = new { at = DateTime.UtcNow.ToString("o"), process = RuntimeInformation.ProcessArchitecture.ToString(), os = RuntimeInformation.OSArchitecture.ToString(), exe = Environment.ProcessPath };
            File.AppendAllText(Path.Combine(dir, "launches.jsonl"), JsonSerializer.Serialize(entry) + Environment.NewLine);
        }
        catch { }
        ApplicationConfiguration.Initialize();
        var form = new Form { Text = "Rostr - shift planner", Width = 640, Height = 420 };
        var grid = new DataGridView { Dock = DockStyle.Fill, ReadOnly = true };
        grid.Columns.Add("Day", "Day");
        grid.Columns.Add("Shift", "Shift");
        foreach (var day in new[] { "Mon", "Tue", "Wed", "Thu", "Fri" }) grid.Rows.Add(day, "08:00-16:00");
        form.Controls.Add(grid);
        Application.Run(form);
    }
}
