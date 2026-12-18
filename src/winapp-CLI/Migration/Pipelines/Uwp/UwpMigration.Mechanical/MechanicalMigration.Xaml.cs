// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using System.Xml;
using System.Xml.Linq;
using UwpMigration.Contracts;

namespace UwpMigration.Mechanical;

public static partial class MechanicalMigration
{
    public sealed partial class Engine
    {
        private static string RewriteXamlNamespaceDeclarations(string text)
        {
            var changes = new List<(int Start, int Length, string Value)>();
            foreach (var token in ScanXamlElementTokens(text))
            {
                var start = token.NameStart + token.QualifiedName.Length;
                var end = FindXamlTagEnd(text, start);
                var attributes = text[start..end];
                foreach (System.Text.RegularExpressions.Match match in NamespaceDeclarationAttribute().Matches(attributes))
                {
                    var value = match.Groups["value"];
                    if (value.Value == "using:Windows.UI.Xaml"
                        || value.Value.StartsWith("using:Windows.UI.Xaml.", StringComparison.Ordinal))
                    {
                        changes.Add((start + value.Index, value.Length,
                            value.Value.Replace("using:Windows.UI.Xaml", "using:Microsoft.UI.Xaml", StringComparison.Ordinal)));
                    }
                }
            }
            var result = new StringBuilder(text);
            foreach (var change in changes.OrderByDescending(change => change.Start))
            {
                result.Remove(change.Start, change.Length);
                result.Insert(change.Start, change.Value);
            }
            return result.ToString();
        }

        private static int RewriteVirtualizingStackPanels(string targetRoot, MigrationReport report)
        {
            var changedFiles = 0;
            var residualLocations = new List<MigrationLocation>();
            var facts = new List<MigrationGuidanceFact>();
            var implicitStyleFiles = EnumerateFiles(targetRoot)
                .Where(path => path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                .Where(ContainsImplicitVirtualizingStackPanelStyle)
                .Select(path => new MigrationLocation { Path = NormalizePath(Path.GetRelativePath(targetRoot, path)) })
                .ToList();

            foreach (var file in EnumerateFiles(targetRoot).Where(path =>
                path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)))
            {
                var relativePath = NormalizePath(Path.GetRelativePath(targetRoot, file));
                EncodedTextFile sourceFile;
                try
                {
                    sourceFile = ReadTextFile(file);
                }
                catch (DecoderFallbackException)
                {
                    if (ContainsAsciiBytes(file, "VirtualizingStackPanel"))
                    {
                        Console.Out.WriteLine($"[WARN] Items-panel review: {relativePath}: source text could not be decoded.");
                        Review(new MigrationLocation
                        {
                            Path = relativePath,
                            Line = 1
                        }, "unreadable-xaml: panel-like bytes were found but namespace, attributes and consumers could not be inspected.");
                    }
                    continue;
                }
                var original = sourceFile.Content;
                var tokens = ScanXamlElementTokens(original);
                if (!tokens.Any(token =>
                    string.Equals(token.LocalName, "VirtualizingStackPanel", StringComparison.Ordinal)))
                {
                    continue;
                }

                XDocument document;
                try
                {
                    document = XDocument.Parse(
                        original,
                        LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
                }
                catch (XmlException exception)
                {
                    Console.Out.WriteLine($"[WARN] Items-panel review: {relativePath}: {exception.Message}");
                    foreach (var token in tokens.Where(token => token.LocalName == "VirtualizingStackPanel"))
                    {
                        Review(new MigrationLocation
                        {
                            Path = relativePath,
                            Line = GetLineNumber(original, token.NameStart)
                        }, "unparsed-xaml: repair the markup before inferring the panel's namespace, attributes or owning control.");
                    }
                    continue;
                }

                var elements = document.Root?.DescendantsAndSelf().ToList() ?? [];
                if (elements.Count != tokens.Count)
                {
                    Console.Out.WriteLine($"[WARN] Items-panel review: {relativePath}: XML and token locations could not be correlated.");
                    foreach (var token in tokens.Where(token => token.LocalName == "VirtualizingStackPanel"))
                    {
                        Review(new MigrationLocation
                        {
                            Path = relativePath,
                            Line = GetLineNumber(original, token.NameStart)
                        }, "unmatched-xaml-tokens: element identity and context require manual inspection.");
                    }
                    continue;
                }

                var replacements = new List<(int Start, int Length)>();
                for (var index = 0; index < elements.Count; index++)
                {
                    var element = elements[index];
                    if (!string.Equals(
                        element.Name.LocalName,
                        "VirtualizingStackPanel",
                        StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var reasons = ItemsPanelReviewReasons(element, implicitStyleFiles.Count > 0);
                    if (reasons.Count > 0)
                    {
                        Review(new MigrationLocation
                        {
                            Path = relativePath,
                            Line = ((IXmlLineInfo)element).LineNumber
                        }, $"Element '{element.Name}', parent '{element.Parent?.Name}', template key "
                            + $"'{(string?)element.Parent?.Attribute(XName.Get("Key", XamlLanguageNamespace)) ?? "<none>"}': "
                            + string.Join("; ", reasons));
                        continue;
                    }

                    var token = tokens[index];
                    replacements.Add((
                        token.NameStart + token.QualifiedName.Length - token.LocalName.Length,
                        token.LocalName.Length));
                    if (token.EndNameStart is int endNameStart)
                    {
                        replacements.Add((
                            endNameStart + token.EndQualifiedNameLength - token.LocalName.Length,
                            token.LocalName.Length));
                    }
                }

                if (replacements.Count == 0)
                {
                    continue;
                }

                var updated = new StringBuilder(original);
                foreach (var replacement in replacements.OrderByDescending(item => item.Start))
                {
                    updated.Remove(replacement.Start, replacement.Length);
                    updated.Insert(replacement.Start, "ItemsStackPanel");
                }
                WriteTextFile(file, updated.ToString(), sourceFile.Encoding);
                changedFiles++;
            }

            if (residualLocations.Count > 0)
            {
                if (implicitStyleFiles.Count > 0)
                {
                    facts.Add(new()
                    {
                        Id = "implicit-items-panel-style",
                        Authority = "provisional-detection",
                        Summary = "These XAML files contain an implicit VirtualizingStackPanel Style target spelling. Effective resource scope, platform type identity and runtime consumption have not been proven; inspect them before retargeting a panel.",
                        Locations = implicitStyleFiles
                    });
                }
                report.Todos.Add(CreateXamlItemsPanelTodo(residualLocations, facts));
            }

            Console.Out.WriteLine(
                $"    Replaced safe VirtualizingStackPanel elements in {changedFiles} .xaml file(s); " +
                $"{residualLocations.Count} occurrence(s) require review");
            return changedFiles;

            void Review(MigrationLocation location, string reason)
            {
                residualLocations.Add(location);
                facts.Add(new()
                {
                    Id = $"items-panel:{facts.Count}",
                    Authority = "provisional-detection",
                    Summary = reason.Length > 1200 ? reason[..1200] + " ... [truncated]" : reason,
                    Locations = [location]
                });
            }
        }

        private static List<string> ItemsPanelReviewReasons(
            XElement element,
            bool hasImplicitPanelStyle)
        {
            var reasons = new List<string>();
            var parent = element.Parent;
            if (hasImplicitPanelStyle)
            {
                reasons.Add("implicit-style: a legacy panel style exists in the target XAML; its effective scope requires review");
            }

            if (!IsKnownXamlControlsNamespace(element.Name.NamespaceName))
            {
                reasons.Add($"unconfirmed-panel-type: namespace '{element.Name.NamespaceName}' may be application-owned");
            }

            if (parent is null
                || !IsKnownXamlControlsNamespace(parent.Name.NamespaceName)
                || !string.Equals(parent.Name.LocalName, "ItemsPanelTemplate", StringComparison.Ordinal))
            {
                reasons.Add("unsupported-parent: the element is not a proven platform ItemsPanelTemplate child");
            }

            if (parent is not null && parent.Elements().Count() != 1)
            {
                reasons.Add("multiple-template-children: the panel is not the template's sole child");
            }

            if (element.Elements().Any())
            {
                reasons.Add("nonempty-panel: child content requires an explicit layout decision");
            }

            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration)
                {
                    continue;
                }

                if (attribute.Name.NamespaceName.Length == 0
                    && ItemsStackPanelCompatibleAttributes.Contains(attribute.Name.LocalName))
                {
                    continue;
                }

                if (attribute.Name.NamespaceName == XamlLanguageNamespace
                    && CompatibleXamlDirectives.Contains(attribute.Name.LocalName))
                {
                    continue;
                }

                if (attribute.Name.NamespaceName == XNamespace.Xml.NamespaceName
                    && attribute.Name.LocalName is "lang" or "space")
                {
                    continue;
                }

                reasons.Add($"unsupported-attribute: {attribute.Name}={attribute.Value}");
            }

            return reasons;
        }

        private static bool HasImplicitVirtualizingStackPanelStyle(XDocument document) =>
            document
                .Descendants()
                .Where(element => string.Equals(
                    element.Name.LocalName,
                    "Style",
                    StringComparison.Ordinal))
                .Any(style =>
                    style.Attribute(XName.Get("Key", XamlLanguageNamespace)) is null
                    && style.Attribute("TargetType") is { Value: var targetType }
                    && IsVirtualizingStackPanelTypeName(targetType));

        private static bool ContainsImplicitVirtualizingStackPanelStyle(string path)
        {
            try
            {
                return HasImplicitVirtualizingStackPanelStyle(
                    XDocument.Parse(ReadTextFile(path).Content));
            }
            catch (Exception exception) when (
                exception is XmlException or DecoderFallbackException)
            {
                return false;
            }
        }

        private static bool ContainsAsciiBytes(string path, string value)
        {
            var bytes = File.ReadAllBytes(path);
            var valueBytes = Encoding.ASCII.GetBytes(value);
            return bytes.AsSpan().IndexOf(valueBytes) >= 0;
        }

        private static bool IsVirtualizingStackPanelTypeName(string value)
        {
            var typeName = value.Trim();
            if (typeName.StartsWith("{x:Type ", StringComparison.Ordinal)
                && typeName.EndsWith('}'))
            {
                typeName = typeName[8..^1].Trim();
            }

            return string.Equals(
                typeName[(typeName.LastIndexOf(':') + 1)..],
                "VirtualizingStackPanel",
                StringComparison.Ordinal);
        }

        private static bool IsKnownXamlControlsNamespace(string namespaceName) =>
            namespaceName is PresentationXamlNamespace or WinUiControlsNamespace;

        private static List<XamlElementToken> ScanXamlElementTokens(string text)
        {
            var tokens = new List<XamlElementToken>();
            var openElements = new Stack<XamlElementToken>();

            for (var index = 0; index < text.Length;)
            {
                if (text[index] != '<')
                {
                    index++;
                    continue;
                }

                if (text.AsSpan(index).StartsWith("<!--", StringComparison.Ordinal))
                {
                    var end = text.IndexOf("-->", index + 4, StringComparison.Ordinal);
                    index = end < 0 ? text.Length : end + 3;
                    continue;
                }
                if (text.AsSpan(index).StartsWith("<![CDATA[", StringComparison.Ordinal))
                {
                    var end = text.IndexOf("]]>", index + 9, StringComparison.Ordinal);
                    index = end < 0 ? text.Length : end + 3;
                    continue;
                }
                if (text.AsSpan(index).StartsWith("<?", StringComparison.Ordinal))
                {
                    var end = text.IndexOf("?>", index + 2, StringComparison.Ordinal);
                    index = end < 0 ? text.Length : end + 2;
                    continue;
                }
                if (text.AsSpan(index).StartsWith("<!", StringComparison.Ordinal))
                {
                    index = FindXamlTagEnd(text, index + 2) + 1;
                    continue;
                }

                var cursor = index + 1;
                var isEndElement = cursor < text.Length && text[cursor] == '/';
                if (isEndElement)
                {
                    cursor++;
                }
                while (cursor < text.Length && char.IsWhiteSpace(text[cursor]))
                {
                    cursor++;
                }

                var nameStart = cursor;
                while (cursor < text.Length
                    && !char.IsWhiteSpace(text[cursor])
                    && text[cursor] is not '/' and not '>')
                {
                    cursor++;
                }
                if (cursor == nameStart)
                {
                    index++;
                    continue;
                }

                var qualifiedName = text[nameStart..cursor];
                var localName = qualifiedName[(qualifiedName.LastIndexOf(':') + 1)..];
                var tagEnd = FindXamlTagEnd(text, cursor);
                if (isEndElement)
                {
                    if (openElements.Count > 0)
                    {
                        var openElement = openElements.Pop();
                        openElement.EndNameStart = nameStart;
                        openElement.EndQualifiedNameLength = qualifiedName.Length;
                    }
                    index = tagEnd + 1;
                    continue;
                }

                var token = new XamlElementToken
                {
                    NameStart = nameStart,
                    QualifiedName = qualifiedName,
                    LocalName = localName
                };
                tokens.Add(token);

                var beforeClose = tagEnd - 1;
                while (beforeClose >= cursor && char.IsWhiteSpace(text[beforeClose]))
                {
                    beforeClose--;
                }
                if (beforeClose < cursor || text[beforeClose] != '/')
                {
                    openElements.Push(token);
                }
                index = tagEnd + 1;
            }

            return tokens;
        }

        private static int FindXamlTagEnd(string text, int start)
        {
            var quote = '\0';
            for (var index = start; index < text.Length; index++)
            {
                var current = text[index];
                if (quote != '\0')
                {
                    if (current == quote)
                    {
                        quote = '\0';
                    }
                    continue;
                }

                if (current is '"' or '\'')
                {
                    quote = current;
                }
                else if (current == '>')
                {
                    return index;
                }
            }
            return text.Length - 1;
        }

        private static int GetLineNumber(string text, int position)
        {
            var line = 1;
            for (var index = 0; index < position; index++)
            {
                if (text[index] == '\n')
                {
                    line++;
                }
            }
            return line;
        }

        private static EncodedTextFile ReadTextFile(string path)
        {
            var bytes = File.ReadAllBytes(path);
            var encoding = DetectEncoding(bytes, out var preambleLength);
            return new EncodedTextFile(
                encoding.GetString(bytes, preambleLength, bytes.Length - preambleLength),
                encoding);
        }

        private static Encoding DetectEncoding(byte[] bytes, out int preambleLength)
        {
            Encoding[] encodings =
            [
                new UTF32Encoding(bigEndian: true, byteOrderMark: true),
                new UTF32Encoding(bigEndian: false, byteOrderMark: true),
                new UnicodeEncoding(bigEndian: true, byteOrderMark: true),
                new UnicodeEncoding(bigEndian: false, byteOrderMark: true),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)
            ];

            foreach (var encoding in encodings)
            {
                var preamble = encoding.GetPreamble();
                if (bytes.AsSpan().StartsWith(preamble))
                {
                    preambleLength = preamble.Length;
                    return encoding;
                }
            }

            var prefix = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 256));
            var declaredEncoding =
                XmlEncodingDeclaration().Match(prefix).Groups["name"].Value;
            if (declaredEncoding.Length > 0
                && !declaredEncoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase)
                && !declaredEncoding.Equals("us-ascii", StringComparison.OrdinalIgnoreCase))
            {
                throw new DecoderFallbackException(
                    $"BOM-less XML declares unsupported encoding '{declaredEncoding}'.");
            }

            preambleLength = 0;
            return new UTF8Encoding(
                encoderShouldEmitUTF8Identifier: false,
                throwOnInvalidBytes: true);
        }

        private static void WriteTextFile(string path, string content, Encoding encoding)
        {
            var preamble = encoding.GetPreamble();
            var contentBytes = encoding.GetBytes(content);
            var output = new byte[preamble.Length + contentBytes.Length];
            preamble.CopyTo(output, 0);
            contentBytes.CopyTo(output, preamble.Length);
            File.WriteAllBytes(path, output);
        }

        private sealed record EncodedTextFile(string Content, Encoding Encoding);

        private sealed class XamlElementToken
        {
            public required int NameStart { get; init; }
            public required string QualifiedName { get; init; }
            public required string LocalName { get; init; }
            public int? EndNameStart { get; set; }
            public int EndQualifiedNameLength { get; set; }
        }

        [System.Text.RegularExpressions.GeneratedRegex("""\bxmlns(?::[A-Za-z_][A-Za-z0-9_.-]*)?\s*=\s*(?<quote>["'])(?<value>[^"']*)\k<quote>""")]
        private static partial System.Text.RegularExpressions.Regex NamespaceDeclarationAttribute();
    }
}
