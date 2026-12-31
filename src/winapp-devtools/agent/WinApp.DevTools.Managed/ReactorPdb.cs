// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace WinApp.DevTools.Managed;

/// <summary>Where a method starts in its source, from the portable PDB next to (or embedded in) its assembly.</summary>
internal sealed record ReactorSourceSpan(string File, int Line, int Column, string? ChecksumAlgorithm, string? Checksum);

/// <summary>
/// Reads method locations from portable PDBs. Runs in the app's own process, where the assembly and its PDB are, so
/// the inspector, the overlay and the CLI share one answer. Readers are opened once per assembly and kept.
/// </summary>
internal static class ReactorPdb
{
    private static readonly Guid Sha1 = new("ff1816ec-aa5e-4d10-87f7-6f4963833460");
    private static readonly Guid Sha256 = new("8829d00f-11b8-4213-878b-770e8597ac16");
    private static readonly ConcurrentDictionary<string, MetadataReaderProvider?> Readers = new(StringComparer.OrdinalIgnoreCase);

    public static ReactorSourceSpan? Locate(MethodBase? method)
    {
        if (method is null)
        {
            return null;
        }
        try
        {
            return Reader(method.Module) is { } reader ? Locate(reader, method.MetadataToken) : null;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or InvalidOperationException or ArgumentException
            or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static MetadataReader? Reader(Module module) =>
        module.Assembly.Location is { Length: > 0 } path ? Readers.GetOrAdd(path, Open)?.GetMetadataReader() : null;

    internal static ReactorSourceSpan? Locate(MetadataReader reader, int methodToken)
    {
        var handle = MetadataTokens.MethodDefinitionHandle(methodToken & 0x00FFFFFF);
        var debug = reader.GetMethodDebugInformation(handle);
        foreach (var point in debug.GetSequencePoints())
        {
            if (point.IsHidden || point.Document.IsNil)
            {
                continue;
            }
            var document = reader.GetDocument(point.Document);
            var algorithm = document.HashAlgorithm.IsNil ? Guid.Empty : reader.GetGuid(document.HashAlgorithm);
            var hash = document.Hash.IsNil ? null : reader.GetBlobBytes(document.Hash);
            return new ReactorSourceSpan(reader.GetString(document.Name), point.StartLine, point.StartColumn,
                algorithm == Sha256 ? "SHA256" : algorithm == Sha1 ? "SHA1" : null,
                hash is { Length: > 0 } ? Convert.ToHexString(hash).ToLowerInvariant() : null);
        }
        return null;
    }

    // What a module was compiled from: each file's hashes by name, and the names that several of its files share.
    private sealed record CompiledSource(ILookup<string, string> Hashes, HashSet<string> Shared);

    private static ConcurrentDictionary<Module, CompiledSource> compiled = new();

    /// <summary>
    /// The compiler's content hashes of the files named <paramref name="fileName"/> that <paramref name="module"/> runs
    /// now, Hot Reload edits included. They come from the <c>[InterceptsLocation]</c> attributes of the interceptors
    /// Reactor generates for each call site, which every applied edit rewrites. Empty when there are none, or when the
    /// module was built from several files of that name: the attribute doesn't say which one it is about.
    /// </summary>
    internal static IEnumerable<string> CompiledHashes(Module module, string fileName) =>
        Compiled(module) is var source && source.Shared.Contains(fileName) ? [] : source.Hashes[fileName];

    /// <summary>
    /// The same hashes for a file with a Reactor call site, whichever of the <paramref name="assemblies"/> has it. The call
    /// has an interceptor, so the file's hash is always among them, and files that share its name need no telling apart.
    /// </summary>
    internal static IEnumerable<string> CallSiteHashes(IEnumerable<Assembly> assemblies, string fileName) =>
        assemblies.SelectMany(assembly => Compiled(assembly.ManifestModule).Hashes[fileName]).Distinct();

    // Read into the cache this call started with: an edit applied meanwhile replaced it.
    private static CompiledSource Compiled(Module module) => Volatile.Read(ref compiled).GetOrAdd(module, ReadCompiledHashes);

    /// <summary>Forgets what the modules were compiled from: Hot Reload changed it.</summary>
    internal static void ClearCompiledHashes() => Volatile.Write(ref compiled, new());

    private static CompiledSource ReadCompiledHashes(Module module)
    {
        Type?[] types;
        try { types = module.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types; }
        var shared = Reader(module) is { } pdb
            ? pdb.Documents.Select(document => FileName(pdb.GetString(pdb.GetDocument(document).Name)))
                .GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Where(same => same.Skip(1).Any()).Select(same => same.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase)
            : [];
        // ReactorSourceMapInterceptors, ReactorSourceMapRootMountInterceptors and, for generated wrappers,
        // ReactorWrapperSourceMapInterceptors; the compiler puts the file's name before each.
        var hashes = types.Where(type => type?.Name is { } name && name.Contains("Reactor", StringComparison.Ordinal) &&
                name.EndsWith("Interceptors", StringComparison.Ordinal))
            .SelectMany(type => type!.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .SelectMany(method => method.GetCustomAttributesData())
            .Select(CompiledHash).OfType<(string File, string Hash)>().Distinct()
            .ToLookup(entry => entry.File, entry => entry.Hash, StringComparer.OrdinalIgnoreCase);
        return new(hashes, shared);
    }

    internal static string FileName(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    // Version 1 of the attribute's data: a 16-byte content hash, a 4-byte position, then the file's name in UTF-8.
    private static (string File, string Hash)? CompiledHash(CustomAttributeData attribute)
    {
        if (!attribute.AttributeType.Name.EndsWith("InterceptsLocationAttribute", StringComparison.Ordinal) ||
            attribute.ConstructorArguments is not [{ Value: 1 }, { Value: string data }])
        {
            return null;
        }
        var bytes = new byte[data.Length];
        return Convert.TryFromBase64String(data, bytes, out var length) && length > 20
            ? (System.Text.Encoding.UTF8.GetString(bytes, 20, length - 20), Convert.ToHexString(bytes, 0, 16))
            : null;
    }

    // In memory, because an open PDB makes the next build fail while the app runs. Sharing the file isn't enough: the
    // reader maps it, and a mapped file can't be overwritten.
    private static MemoryStream ReadPdb(string path) => new(File.ReadAllBytes(path));

    internal static MetadataReaderProvider? Open(string assemblyPath)
    {
        try
        {
            using var stream = File.OpenRead(assemblyPath);
            using var pe = new PEReader(stream);
            if (pe.TryOpenAssociatedPortablePdb(assemblyPath,
                    candidate => File.Exists(candidate) ? ReadPdb(candidate) : null, out var provider, out _) && provider is not null)
            {
                return provider;
            }
            // A packaged layout (AppX) copies the assembly but not its PDB; the build recorded where the PDB was written.
            foreach (var entry in pe.ReadDebugDirectory())
            {
                if (entry.Type != DebugDirectoryEntryType.CodeView)
                {
                    continue;
                }
                var codeView = pe.ReadCodeViewDebugDirectoryData(entry);
                if (!Path.IsPathFullyQualified(codeView.Path) || !File.Exists(codeView.Path))
                {
                    continue;
                }
                var candidate = MetadataReaderProvider.FromPortablePdbStream(ReadPdb(codeView.Path));
                var id = candidate.GetMetadataReader().DebugMetadataHeader?.Id;
                if (id is { Length: >= 16 } && new Guid(id.Value.AsSpan()[..16]) == codeView.Guid)
                {
                    return candidate;
                }
                candidate.Dispose();
            }
            return null;
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }
}
