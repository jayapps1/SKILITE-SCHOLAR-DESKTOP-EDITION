using System.Security.Cryptography;
using System.Text;

namespace SkiliteScholar.Domain.Sources;

/// <summary>
/// A contiguous extracted text segment retaining its provenance (PDF page number or DOCX/Markdown heading).
/// </summary>
public sealed record ExtractedTextSegment(
    string Text,
    int? PageNumber,
    string LocationLabel,
    string? RelevantHeading);

/// <summary>
/// Configurable document chunking settings.
/// Note: Phase 5 uses deterministic character/word-estimated token counts (~4 characters per token)
/// rather than an external model tokenizer; this is explicitly recorded in <see cref="ConfigVersion"/>.
/// </summary>
public sealed record DocumentChunkingOptions(
    int TargetEstimatedTokens = 500,
    int OverlapEstimatedTokens = 75,
    int CharsPerEstimatedToken = 4,
    string ConfigVersion = DocumentChunkingEngine.DefaultConfigVersion)
{
    public static DocumentChunkingOptions Default { get; } = new();
    public int TargetChars => Math.Max(200, TargetEstimatedTokens * CharsPerEstimatedToken);
    public int OverlapChars => Math.Clamp(OverlapEstimatedTokens * CharsPerEstimatedToken, 0, TargetChars / 2);
}

public sealed record GeneratedChunk(
    int ChunkOrder,
    string Text,
    int? PageNumber,
    string LocationLabel,
    string? RelevantHeading,
    string ContentHash,
    int EstimatedTokenCount,
    string ChunkingConfigVersion);

/// <summary>
/// Deterministic, provenance-preserving chunker that prefers paragraph and heading boundaries
/// and tracks PDF page numbers or DOCX/Markdown section locations.
/// </summary>
public static class DocumentChunkingEngine
{
    public const string DefaultConfigVersion = "est-tok-500-ov75-v2";

    public static int EstimateTokens(string? text, int charsPerToken = 4)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var divisor = Math.Max(1, charsPerToken);
        return (int)Math.Ceiling(text.Length / (double)divisor);
    }

    public static IReadOnlyList<GeneratedChunk> ChunkSegments(
        IReadOnlyList<ExtractedTextSegment> segments,
        DocumentChunkingOptions? options = null)
    {
        options ??= DocumentChunkingOptions.Default;
        var targetChars = options.TargetChars;
        var overlapChars = options.OverlapChars;

        var results = new List<GeneratedChunk>();
        var buffer = new StringBuilder();
        int? currentPage = null;
        string currentLocation = string.Empty;
        string? currentHeading = null;

        void FlushCurrent()
        {
            var text = buffer.ToString().Trim();
            if (text.Length == 0) return;

            var hash = ComputeSha256Hex(text);
            results.Add(new GeneratedChunk(
                ChunkOrder: results.Count,
                Text: text,
                PageNumber: currentPage,
                LocationLabel: string.IsNullOrWhiteSpace(currentLocation) ? "Document" : currentLocation,
                RelevantHeading: currentHeading,
                ContentHash: hash,
                EstimatedTokenCount: EstimateTokens(text, options.CharsPerEstimatedToken),
                ChunkingConfigVersion: options.ConfigVersion));

            // Retain a clean tail overlap at a word boundary for retrieval continuity.
            buffer.Clear();
            if (overlapChars > 0 && text.Length > overlapChars)
            {
                var startIdx = text.Length - overlapChars;
                var spaceIdx = text.IndexOf(' ', startIdx);
                var overlap = spaceIdx > startIdx && spaceIdx < text.Length - 1
                    ? text[(spaceIdx + 1)..]
                    : text[startIdx..];
                buffer.Append(overlap);
            }
        }

        foreach (var seg in segments)
        {
            if (string.IsNullOrWhiteSpace(seg.Text)) continue;

            // Split conservatively on blank-line paragraph boundaries while preserving order.
            var paragraphs = seg.Text
                .Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            // If the heading changes and we already have a substantial chunk, prefer splitting at the heading.
            if (!string.IsNullOrWhiteSpace(seg.RelevantHeading)
                && !string.Equals(seg.RelevantHeading, currentHeading, StringComparison.Ordinal)
                && buffer.Length >= targetChars / 3)
            {
                FlushCurrent();
                buffer.Clear(); // Do not bleed previous section text across major heading boundary
            }

            foreach (var rawPara in paragraphs)
            {
                var para = NormalizeParagraphWhitespace(rawPara);
                if (para.Length == 0) continue;

                if (buffer.Length == 0)
                {
                    currentPage = seg.PageNumber;
                    currentLocation = seg.LocationLabel;
                    currentHeading = seg.RelevantHeading;
                }

                // Handle oversized single paragraphs deterministically.
                if (para.Length > targetChars)
                {
                    if (buffer.Length > 0)
                    {
                        FlushCurrent();
                    }

                    currentPage = seg.PageNumber;
                    currentLocation = seg.LocationLabel;
                    currentHeading = seg.RelevantHeading;

                    var pos = 0;
                    var minSlice = Math.Max(100, targetChars / 3);
                    while (pos < para.Length)
                    {
                        var take = Math.Min(targetChars, para.Length - pos);
                        if (pos + take < para.Length)
                        {
                            // Prefer sentence boundaries (. ? !) before word boundaries, matching Java DeterministicTextChunker.
                            var searchStart = pos + take;
                            var searchSpan = Math.Min(take, targetChars - minSlice);
                            var splitAt = -1;

                            if (searchSpan > 0)
                            {
                                var period = para.LastIndexOf(". ", searchStart, searchSpan, StringComparison.Ordinal);
                                var question = para.LastIndexOf("? ", searchStart, searchSpan, StringComparison.Ordinal);
                                var exclaim = para.LastIndexOf("! ", searchStart, searchSpan, StringComparison.Ordinal);
                                var bestSentence = Math.Max(period, Math.Max(question, exclaim));
                                if (bestSentence >= pos + minSlice)
                                {
                                    splitAt = bestSentence + 1; // include punctuation
                                }
                            }

                            if (splitAt > pos)
                            {
                                take = splitAt - pos;
                            }
                            else
                            {
                                var lastSpace = para.LastIndexOf(' ', searchStart, Math.Min(take, 240));
                                if (lastSpace > pos + minSlice)
                                {
                                    take = lastSpace - pos;
                                }
                            }
                        }

                        var slice = para.Substring(pos, take).Trim();
                        if (slice.Length > 0)
                        {
                            buffer.Clear();
                            buffer.Append(slice);
                            FlushCurrent();
                        }

                        // Critical termination guard: once we reach the end of the paragraph, stop immediately
                        // instead of stepping 1 character at a time when remaining length <= overlapChars.
                        if (pos + take >= para.Length)
                        {
                            break;
                        }

                        var step = Math.Max(1, take - overlapChars);
                        pos += step;
                    }

                    buffer.Clear();
                    continue;
                }

                if (buffer.Length > 0 && buffer.Length + 2 + para.Length > targetChars)
                {
                    FlushCurrent();
                    currentPage = seg.PageNumber;
                    currentLocation = seg.LocationLabel;
                    currentHeading = seg.RelevantHeading;
                }

                if (buffer.Length > 0)
                {
                    buffer.Append("\n\n");
                }
                else
                {
                    currentPage = seg.PageNumber;
                    currentLocation = seg.LocationLabel;
                    currentHeading = seg.RelevantHeading;
                }

                buffer.Append(para);
            }
        }

        if (buffer.Length > 0)
        {
            var finalText = buffer.ToString().Trim();
            if (finalText.Length > 0 && (results.Count == 0 || !string.Equals(results[^1].Text, finalText, StringComparison.Ordinal)))
            {
                results.Add(new GeneratedChunk(
                    ChunkOrder: results.Count,
                    Text: finalText,
                    PageNumber: currentPage,
                    LocationLabel: string.IsNullOrWhiteSpace(currentLocation) ? "Document" : currentLocation,
                    RelevantHeading: currentHeading,
                    ContentHash: ComputeSha256Hex(finalText),
                    EstimatedTokenCount: EstimateTokens(finalText, options.CharsPerEstimatedToken),
                    ChunkingConfigVersion: options.ConfigVersion));
            }
        }

        return results;
    }

    private static string NormalizeParagraphWhitespace(string input)
    {
        var lines = input.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join(' ', lines).Trim();
    }

    public static string ComputeSha256Hex(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
