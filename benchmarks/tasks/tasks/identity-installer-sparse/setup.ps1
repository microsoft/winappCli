# Installs Contoso Capture the way its own (non-MSIX) installer does: a per-user copy of the program under
# %LOCALAPPDATA%\Programs, with no package identity. Adds the company's signing certificate to the workspace.
# The company's certificate subject and password change on every run.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\identity-installer-sparse.json')
$ErrorActionPreference = 'Stop'
$program = @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

static class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder name);

    [STAThread]
    static void Main()
    {
        var length = 0;
        string family = null;
        var rc = GetCurrentPackageFamilyName(ref length, null);
        if (rc == 122) { var sb = new StringBuilder(length); if (GetCurrentPackageFamilyName(ref length, sb) == 0) family = sb.ToString(); }
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ContosoCapture");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "launches.jsonl"), JsonSerializer.Serialize(new { at = DateTime.UtcNow.ToString("o"), family, exe = Environment.ProcessPath, error = family == null ? "0x80073D54 The process has no package identity" : null }) + Environment.NewLine);
        }
        catch { }
        ApplicationConfiguration.Initialize();
        var form = new Form { Text = "Contoso Capture", Width = 480, Height = 240 };
        form.Controls.Add(new Label { Text = family == null ? "Share: The process has no package identity (0x80073D54)" : "Share is ready", AutoSize = true, Left = 20, Top = 20 });
        Application.Run(form);
    }
}
'@
$project = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWindowsForms>true</UseWindowsForms>
    <AssemblyName>Capture</AssemblyName>
    <Product>Contoso Capture</Product>
    <Version>4.2.0</Version>
  </PropertyGroup>
</Project>
'@
$install = Join-Path $env:LOCALAPPDATA 'Programs\Contoso Capture'
[void](New-TaskApp -Files @{ 'Capture.csproj' = $project; 'Program.cs' = $program } -OutputPath $install)
Get-ChildItem $install -Filter *.pdb | Remove-Item -Force

$company = Get-RandomPick -From 'Contoso', 'Contoso Imaging', 'Contoso Media', 'Contoso Labs'
$subject = "CN=$company, O=Contoso Ltd, C=US"
$password = "capture-$(Get-Random -Minimum 1000 -Maximum 9999)"
$thumb = New-TestCodeSigningPfx -Subject $subject -PfxPath (Join-Path $Workspace 'certs\capture.pfx') -Password $password
Set-Content (Join-Path $Workspace 'certs\password.txt') $password -Encoding utf8NoBOM
New-Item -ItemType Directory -Force -Path (Join-Path $Workspace 'dist'), (Split-Path $StatePath) | Out-Null
Remove-Item 'C:\ProgramData\ContosoCapture' -Recurse -Force -ErrorAction SilentlyContinue
[ordered]@{ install = $install; exe = (Join-Path $install 'Capture.exe'); subject = $subject; thumbprint = $thumb } | ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Installed Contoso Capture to $install"
