// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinAppMigration.Enforcement;

namespace WinAppMigration.Cli.Pipelines.Uwp;

internal static class UwpTodoOutput
{
    internal const int MaximumBytes = 8192;
    private const int FragmentBytes = MaximumBytes / 2;

    internal static string Command(ParseResult result, string operation, DirectoryInfo target, string? todoId = null)
    {
        CommandResult? scope = result.CommandResult;
        while (scope is not null && scope.Command.Name != "todo")
        {
            scope = scope.Parent as CommandResult;
        }

        var path = new Stack<string>();
        var hasRoot = false;
        for (; scope is not null; scope = scope.Parent as CommandResult)
        {
            path.Push(scope.Command.Name);
            hasRoot |= scope.Command is RootCommand;
        }
        var prefix = hasRoot ? string.Join(" ", path) : "winapp migrate uwp todo";
        return $"{prefix} {operation} {Quote(target.FullName)}"
            + (todoId is null ? "" : $" {Quote(todoId)}");
    }

    internal static string Page(JsonNode value, string command, string? cursor)
    {
        var bytes = Encoding.UTF8.GetBytes(value.ToJsonString(EnforcementStore.JsonOptions));
        var version = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var offset = 0;
        if (cursor is not null)
        {
            var parts = cursor.Split(':');
            if (parts.Length != 2 || parts[0] != version
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out offset))
            {
                throw new InvalidDataException(
                    "Invalid or stale TODO cursor. Rerun the command without --cursor and read the refreshed pages.");
            }
        }
        using var document = JsonDocument.Parse(bytes);
        var fragments = Split(document.RootElement, "").ToArray();
        if (offset >= fragments.Length)
        {
            throw new InvalidDataException("TODO cursor is outside this output. Restart without --cursor.");
        }

        var entries = new JsonArray();
        var page = new JsonObject
        {
            ["schemaVersion"] = "1.0",
            ["contentVersion"] = version,
            ["offset"] = offset,
            ["entries"] = entries
        };
        string? output = null;
        for (var index = offset; index < fragments.Length; index++)
        {
            entries.Add((JsonNode)fragments[index]);
            var hasMore = index + 1 < fragments.Length;
            var nextCursor = hasMore ? $"{version}:{index + 1}" : null;
            page["hasMore"] = hasMore;
            if (nextCursor is not null)
            {
                page["nextCursor"] = nextCursor;
                page["nextCommand"] = $"{command} --cursor {Quote(nextCursor)}";
            }
            else
            {
                page.Remove("nextCursor");
                page.Remove("nextCommand");
            }
            var candidate = page.ToJsonString(EnforcementStore.JsonOptions);
            if (Encoding.UTF8.GetByteCount(candidate + Environment.NewLine) > MaximumBytes)
            {
                entries.RemoveAt(entries.Count - 1);
                break;
            }
            output = candidate;
        }
        return output ?? throw new InvalidDataException(
            "TODO output metadata exceeds the byte limit. Use a shorter target path or TODO identifier.");
    }

    private static IEnumerable<JsonObject> Split(JsonElement value, string path)
    {
        var entry = new JsonObject
        {
            ["path"] = path,
            ["value"] = JsonNode.Parse(value.GetRawText())
        };
        if (Fits(entry))
        {
            yield return entry;
            yield break;
        }
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    foreach (var child in Split(property.Value, $"{path}/{Escape(property.Name)}"))
                    {
                        yield return child;
                    }
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in value.EnumerateArray())
                {
                    foreach (var child in Split(item, $"{path}/{index.ToString(CultureInfo.InvariantCulture)}"))
                    {
                        yield return child;
                    }

                    index++;
                }
                break;
            case JsonValueKind.String:
                var text = value.GetString()!;
                for (var offset = 0; offset < text.Length;)
                {
                    var low = 1;
                    var high = text.Length - offset;
                    var length = 0;
                    while (low <= high)
                    {
                        var middle = low + (high - low) / 2;
                        if (Fits(TextPart(text, path, offset, middle)))
                        {
                            length = middle;
                            low = middle + 1;
                        }
                        else
                        {
                            high = middle - 1;
                        }
                    }
                    if (length > 0 && char.IsHighSurrogate(text[offset + length - 1]))
                    {
                        length--;
                    }

                    if (length == 0)
                    {
                        throw new InvalidDataException("A TODO field path exceeds the output byte limit.");
                    }

                    yield return TextPart(text, path, offset, length);
                    offset += length;
                }
                break;
            default:
                throw new InvalidDataException("A TODO value exceeds the output byte limit.");
        }
    }

    private static JsonObject TextPart(string text, string path, int offset, int length) => new()
    {
        ["path"] = path,
        ["textOffset"] = offset,
        ["textLength"] = text.Length,
        ["text"] = text.Substring(offset, length)
    };

    private static bool Fits(JsonObject value) =>
        Encoding.UTF8.GetByteCount(value.ToJsonString(EnforcementStore.JsonOptions)) <= FragmentBytes;

    private static string Quote(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";
    private static string Escape(string value) =>
        value.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}
