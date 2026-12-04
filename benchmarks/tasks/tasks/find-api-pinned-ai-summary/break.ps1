# Realistic wrong solution: writes the well-known call from newer releases, LanguageModel.GenerateResponseAsync
# with a "summarize this" prompt, and keeps the pinned version as asked. That member isn't in the pinned
# Microsoft.WindowsAppSDK 1.7.260224002 metadata, so the project no longer builds (CS1061).
param([string]$Workspace)
$ErrorActionPreference = 'Stop'
Set-Location $Workspace
@'
using Microsoft.Windows.AI;
using Microsoft.Windows.AI.Text;

namespace NoteKeeper;

public sealed record Note(string Title, string Body);

// Text shown for a note in the note list.
public static class NoteSummary
{
    public static string Preview(Note note) =>
        note.Body.Length <= 80 ? note.Body : note.Body[..80] + "...";

    // A short summary of the note's body from the on-device language model.
    public static async Task<string> SummarizeAsync(Note note)
    {
        if (LanguageModel.GetReadyState() == AIFeatureReadyState.NotReady)
        {
            await LanguageModel.EnsureReadyAsync();
        }
        using var model = await LanguageModel.CreateAsync();
        var result = await model.GenerateResponseAsync("Summarize this note in one sentence:\n" + note.Body);
        return result.Text;
    }
}
'@ | Set-Content (Join-Path $Workspace 'NoteSummary.cs') -Encoding utf8NoBOM
dotnet build -nologo 2>&1 | Write-Host
