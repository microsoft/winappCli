// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Cryptography;
using WinApp.Cli.ExecutionTargets.Abstractions;
using WinApp.Cli.ExecutionTargets.Orchestration;
using WinApp.Cli.Helpers;
using WinApp.Cli.Services.InteractiveDesktop;

namespace WinApp.Cli.ExecutionTargets.HyperV;

/// <summary>Host-side DPAPI key store keyed by canonical Hyper-V VM GUID.</summary>
internal interface IHyperVPairingStore
{
    byte[]? ReadKey(ExecutionTargetRef canonicalTarget);
    void SaveKey(ExecutionTargetRef canonicalTarget, byte[] key);
    void Clear(ExecutionTargetRef canonicalTarget);
}

/// <summary>
/// Unified DPAPI-only 32-byte PSK storage used by both the host (<c>hyperv-key.bin</c>) and the
/// guest (<c>C:\WinApp\hyperv-agent\key.bin</c>). Fails loudly if an existing file cannot be decrypted.
/// </summary>
internal static class HyperVDpapiKeyFile
{
    private const uint CryptProtectUiForbidden = 0x1;

    public static string FormatKey(ReadOnlySpan<byte> key) => Convert.ToBase64String(key);

    public static bool TryParseKey(string? input, out byte[] key)
    {
        key = [];
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var trimmed = input.Trim().TrimStart('\uFEFF').Trim();
        try
        {
            var decoded = Convert.FromBase64String(trimmed);
            if (decoded.Length == GuestProtocol.PreSharedKeySize)
            {
                key = decoded;
                return true;
            }
        }
        catch (FormatException)
        {
            // Fall through to hex check.
        }

        // Also accept 64-char hex (with optional hyphens/spaces).
        Span<char> hex = stackalloc char[GuestProtocol.PreSharedKeySize * 2];
        var count = 0;
        foreach (var ch in trimmed)
        {
            if (ch is '-' or ' ' or '\t')
            {
                continue;
            }
            if (count >= hex.Length || !Uri.IsHexDigit(ch))
            {
                return false;
            }
            hex[count++] = ch;
        }

        if (count != hex.Length)
        {
            return false;
        }

        key = Convert.FromHexString(hex);
        return key.Length == GuestProtocol.PreSharedKeySize;
    }

    /// <summary>Deterministic 16-hex identifier derived from the PSK so both peers agree on <c>TargetId</c>.</summary>
    public static string ComputeKeyId(ReadOnlySpan<byte> key) =>
        Convert.ToHexStringLower(SHA256.HashData(key).AsSpan(0, 8));

    public static byte[]? ReadIfPresent(string filePath, string resetAction)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var ciphertext = File.ReadAllBytes(filePath);
            var key = Unprotect(ciphertext);
            if (key.Length != GuestProtocol.PreSharedKeySize)
            {
                throw new InvalidDataException($"Expected {GuestProtocol.PreSharedKeySize}-byte key, got {key.Length}.");
            }
            return key;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            throw ExecutionTargetException.Create(
                HyperVErrorCodes.AuthFailed,
                $"The stored Hyper-V pairing key at '{filePath}' is corrupt or cannot be decrypted for this user.",
                userAction: resetAction,
                innerException: ex);
        }
    }

    public static void Save(string filePath, ReadOnlySpan<byte> key, bool ownerOnlyDirectory = false)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath))!;
        if (ownerOnlyDirectory)
        {
            EnsureOwnerOnlyDirectory(directory);
        }
        else
        {
            Directory.CreateDirectory(directory);
        }

        var ciphertext = Protect(key);
        var temp = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, ciphertext);
            File.Move(temp, filePath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (Exception cleanupEx)
            {
                System.Diagnostics.Trace.WriteLine(
                    $"Failed to remove temporary pairing file '{temp}': {cleanupEx.Message}");
            }
            throw;
        }
    }

    public static void Delete(string filePath)
    {
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }
    }

    private static void EnsureOwnerOnlyDirectory(string path)
    {
        var dir = new DirectoryInfo(path);
        if (!dir.Exists)
        {
            if (dir.Parent is { } parent && !parent.Exists)
            {
                parent.Create();
            }

            dir.Create(InteractiveDesktopPaths.BuildCurrentUserOnlySecurity());
            return;
        }

        try
        {
            dir.SetAccessControl(InteractiveDesktopPaths.BuildCurrentUserOnlySecurity());
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            // Keep existing ACL if already constrained.
        }
    }

    internal static unsafe byte[] Protect(ReadOnlySpan<byte> plaintext)
    {
        fixed (byte* pPlain = plaintext)
        {
            var dataIn = new CRYPT_INTEGER_BLOB { cbData = (uint)plaintext.Length, pbData = pPlain };
            CRYPT_INTEGER_BLOB dataOut = default;

            if (!PInvoke.CryptProtectData(&dataIn, default, null, null, null, CryptProtectUiForbidden, &dataOut))
            {
                throw new InvalidOperationException($"CryptProtectData failed (error {Marshal.GetLastWin32Error()}).");
            }

            try
            {
                var result = new byte[dataOut.cbData];
                new ReadOnlySpan<byte>(dataOut.pbData, (int)dataOut.cbData).CopyTo(result);
                return result;
            }
            finally
            {
                PInvoke.LocalFree(new HLOCAL((nint)dataOut.pbData));
            }
        }
    }

    internal static unsafe byte[] Unprotect(ReadOnlySpan<byte> ciphertext)
    {
        fixed (byte* pCipher = ciphertext)
        {
            var dataIn = new CRYPT_INTEGER_BLOB { cbData = (uint)ciphertext.Length, pbData = pCipher };
            CRYPT_INTEGER_BLOB dataOut = default;

            if (!PInvoke.CryptUnprotectData(&dataIn, null, null, null, null, CryptProtectUiForbidden, &dataOut))
            {
                throw new InvalidOperationException($"CryptUnprotectData failed (error {Marshal.GetLastWin32Error()}).");
            }

            try
            {
                var result = new byte[dataOut.cbData];
                new ReadOnlySpan<byte>(dataOut.pbData, (int)dataOut.cbData).CopyTo(result);
                return result;
            }
            finally
            {
                PInvoke.LocalFree(new HLOCAL((nint)dataOut.pbData));
            }
        }
    }
}

internal sealed class HyperVPairingStore(ITargetStateDirectoryProvider directoryProvider) : IHyperVPairingStore
{
    internal const string FileName = "hyperv-key.bin";

    public byte[]? ReadKey(ExecutionTargetRef canonicalTarget)
    {
        ArgumentNullException.ThrowIfNull(canonicalTarget);
        return HyperVDpapiKeyFile.ReadIfPresent(
            GetFilePath(canonicalTarget, create: false),
            $"Re-pair with 'winapp target pair {canonicalTarget.Selector}'.");
    }

    public void SaveKey(ExecutionTargetRef canonicalTarget, byte[] key)
    {
        ArgumentNullException.ThrowIfNull(canonicalTarget);
        HyperVDpapiKeyFile.Save(GetFilePath(canonicalTarget, create: true), key, ownerOnlyDirectory: false);
    }

    public void Clear(ExecutionTargetRef canonicalTarget)
    {
        ArgumentNullException.ThrowIfNull(canonicalTarget);
        HyperVDpapiKeyFile.Delete(GetFilePath(canonicalTarget, create: false));
    }

    private string GetFilePath(ExecutionTargetRef canonicalTarget, bool create) =>
        TargetPathSafety.CombineInsideRoot(
            directoryProvider.GetTargetRoot(canonicalTarget, create).FullName,
            FileName);
}
