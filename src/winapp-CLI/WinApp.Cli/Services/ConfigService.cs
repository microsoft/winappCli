// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using WinApp.Cli.Models;

namespace WinApp.Cli.Services;

internal sealed class ConfigService : IConfigService
{
    public FileInfo ConfigPath { get; set; }

    public ConfigService(ICurrentDirectoryProvider currentDirectoryProvider)
    {
        var workingDir = currentDirectoryProvider.GetCurrentDirectory();
        ConfigPath = new FileInfo(Path.Combine(workingDir, "winapp.yaml"));
    }

    public bool Exists()
    {
        ConfigPath.Refresh();
        return ConfigPath.Exists;
    }

    public WinappConfig Load()
    {
        if (!Exists())
        {
            return new WinappConfig();
        }

        var text = File.ReadAllText(ConfigPath.FullName);
        return Parse(text);
    }

    public void Save(WinappConfig cfg)
    {
        var yaml = Stringify(cfg);
        File.WriteAllText(ConfigPath.FullName, yaml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        ConfigPath.Refresh();
    }

    // internal for direct unit-test coverage of the scalar sanitization rules.
    internal static WinappConfig Parse(string yaml)
    {
        // Section-scoped: only the `packages:` block contributes pins, so unrelated
        // top-level sections with `name:`/`version:` keys don't get misread. Mirrors
        // the TS parsePackagesFromYaml in jsbindings/yaml-packages-hash.ts.
        var cfg = new WinappConfig();
        using var sr = new StringReader(yaml);
        string? line;
        string? currentName = null;
        string? currentVersion = null;
        bool inPackages = false;
        while ((line = sr.ReadLine()) != null)
        {
            var t = line.Trim();
            if (t.StartsWith('#') || t.Length == 0)
            {
                continue;
            }

            // Track top-level key boundaries (no leading whitespace).
            int indent = 0;
            while (indent < line.Length && line[indent] == ' ')
            {
                indent++;
            }
            if (indent == 0)
            {
                inPackages = IsTopLevelKey(t, "packages:");
                currentName = null;
                currentVersion = null;
                continue;
            }

            if (!inPackages)
            {
                continue;
            }

            if (t.StartsWith("- name:", StringComparison.OrdinalIgnoreCase))
            {
                currentName = SanitizeScalar(t.Substring("- name:".Length));
            }
            else if (t.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
            {
                currentName = SanitizeScalar(t.Substring("name:".Length));
            }
            else if (t.StartsWith("- version:", StringComparison.OrdinalIgnoreCase))
            {
                currentVersion = SanitizeScalar(t.Substring("- version:".Length));
            }
            else if (t.StartsWith("version:", StringComparison.OrdinalIgnoreCase))
            {
                currentVersion = SanitizeScalar(t.Substring("version:".Length));
            }

            // Commit once both name and version are collected (order-independent).
            if (currentName is not null && currentVersion is not null)
            {
                cfg.Packages.Add(new PackagePin { Name = currentName, Version = currentVersion });
                currentName = null;
                currentVersion = null;
            }
        }
        return cfg;
    }

    /// <summary>
    /// Returns where and why the file can't be read as winapp.yaml, or null when it can, including a
    /// valid file that lists no packages. Kept separate from <see cref="Parse"/>, which must stay in
    /// lockstep with the TS reader and deliberately skips lines it doesn't understand.
    /// </summary>
    internal static string? FindFormatError(string yaml)
    {
        using var sr = new StringReader(yaml);
        string? line;
        int lineNumber = 0;
        bool inPackages = false;
        bool sawTopLevelKey = false;
        // Line of the package entry being read, or 0 when no entry is open.
        int entryLine = 0;
        bool entryHasName = false;
        bool entryHasVersion = false;

        string? CloseEntry()
        {
            if (entryLine != 0 && !(entryHasName && entryHasVersion))
            {
                return $"line {entryLine}: the package entry needs both 'name' and 'version'";
            }
            entryLine = 0;
            entryHasName = false;
            entryHasVersion = false;
            return null;
        }

        while ((line = sr.ReadLine()) != null)
        {
            lineNumber++;
            var t = line.Trim();
            if (t.Length == 0 || t.StartsWith('#'))
            {
                continue;
            }

            int indent = 0;
            while (indent < line.Length && (line[indent] == ' ' || line[indent] == '\t'))
            {
                indent++;
            }
            if (line.AsSpan(0, indent).Contains('\t'))
            {
                return $"line {lineNumber}: tabs can't be used for indentation";
            }

            if (indent == 0)
            {
                var entryError = inPackages ? CloseEntry() : null;
                if (entryError != null)
                {
                    return entryError;
                }
                if (t is "---" or "..." || t.StartsWith("--- #", StringComparison.Ordinal) || t.StartsWith("... #", StringComparison.Ordinal))
                {
                    // YAML document start/end markers, which Parse skips.
                    inPackages = false;
                    continue;
                }
                if (inPackages && t.StartsWith('-'))
                {
                    return $"line {lineNumber}: package entries must be indented under 'packages:'";
                }
                if (!IsKeyLine(t))
                {
                    return $"line {lineNumber}: expected a 'key:' line";
                }
                inPackages = IsTopLevelKey(t, "packages:");
                sawTopLevelKey = true;
                if (inPackages)
                {
                    var inlineValue = SanitizeScalar(t["packages:".Length..]);
                    if (inlineValue.Replace(" ", string.Empty) is not ("" or "[]" or "null" or "~"))
                    {
                        return $"line {lineNumber}: 'packages:' must be followed by a list of entries on the next lines";
                    }
                }
                continue;
            }

            if (!sawTopLevelKey)
            {
                // Parse reads only top-level keys, so an indented `packages:` here would be skipped.
                return $"line {lineNumber}: expected a 'key:' line at the start of the line";
            }

            if (!inPackages)
            {
                continue;
            }

            var item = t;
            if (item == "-" || item.StartsWith("- ", StringComparison.Ordinal))
            {
                var entryError = CloseEntry();
                if (entryError != null)
                {
                    return entryError;
                }
                entryLine = lineNumber;
                // Exactly one space after the dash, as Parse reads `- name:`; `-  name:` would be skipped by Parse.
                item = item.Length == 1 ? string.Empty : item[2..];
                if (item.Length == 0 || item.StartsWith('#'))
                {
                    continue;
                }
            }
            else if (item.StartsWith('-'))
            {
                // `-name:` without the space is skipped by Parse.
                return $"line {lineNumber}: expected 'name:' or 'version:'";
            }
            else if (entryLine == 0)
            {
                // `name:`/`version:` directly under `packages:` without a `- `, which Parse also accepts.
                entryLine = lineNumber;
            }

            if (!IsKeyLine(item))
            {
                return $"line {lineNumber}: expected 'name:' or 'version:'";
            }
            var colon = item.IndexOf(':');
            var key = item[..colon];
            var value = SanitizeScalar(item[(colon + 1)..]);
            if (!string.IsNullOrWhiteSpace(value) && key.Equals("name", StringComparison.OrdinalIgnoreCase))
            {
                entryHasName = true;
            }
            else if (!string.IsNullOrWhiteSpace(value) && key.Equals("version", StringComparison.OrdinalIgnoreCase))
            {
                entryHasVersion = true;
            }
        }

        return inPackages ? CloseEntry() : null;
    }

    // A YAML mapping line: a plain key, then ':' followed by whitespace or the end of the line.
    private static bool IsKeyLine(string trimmed)
    {
        var colon = trimmed.IndexOf(':');
        if (colon <= 0)
        {
            return false;
        }
        foreach (var c in trimmed.AsSpan(0, colon))
        {
            if (!(char.IsLetterOrDigit(c) || c is '_' or '-' or '.'))
            {
                return false;
            }
        }
        return colon == trimmed.Length - 1 || trimmed[colon + 1] is ' ' or '\t';
    }

    private static bool IsTopLevelKey(string trimmed, string key)
    {
        if (!trimmed.StartsWith(key, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (trimmed.Length == key.Length)
        {
            return true;
        }
        // Either the value is on the same line after `key:` or there's a comment marker.
        var next = trimmed[key.Length];
        return next == ' ' || next == '\t' || next == '#';
    }

    // Sanitize a YAML scalar following `name:` / `version:`:
    //   * Strip a whitespace-prefixed inline `#` comment, when outside any quoted scalar.
    //   * Strip a matching pair of outer single or double quotes.
    //   * For single-quoted scalars, unescape `''` → `'` per the YAML spec.
    // Must stay in lockstep with the TS `sanitizeScalar` in
    // `src/winapp-npm/src/jsbindings/yaml-packages-hash.ts` so that the npm
    // JS-bindings stale-lockfile check (which re-parses winapp.yaml on the JS
    // side) computes the same hash as the native restore that wrote the lockfile.
    internal static string SanitizeScalar(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }
        var trimmed = raw.TrimStart();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }
        var opener = (trimmed[0] == '"' || trimmed[0] == '\'') ? trimmed[0] : '\0';
        var trackQuoteState = opener != '\0';

        int cutoff = trimmed.Length;
        bool inSingle = false;
        bool inDouble = false;
        for (int i = 0; i < trimmed.Length; i++)
        {
            var c = trimmed[i];
            if (trackQuoteState)
            {
                if (inDouble)
                {
                    // Honor `\X` escapes inside double-quoted scalars so an
                    // escaped quote can't be mistaken for the closing quote.
                    if (c == '\\' && i + 1 < trimmed.Length)
                    {
                        i++;
                        continue;
                    }
                    if (c == '"')
                    {
                        inDouble = false;
                    }
                    continue;
                }
                if (inSingle)
                {
                    if (c == '\'')
                    {
                        inSingle = false;
                    }
                    continue;
                }
                if (c == '"')
                {
                    inDouble = true;
                    continue;
                }
                if (c == '\'')
                {
                    inSingle = true;
                    continue;
                }
            }
            if (c == '#')
            {
                // YAML requires whitespace before an unquoted inline comment.
                if (i == 0 || char.IsWhiteSpace(trimmed[i - 1]))
                {
                    cutoff = i;
                    break;
                }
            }
        }

        var value = trimmed.Substring(0, cutoff).TrimEnd();
        if (value.Length >= 2 && opener != '\0' && value[0] == opener && value[value.Length - 1] == opener)
        {
            var inner = value.Substring(1, value.Length - 2);
            if (opener == '\'')
            {
                return inner.Replace("''", "'");
            }
            return inner;
        }
        return value;
    }

    private static string Stringify(WinappConfig cfg)
    {
        var sb = new StringBuilder();
        sb.AppendLine("packages:");
        foreach (var p in cfg.Packages)
        {
            sb.AppendLine($"  - name: {p.Name}");
            sb.AppendLine($"    version: {p.Version}");
        }
        return sb.ToString();
    }
}
