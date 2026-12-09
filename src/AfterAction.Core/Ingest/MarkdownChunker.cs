using System.Text.RegularExpressions;

namespace AfterAction.Core.Ingest;

/// <summary>
/// Splits markdown postmortems into heading-delimited sections and extracts
/// document metadata (title, date). Pure string processing: no file or
/// network I/O, so tests stay hermetic.
/// </summary>
public static partial class MarkdownChunker
{
    // ATX heading: 1-6 hashes, then whitespace, then the heading text.
    private static readonly Regex HeadingRegex = HeadingExpression();
    // "**Date:** 2026-04-17" style metadata line.
    private static readonly Regex DateMetadataRegex = DateMetadataExpression();
    // File names like "2026-04-17-checkout-db-pool-exhaustion.md".
    private static readonly Regex FileNameDateRegex = FileNameDateRegexExpression();
    // Code-fence delimiter (``` or ~~~), possibly indented.
    private static readonly Regex FenceRegex = FenceExpression();

    [GeneratedRegex(@"^(#{1,6})\s+(.+?)\s*#*\s*$")]
    private static partial Regex HeadingExpression();

    [GeneratedRegex(@"\*\*Date:\*\*\s*(\d{4}-\d{2}-\d{2})", RegexOptions.IgnoreCase)]
    private static partial Regex DateMetadataExpression();

    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})")]
    private static partial Regex FileNameDateRegexExpression();

    [GeneratedRegex(@"^\s*(```|~~~)")]
    private static partial Regex FenceExpression();

    /// <summary>
    /// Chunks one markdown document. The first chunk starts at the first ATX
    /// heading; anything before it (preamble) is dropped. Sections whose body
    /// is only whitespace are skipped. Headings inside code fences are not
    /// treated as section boundaries.
    /// </summary>
    public static IReadOnlyList<SectionChunk> ChunkFile(string filePath, string markdown)
    {
        var normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');

        var title = ExtractTitle(lines, filePath);
        var date = ExtractDate(normalized, filePath);

        var chunks = new List<SectionChunk>();
        string? currentHeading = null;
        var currentBody = new List<string>();
        var inFence = false;

        void Flush()
        {
            var heading = currentHeading;
            var content = string.Join("\n", currentBody).Trim();
            currentHeading = null;
            currentBody.Clear();

            // No heading yet (preamble) or a whitespace-only section: drop it.
            if (heading is not null && content.Length > 0)
            {
                chunks.Add(new SectionChunk(filePath, title, heading, chunks.Count, date, content));
            }
        }

        foreach (var line in lines)
        {
            if (FenceRegex.IsMatch(line))
            {
                inFence = !inFence;
                currentBody.Add(line);
                continue;
            }

            if (!inFence && HeadingRegex.IsMatch(line))
            {
                Flush();
                currentHeading = HeadingRegex.Match(line).Groups[2].Value.Trim();
                continue;
            }

            currentBody.Add(line);
        }

        Flush();
        return chunks;
    }

    private static string ExtractTitle(IReadOnlyList<string> lines, string filePath)
    {
        foreach (var line in lines)
        {
            var match = HeadingRegex.Match(line);
            if (match.Success && match.Groups[1].Value.Length == 1)
            {
                return match.Groups[2].Value.Trim();
            }
        }

        return Path.GetFileNameWithoutExtension(filePath);
    }

    private static string? ExtractDate(string markdown, string filePath)
    {
        var fromMetadata = DateMetadataRegex.Match(markdown);
        if (fromMetadata.Success)
        {
            return fromMetadata.Groups[1].Value;
        }

        var fromFileName = FileNameDateRegex.Match(Path.GetFileName(filePath));
        return fromFileName.Success ? fromFileName.Groups[1].Value : null;
    }
}