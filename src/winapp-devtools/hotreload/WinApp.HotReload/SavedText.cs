// Copyright (c) Microsoft Corporation and Contributors. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace WinApp.HotReload;

/// <summary>
/// A saved file's text as an edit of the text Roslyn has: the lines that changed are its changes, so Roslyn parses
/// the file again incrementally and the new syntax tree shares the unchanged parts with the old one. Hot reload keeps
/// every generation's compilation for the session, so a tree parsed from scratch for each save stays in memory whole.
/// </summary>
internal static class SavedText
{
    /// <summary>Fewer differing lines than this go through the line diff; more replace the differing part in one change.</summary>
    private const int MaxEdits = 256;

    /// <summary>More changes than this go in one step (parsed again from the first change to the last).</summary>
    private const int MaxSteps = 16;

    /// <summary>The text a save gives a document: UTF-8 with the SHA-256 checksum the compiler records.</summary>
    public static SourceText From(string text) => SourceText.From(text, Encoding.UTF8, SourceHashAlgorithm.Sha256);

    /// <summary>
    /// The solution with the document's text replaced by <paramref name="text"/>, one changed part at a time: Roslyn
    /// parses a text with several changes again from the first to the last (generated code changes its checksum on line
    /// 1 and a value deep in the file), so each part's tree is parsed before the next.
    /// </summary>
    public static async Task<Solution> ApplyAsync(Solution solution, DocumentId id, string text, CancellationToken cancellationToken)
    {
        foreach (var step in Steps(await solution.GetDocument(id)!.GetTextAsync(cancellationToken).ConfigureAwait(false), text))
        {
            solution = solution.WithDocumentText(id, step);
            await solution.GetDocument(id)!.GetSyntaxTreeAsync(cancellationToken).ConfigureAwait(false);
        }
        return solution;
    }

    /// <summary>
    /// <paramref name="text"/> as edits of <paramref name="old"/>, one text per changed part (the last is the saved text),
    /// or the saved text alone when the old one isn't a save's kind.
    /// </summary>
    internal static List<SourceText> Steps(SourceText old, string text)
    {
        if (old.ChecksumAlgorithm != SourceHashAlgorithm.Sha256 || !Encoding.UTF8.Equals(old.Encoding))
        {
            return [From(text)];
        }
        var before = old.ToString();
        if (before == text)
        {
            return [];
        }
        var changes = Changes(before, text);
        if (changes.Count > MaxSteps)
        {
            return [old.WithChanges(changes)];
        }
        // Last first, so the earlier changes' positions still hold.
        var steps = new List<SourceText>();
        for (var i = changes.Count - 1; i >= 0; i--)
        {
            steps.Add((steps.Count > 0 ? steps[^1] : old).WithChanges(changes[i]));
        }
        return steps;
    }
    /// <summary>The lines of <paramref name="after"/> that differ from <paramref name="before"/>, as changes to it.</summary>
    internal static List<TextChange> Changes(string before, string after)
    {
        var a = Lines(before);
        var b = Lines(after);
        var prefix = 0;
        while (prefix < a.Count && prefix < b.Count && a[prefix].Text == b[prefix].Text)
        {
            prefix++;
        }
        var suffix = 0;
        while (suffix < a.Count - prefix && suffix < b.Count - prefix && a[a.Count - 1 - suffix].Text == b[b.Count - 1 - suffix].Text)
        {
            suffix++;
        }
        var matches = Matches(a, prefix, a.Count - suffix, b, prefix, b.Count - suffix) ?? [];
        matches.Add((a.Count - suffix, b.Count - suffix));
        var changes = new List<TextChange>();
        var (i, j) = (prefix, prefix);
        foreach (var (x, y) in matches)
        {
            if (x > i || y > j)
            {
                var start = Offset(a, i, before);
                changes.Add(new TextChange(TextSpan.FromBounds(start, Offset(a, x, before)), after[Offset(b, j, after)..Offset(b, y, after)]));
            }
            (i, j) = (x + 1, y + 1);
        }
        return changes;
    }

    private static int Offset(List<(int Start, string Text)> lines, int index, string text) => index < lines.Count ? lines[index].Start : text.Length;

    private static List<(int Start, string Text)> Lines(string text)
    {
        var lines = new List<(int, string)>();
        for (var start = 0; start < text.Length;)
        {
            var end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end + 1;
            lines.Add((start, text[start..end]));
            start = end;
        }
        return lines;
    }

    /// <summary>
    /// The lines of a[a0..a1) and b[b0..b1) that match, in order (Myers' diff), or null when they differ in more than
    /// <see cref="MaxEdits"/> lines.
    /// </summary>
    private static List<(int A, int B)>? Matches(List<(int Start, string Text)> a, int a0, int a1, List<(int Start, string Text)> b, int b0, int b1)
    {
        int n = a1 - a0, m = b1 - b0, max = n + m;
        var v = new int[2 * max + 2];
        var trace = new List<int[]>();
        for (var d = 0; d <= Math.Min(max, MaxEdits); d++)
        {
            trace.Add((int[])v.Clone());
            for (var k = -d; k <= d; k += 2)
            {
                var x = k == -d || (k != d && v[max + k - 1] < v[max + k + 1]) ? v[max + k + 1] : v[max + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[a0 + x].Text == b[b0 + y].Text)
                {
                    (x, y) = (x + 1, y + 1);
                }
                v[max + k] = x;
                if (x >= n && y >= m)
                {
                    return Backtrack(trace, d, n, m, max, a0, b0);
                }
            }
        }
        return null;
    }

    private static List<(int A, int B)> Backtrack(List<int[]> trace, int depth, int x, int y, int max, int a0, int b0)
    {
        var matches = new List<(int, int)>();
        for (var d = depth; d >= 0; d--)
        {
            var v = trace[d];
            var k = x - y;
            var previous = k == -d || (k != d && v[max + k - 1] < v[max + k + 1]) ? k + 1 : k - 1;
            var px = d == 0 ? 0 : v[max + previous];
            var py = d == 0 ? 0 : px - previous;
            while (x > px && y > py)
            {
                (x, y) = (x - 1, y - 1);
                matches.Add((a0 + x, b0 + y));
            }
            (x, y) = (px, py);
        }
        matches.Reverse();
        return matches;
    }
}
