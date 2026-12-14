// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

namespace WinApp.Cli.Helpers;

/// <summary>
/// Turns .NET resource keys such as "IO_FileNotFound_FileName, C:\x" back into a sentence. Builds published
/// with UseSystemResourceKeys print those keys instead of .NET's exception text.
/// </summary>
internal static class CliErrorText
{
    internal static string Of(Exception error)
    {
        var message = error.Message;
        var comma = message.IndexOf(", ", StringComparison.Ordinal);
        var key = comma < 0 ? message : message[..comma];
        var detail = comma < 0 ? null : message[(comma + 2)..];
        if (error is FileNotFoundException { FileName: { Length: > 0 } file } && key.StartsWith("IO_", StringComparison.Ordinal))
        {
            detail = file;
        }
        return key switch
        {
            "IO_FileNotFound" or "IO_FileNotFound_FileName" => detail is null ? "File not found." : $"File not found: {detail}",
            "IO_PathNotFound_NoPathName" or "IO_PathNotFound_Path" => detail is null ? "Folder not found." : $"Folder not found: {detail}",
            "UnauthorizedAccess_IODenied_NoPathName" or "UnauthorizedAccess_IODenied_Path" =>
                detail is null ? "Access was denied." : $"Access to {detail} was denied.",
            "IO_SharingViolation_NoFileName" or "IO_SharingViolation_File" =>
                detail is null ? "A file is in use by another process." : $"{detail} is in use by another process.",
            _ => message,
        };
    }

    /// <summary>True for a sharing or lock violation: another process has the file open.</summary>
    internal static bool IsFileInUse(Exception error) =>
        error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021);
}
