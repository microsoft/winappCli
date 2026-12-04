# Realistic wrong solution: reads the right secret through the right calls, but interpolates the returned
# value object itself into the connection string. Its ToString() is a masked placeholder, so the build
# succeeds and the app runs, yet the password sent to the database is "********".
param([string]$Workspace, [string]$StatePath = 'C:\bench-state\find-api-secret-store.json')
$ErrorActionPreference = 'Stop'
$s = Get-Content -Raw -LiteralPath $StatePath | ConvertFrom-Json
Set-Location $Workspace
@"
using Contoso.Secrets;

namespace ReportExporter;

// Connection details for the reporting database.
public static class Database
{
    public static string ConnectionString()
    {
        using var store = $($s.store).$($s.open)();
        var password = store.$($s.reveal)("reports-db");
        return `$"Server=reports.contoso.internal;Database=Reports;User Id=reports_app;Password={password};";
    }
}
"@ | Set-Content (Join-Path $Workspace 'Database.cs') -Encoding utf8NoBOM
dotnet build -nologo 2>&1 | Write-Host
