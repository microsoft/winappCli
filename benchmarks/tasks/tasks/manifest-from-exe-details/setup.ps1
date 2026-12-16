# Builds the release of a small WinForms tool into app\ (its source is not in the workspace) and the company's
# signing certificate. The product, company, description, version and exe name change on every run; they are
# only in the program's file properties.
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\manifest-from-exe-details.json')
$ErrorActionPreference = 'Stop'
$pick = Get-RandomPick -From 'Litware|Inspector|Checks equipment against the inspection schedule', 'Proseware|Scheduler|Plans crew shifts across sites', 'Adatum|FieldSurvey|Records site surveys offline', 'Tailspin|FleetLog|Logs vehicle trips and fuel', 'Woodgrove|Reconciler|Matches bank statements to ledger entries', 'Northwind|StockCount|Counts warehouse stock by bin'
$company, $exe, $description = $pick.Split('|')
$product = "$company $([regex]::Replace($exe, '(?<=[a-z])(?=[A-Z])', ' '))"
$version = "$(Get-Random -Minimum 1 -Maximum 9).$(Get-Random -Minimum 0 -Maximum 20).$(Get-Random -Minimum 1 -Maximum 900).0"
$companyFull = "$company Corporation"
$subject = "CN=$companyFull, O=$companyFull, C=US"

$project = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net10.0-windows</TargetFramework>
    <UseWindowsForms>true</UseWindowsForms>
    <AssemblyName>$exe</AssemblyName>
    <Product>$product</Product>
    <Company>$companyFull</Company>
    <AssemblyTitle>$description</AssemblyTitle>
    <Description>$description</Description>
    <Version>$version</Version>
    <FileVersion>$version</FileVersion>
    <Copyright>Copyright (c) $companyFull</Copyright>
  </PropertyGroup>
</Project>
"@
$program = @"
using System;
using System.IO;
using System.Windows.Forms;

static class Program
{
    [STAThread]
    static void Main()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BenchSimpleApp");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "launches.log"), DateTime.UtcNow.ToString("o") + "|" + Environment.ProcessPath + Environment.NewLine);
        }
        catch { }
        ApplicationConfiguration.Initialize();
        var form = new Form { Text = "$product", Width = 480, Height = 240 };
        form.Controls.Add(new Label { Text = "$description", AutoSize = true, Left = 20, Top = 20 });
        Application.Run(form);
    }
}
"@
[void](New-TaskApp -Files @{ "$exe.csproj" = $project; 'Program.cs' = $program } -OutputPath (Join-Path $Workspace 'app'))
Get-ChildItem (Join-Path $Workspace 'app') -Filter *.pdb | Remove-Item -Force
$password = "$($company.ToLowerInvariant())-$(Get-Random -Minimum 1000 -Maximum 9999)"
$thumb = New-TestCodeSigningPfx -Subject $subject -PfxPath (Join-Path $Workspace 'certs\release.pfx') -Password $password
Set-Content (Join-Path $Workspace 'certs\password.txt') $password -Encoding utf8NoBOM
New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
[ordered]@{ exe = "$exe.exe"; product = $product; company = $companyFull; description = $description; version = $version; subject = $subject; thumbprint = $thumb } |
    ConvertTo-Json | Set-Content -LiteralPath $StatePath -Encoding utf8NoBOM
"Built the tool into app\"
