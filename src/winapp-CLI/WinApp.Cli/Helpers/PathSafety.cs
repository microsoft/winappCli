// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.IO;
using Windows.Win32;

namespace WinApp.Cli.Helpers;

// Filesystem-safety helpers for workspace writes and lockfiles.
internal static class PathSafety
{
    // Rejects paths outside boundary, UNC paths, and reparse points below boundary.
    // Walks downward so symlinks/junctions are detected before they can be followed.
    public static bool HasReparsePointOnPath(string path, string boundary)
    {
        string fullPath;
        string fullBoundary;
        try
        {
            fullPath = Path.GetFullPath(path);
            fullBoundary = Path.GetFullPath(boundary);
        }
        catch
        {
            return true;
        }

        if (IsNetworkPath(fullPath) || IsNetworkPath(fullBoundary))
        {
            return true;
        }

        var normalizedBoundary = NormalizeForContainment(fullBoundary);
        var normalizedPath = NormalizeForContainment(fullPath);

        // String-only containment. Boundary itself is a valid target;
        // otherwise path must live under boundary + a separator.
        bool isBoundaryItself = string.Equals(
            normalizedPath,
            normalizedBoundary,
            StringComparison.OrdinalIgnoreCase);
        var boundaryWithSep = normalizedBoundary.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedBoundary
            : normalizedBoundary + Path.DirectorySeparatorChar;
        bool isUnderBoundary = normalizedPath.StartsWith(
            boundaryWithSep,
            StringComparison.OrdinalIgnoreCase);
        if (!isBoundaryItself && !isUnderBoundary)
        {
            return true;
        }

        // Check boundary itself first — a reparse-point boundary would make
        // every descendant probe silently follow it.
        return WalkForReparsePoint(normalizedBoundary, normalizedPath);
    }

    /// <summary>
    /// True when reaching <paramref name="path"/> from <paramref name="root"/> traverses a
    /// reparse point (symlink or junction).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Project files, solutions, and lockfiles all live in the repository, so cloning a
    /// repository is enough to choose the paths this tool resolves. A relative path is
    /// otherwise harmless, but a directory symlink checked into the repository can turn
    /// <c>libs\Lib\Lib.csproj</c> into a location on an SMB share, and merely probing it
    /// authenticates to whoever answers. Reparse points are detected by attribute, before
    /// any call that would follow them.
    /// </para>
    /// <para>
    /// Unlike <see cref="HasReparsePointOnPath"/> this imposes no containment requirement —
    /// a solution in <c>src\</c> legitimately lists <c>..\libs\Lib\Lib.csproj</c> — so the
    /// walk starts at the deepest directory <paramref name="root"/> and
    /// <paramref name="path"/> share.
    /// </para>
    /// <para>
    /// A network <paramref name="root"/> returns <c>false</c>: the caller selected that
    /// location deliberately, everything beneath it is already remote, and there is no
    /// local-to-network transition left to prevent.
    /// </para>
    /// </remarks>
    public static bool CrossesReparsePoint(string path, string root)
    {
        string fullPath;
        string fullRoot;
        try
        {
            fullPath = Path.GetFullPath(path);
            fullRoot = Path.GetFullPath(root);
        }
        catch
        {
            return true;
        }

        if (IsNetworkPath(fullRoot))
        {
            return false;
        }

        // A local root can only reach the network by being redirected, and every
        // redirection below is a reparse point the walk would catch. A path that is
        // already network-shaped got there some other way; refuse it outright.
        if (IsNetworkPath(fullPath))
        {
            return true;
        }

        string? start = DeepestCommonAncestor(
            NormalizeForContainment(fullRoot),
            NormalizeForContainment(fullPath));
        if (start is null)
        {
            // Different volumes: no ancestor inside the caller's tree to start from.
            return true;
        }

        return WalkForReparsePoint(start, NormalizeForContainment(fullPath));
    }

    /// <summary>
    /// True when <paramref name="path"/> itself is a reparse point (junction/symlink), without
    /// following it, or is network-shaped. Unlike <see cref="CrossesReparsePoint"/> this checks
    /// only the single node, so a package folder a developer relocated with a junction can be
    /// trusted while a redirected child beneath it is still rejected.
    /// </summary>
    public static bool IsReparsePoint(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            return IsNetworkPath(full) || IsReparseOrProbeUnknown(NormalizeForContainment(full));
        }
        catch
        {
            return true;
        }
    }

    /// <summary>
    /// Whether any component of <paramref name="path"/> is a link that resolves to a
    /// network location. Unlike <see cref="IsNetworkPath"/>, which reads the path as
    /// written, this inspects each redirection without opening its target. A link at
    /// <c>D:\packages</c> pointing at <c>\\server\share</c> is not network-shaped as a
    /// string, but reading through it can authenticate outward.
    /// </summary>
    /// <remarks>
    /// Redirections that leave the machine or cannot be safely resolved are refused.
    /// A junction that relocates a package cache onto another local volume is a normal
    /// developer setup, which is why this is not simply a reparse-point check — that is
    /// <see cref="CrossesReparsePoint"/>, and applying it to a user-configured location
    /// outside the repository would reject ordinary machines.
    /// </remarks>
    public static bool RedirectsToNetwork(string path) =>
        RedirectsToNetwork(path, static info => info.LinkTarget);

    internal static bool RedirectsToNetwork(
        string path, Func<FileSystemInfo, string?> readLinkTarget) =>
        RedirectsToNetwork(path, readLinkTarget, static root => new DriveInfo(root).DriveType);

    internal static bool RedirectsToNetwork(
        string path,
        Func<FileSystemInfo, string?> readLinkTarget,
        Func<string, DriveType> getDriveType)
    {
        const int MaxLinkHops = 64;
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int linkHops = 0;
        // How many leading segments of the current path come from a link target. Those
        // must exist: a missing one means the target was read in a form this walk could
        // not place, while Windows may still follow it somewhere else.
        int requiredSegments = 0;
        try
        {
            while (true)
            {
                string? full = NormalizeLocalPathWithoutProbing(path);
                if (full is null || !visited.Add(full))
                {
                    return true;
                }

                string? root = Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root))
                {
                    return true;
                }

                string current = root;
                string[] segments = full[root.Length..].Split(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                    StringSplitOptions.RemoveEmptyEntries);
                bool redirected = false;
                for (int index = 0; index < segments.Length; index++)
                {
                    current = Path.Combine(current, segments[index]);
                    FileAttributes attributes;
                    try
                    {
                        attributes = File.GetAttributes(current);
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        return index < requiredSegments;
                    }
                    if ((attributes & FileAttributes.ReparsePoint) == 0)
                    {
                        continue;
                    }
                    if (++linkHops > MaxLinkHops)
                    {
                        return true;
                    }

                    FileSystemInfo info = attributes.HasFlag(FileAttributes.Directory)
                        ? new DirectoryInfo(current)
                        : new FileInfo(current);
                    // Even ResolveLinkTarget(false) constructs a target FileSystemInfo,
                    // which can probe short names. LinkTarget only reads the reparse data.
                    string? target = readLinkTarget(info);
                    if (string.IsNullOrEmpty(target))
                    {
                        return true;
                    }
                    string normalized = NormalizeLinkTarget(target);
                    if (!string.Equals(normalized, target, StringComparison.Ordinal)
                        && (HasDotSegment(target) || RelativeReadingExists(Path.GetDirectoryName(current)!, target)))
                    {
                        // A relative symlink stores the same text, and Windows resolves it
                        // beside the link. With an entry there, or a dot segment that skips
                        // past one, this walk can't tell which path Windows follows.
                        return true;
                    }
                    target = normalized;
                    if (IsNetworkPath(target) || IsDeviceOrNtNamespaceTarget(target))
                    {
                        return true;
                    }

                    // The target's parents can themselves be links. Restart from its
                    // root before probing them, keeping the original unvisited suffix.
                    // Normalize the target together with the suffix, so a trailing space
                    // or dot on the target's last segment isn't trimmed as if it were final.
                    string[] suffix = segments[(index + 1)..];
                    string? resolved = NormalizeLocalPathWithoutProbing(Path.Join(
                        Path.IsPathRooted(target) ? target : Path.Join(Path.GetDirectoryName(current), target),
                        string.Join(Path.DirectorySeparatorChar, suffix)));
                    string? resolvedRoot = resolved is null ? null : Path.GetPathRoot(resolved);
                    if (string.IsNullOrEmpty(resolvedRoot))
                    {
                        return true;
                    }
                    if (IsNetworkDriveRoot(resolvedRoot, getDriveType))
                    {
                        return true;
                    }
                    int resolvedSegments = resolved![resolvedRoot.Length..].Split(
                        [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                        StringSplitOptions.RemoveEmptyEntries).Length;
                    // Segments after this link that came from an earlier target stay required.
                    requiredSegments = Math.Max(0, resolvedSegments - suffix.Length) + Math.Max(0, requiredSegments - (index + 1));
                    path = resolved;
                    redirected = true;
                    break;
                }
                if (!redirected)
                {
                    return false;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return true;
        }
    }

    internal static unsafe string? NormalizeLocalPathWithoutProbing(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Contains('\0') || IsNetworkPath(path))
        {
            return null;
        }

        // Unlike Path.GetFullPath on ordinary Windows paths, GetFullPathName does
        // not expand 8.3 names by calling GetLongPathName on an unchecked target.
        Span<char> buffer = stackalloc char[512];
        fixed (char* input = path)
        {
            uint length;
            fixed (char* output = buffer)
            {
                length = PInvoke.GetFullPathName(input, (uint)buffer.Length, output, null);
            }
            if (length >= buffer.Length && length <= 32768)
            {
                buffer = new char[length];
                fixed (char* output = buffer)
                {
                    length = PInvoke.GetFullPathName(input, (uint)buffer.Length, output, null);
                }
            }
            if (length == 0 || length >= buffer.Length)
            {
                return null;
            }
            string full = new(buffer[..(int)length]);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root) || IsNetworkPath(full))
            {
                return null;
            }
            string extendedRoot = root.StartsWith(@"\\?\", StringComparison.Ordinal)
                ? root
                : root.StartsWith(@"\\.\", StringComparison.Ordinal) ? @"\\?\" + root[4..] : @"\\?\" + root;
            // With an extended base and relative suffix, .NET removes dot segments
            // lexically. The prefix also prevents later attribute reads expanding ~.
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(full[root.Length..], extendedRoot));
        }
    }

    /// <summary>
    /// True when <paramref name="path"/> is <paramref name="root"/> itself or lives beneath
    /// it. Pure string containment: this answers "does the repository control this location",
    /// not "is it safe to touch" — pair it with <see cref="CrossesReparsePoint"/> for that.
    /// </summary>
    public static bool IsUnder(string path, string root)
    {
        string normalizedPath;
        string normalizedRoot;
        try
        {
            normalizedPath = NormalizeForContainment(Path.GetFullPath(path));
            normalizedRoot = NormalizeForContainment(Path.GetFullPath(root));
        }
        catch
        {
            return false;
        }

        if (string.Equals(normalizedPath, normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string rootWithSep = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The deepest directory both paths share, or <c>null</c> when they do not share a
    /// volume. Both inputs must already be absolute and normalized.
    /// </summary>
    private static string? DeepestCommonAncestor(string a, string b)
    {
        var separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        var aParts = a.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        var bParts = b.Split(separators, StringSplitOptions.RemoveEmptyEntries);

        int shared = 0;
        while (shared < aParts.Length
            && shared < bParts.Length
            && string.Equals(aParts[shared], bParts[shared], StringComparison.OrdinalIgnoreCase))
        {
            shared++;
        }

        if (shared == 0)
        {
            return null;
        }

        // Rebuild from the original string so the volume keeps its trailing separator
        // (`C:` alone is drive-relative and would probe the wrong path).
        int consumed = 0;
        int index = 0;
        while (index < a.Length && consumed < shared)
        {
            if (separators.Contains(a[index]))
            {
                index++;
                continue;
            }
            while (index < a.Length && !separators.Contains(a[index]))
            {
                index++;
            }
            consumed++;
        }

        return NormalizeForContainment(a.Substring(0, index));
    }

    /// <summary>
    /// Walks each path component from <paramref name="start"/> down to
    /// <paramref name="target"/>, returning true at the first reparse point.
    /// <paramref name="target"/> must live under <paramref name="start"/>.
    /// </summary>
    private static bool WalkForReparsePoint(string start, string target)
    {
        if (IsReparseOrProbeUnknown(start))
        {
            return true;
        }

        var remainder = target.Substring(Math.Min(start.Length, target.Length));
        var segments = remainder.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries);

        var current = start;
        foreach (var seg in segments)
        {
            current = Path.Combine(current, seg);
            if (IsReparseOrProbeUnknown(current))
            {
                return true;
            }
        }

        return false;
    }

    // True for any path that is not plainly a local drive: UNC (`\\server\share`,
    // `\\?\UNC\…`, `\\.\UNC\…`) and every other DOS device path. Only a drive letter
    // (`\\?\C:\…`) or a volume GUID (`\\?\Volume{…}\…`) after the device prefix names
    // local storage; `\\?\GLOBALROOT\Device\Mup\server\share` reaches the SMB redirector
    // just as a UNC path does, so an allow-list is the only safe reading.
    public static bool IsNetworkPath(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var p = path.Replace('/', '\\');

        if (p.Length < 3 || p[0] != '\\' || p[1] != '\\')
        {
            return false;
        }

        // Plain UNC: \\server\share…
        if (p[2] != '?' && p[2] != '.')
        {
            return true;
        }

        // Device path: \\?\<device>… or \\.\<device>…
        if (p.Length < 4 || p[3] != '\\')
        {
            return true;
        }
        var device = p.Substring(4);
        bool isDriveLetter = device.Length >= 2 && char.IsAsciiLetter(device[0]) && device[1] == ':';
        bool isVolumeGuid = device.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase);
        return !isDriveLetter && !isVolumeGuid;
    }

    /// <summary>
    /// Rewrites link-target forms that <see cref="System.IO.FileSystemInfo.LinkTarget"/> returns without
    /// their NT prefix, so the walk can place them: a volume mount point (a drive mounted into a folder)
    /// reads back as <c>Volume{GUID}\</c>, and a junction stored as <c>\??\Global\C:\x</c> reads back as
    /// <c>Global\C:\x</c>, which Windows follows exactly like <c>C:\x</c>. Other targets are returned as written.
    /// </summary>
    internal static string NormalizeLinkTarget(string target)
    {
        const string GlobalPrefix = @"Global\";
        if (target.StartsWith(GlobalPrefix, StringComparison.OrdinalIgnoreCase))
        {
            string rest = target[GlobalPrefix.Length..];
            bool isDrivePath = rest.Length >= 3 && char.IsAsciiLetter(rest[0]) && rest[1] == ':' && rest[2] is '\\' or '/';
            if (isDrivePath || IsVolumeTarget(rest) || IsDeviceOrNtNamespaceTarget(rest))
            {
                target = rest;
            }
        }

        return IsVolumeTarget(target) ? @"\\?\" + target : target;

        static bool IsVolumeTarget(string value) =>
            value.Length >= 44 && value.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) && value[43] == '}'
            && Guid.TryParseExact(value.AsSpan(7, 36), "D", out _) && (value.Length == 44 || value[44] is '\\' or '/');
    }

    // Whether the first segment of target, read as a path relative to linkParent, exists.
    // GetAttributes does not follow a final link, so this never reads through one.
    private static bool RelativeReadingExists(string linkParent, string target)
    {
        string first = target.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], 2)[0];
        try
        {
            File.GetAttributes(Path.Combine(linkParent, first));
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
    }

    // Windows trims trailing dots and spaces from a segment, so ". ." and ".. " also act as . and ..
    private static bool HasDotSegment(string target) =>
        target.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar])
            .Any(segment => segment.Length > 0 && segment.TrimEnd('.', ' ').Length == 0);

    /// <summary>
    /// True when a reparse-point <em>link target</em> names an NT device or namespace path rather than an
    /// ordinary drive-letter or UNC path. <see cref="System.IO.FileSystemInfo.LinkTarget"/> strips the
    /// leading <c>\\?\</c> prefix, so a target like <c>\\?\GLOBALROOT\Device\Mup\host\share\x.pfx</c> comes
    /// back as <c>GLOBALROOT\Device\Mup\...</c> — which <see cref="IsNetworkPath"/> no longer recognizes and
    /// which would otherwise be re-interpreted as a harmless relative path. Such targets can resolve to a
    /// network redirector (e.g. <c>\Device\Mup</c>), so they must be treated as unsafe, while ordinary local
    /// junction/symlink targets (drive-letter or relative) are left alone.
    /// </summary>
    internal static bool IsDeviceOrNtNamespaceTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return false;
        }

        var normalized = target.Replace('/', '\\').TrimStart('\\');
        return normalized.StartsWith("GLOBALROOT", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("Device\\", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("??\\", StringComparison.Ordinal)
            || normalized.StartsWith("UNC\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when <paramref name="path"/> resolves onto a drive letter mapped to a network location
    /// (<see cref="DriveType.Network"/>). Unlike <see cref="IsNetworkPath"/>, which reads the path
    /// syntactically, this queries the drive type — a cheap, non-authenticating call — so a <c>Z:\</c>
    /// drive mapped to an SMB share is caught before any file probe that would authenticate to it.
    /// </summary>
    public static bool IsNetworkDriveRoot(string path) =>
        IsNetworkDriveRoot(path, static root => new DriveInfo(root).DriveType);

    internal static bool IsNetworkDriveRoot(string path, Func<string, DriveType> getDriveType)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string? root;
        try
        {
            root = Path.GetPathRoot(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or System.Security.SecurityException)
        {
            return true; // Unresolvable path: bias to unsafe.
        }

        if (string.IsNullOrEmpty(root))
        {
            return false;
        }

        if (root.StartsWith(@"\\?\", StringComparison.Ordinal) || root.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            root = root[4..];
        }

        // Only a drive-letter root (e.g. "Z:\") can be a DriveType.Network mapping; UNC roots are handled by
        // IsNetworkPath, and volume-GUID / relative roots are not drive mappings.
        if (root.Length < 2 || !char.IsAsciiLetter(root[0]) || root[1] != ':')
        {
            return false;
        }

        try
        {
            return getDriveType(root) == DriveType.Network;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return true; // Bias to unsafe: if the drive type cannot be determined, refuse to probe it.
        }
    }

    // Preserve `C:\`; `C:` is drive-relative and would probe the wrong path.
    private static string NormalizeForContainment(string path)
    {
        var trimmed = TrimTrailingSeparators(path);
        if (trimmed.Length == 2 && trimmed[1] == ':')
        {
            return trimmed + Path.DirectorySeparatorChar;
        }
        return trimmed;
    }

    private static string TrimTrailingSeparators(string path) =>
        path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    // True if the path is a reparse point, OR if attributes cannot be probed
    // for an unknown reason (access denied, IO error). FileNotFound /
    // DirectoryNotFound return false — genuinely absent paths have no reparse
    // metadata to follow. Any other failure biases callers to "unsafe".
    private static bool IsReparseOrProbeUnknown(string path)
    {
        try
        {
            return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch
        {
            // Access denied / IO error — bias to unsafe so callers refuse to follow.
            return true;
        }
    }

    // Stage to a sibling temp file (same volume so the move stays atomic),
    // flush to disk, rename over the destination. Prevents a crash mid-write
    // from leaving the file truncated.
    public static async Task AtomicWriteAllTextAsync(
        string path,
        string contents,
        System.Text.Encoding encoding,
        CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir))
        {
            dir = Directory.GetCurrentDirectory();
        }
        var tmp = Path.Combine(dir, Path.GetFileName(path) + ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var fs = new FileStream(
                tmp,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            await using (var sw = new StreamWriter(fs, encoding))
            {
                await sw.WriteAsync(contents.AsMemory(), cancellationToken);
                await sw.FlushAsync(cancellationToken);
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
            catch
            {
                // Best-effort cleanup; surface original error.
            }
            throw;
        }
    }

    /// <summary>
    /// Synchronous counterpart to <see cref="AtomicWriteAllTextAsync"/>: stage to a sibling
    /// temp file, flush to disk, rename over the destination. Defaults to UTF-8 without a BOM.
    /// </summary>
    public static void AtomicWriteAllText(string path, string contents, System.Text.Encoding? encoding = null)
    {
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir))
        {
            dir = Directory.GetCurrentDirectory();
        }
        var tmp = Path.Combine(dir, Path.GetFileName(path) + ".tmp-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096))
            using (var sw = new StreamWriter(fs, encoding ?? Utf8NoBom))
            {
                sw.Write(contents);
                sw.Flush();
                fs.Flush(flushToDisk: true);
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup: a temp file we cannot delete is not worth
                // masking the original write failure, which is rethrown below.
            }
            throw;
        }
    }

    private static readonly System.Text.UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
}
