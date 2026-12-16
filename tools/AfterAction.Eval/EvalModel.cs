using System.Text.RegularExpressions;

namespace AfterAction.Eval;

/// <summary>One golden question with the outcome its expect field demands.</summary>
public sealed record GoldenCase(
    string Id,
    string Question,
    string Expect,
    IReadOnlyList<string> ExpectedFiles,
    bool EmptyStore = false)
{
    public bool IsGrounded => string.Equals(Expect, "grounded", StringComparison.OrdinalIgnoreCase);

    public bool IsRefusal => string.Equals(Expect, "refusal", StringComparison.OrdinalIgnoreCase);
}

/// <summary>The committed golden question set loaded from eval/golden-set.json.</summary>
public sealed record GoldenSet(int Version, int TopK, IReadOnlyList<GoldenCase> Cases);

/// <summary>Per-case pass flags plus a short human-readable detail line.</summary>
public sealed record CaseOutcome(
    GoldenCase Case,
    bool RecallOk,
    bool CitationOk,
    bool FaithfulOk,
    bool RefusalOk,
    double FaithfulnessRatio,
    string Detail);

/// <summary>
/// Scoring helpers for the eval harness: token overlap, sentence splitting, and
/// faithfulness of an answer against the excerpts its sources supplied.
/// </summary>
public static partial class Scoring
{
    /// <summary>Common English words dropped before overlap scoring.</summary>
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "that", "this", "from", "have", "has", "was", "were",
        "are", "but", "not", "you", "all", "can", "out", "its", "our", "they", "them",
        "their", "about", "into", "over", "after", "before", "when", "then", "than",
        "each", "which", "what", "will", "would", "could", "should", "there", "here",
        "been", "being", "more", "most", "other", "some", "such", "only", "own", "same",
        "too", "very", "just", "also", "any", "who", "how", "why", "one", "two",
    };

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceSplitRegex();

    /// <summary>Content tokens: lowercase alphanumerics of length 3+, minus stopwords.</summary>
    public static HashSet<string> Tokens(string text)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in Regex.Matches(text, "[A-Za-z0-9]{3,}"))
        {
            var token = match.Value.ToLowerInvariant();
            if (!StopWords.Contains(token))
            {
                tokens.Add(token);
            }
        }

        return tokens;
    }

    /// <summary>Normalizes a stored or expected file path for comparison across platforms.</summary>
    public static string NormalizePath(string path) => path.Replace('\\', '/');

    /// <summary>
    /// Refusal phrases a grounded model is expected to produce when the retrieved
    /// context does not cover the question. Retrieval itself never returns empty on
    /// a populated store (any positive cosine scores), so live refusal happens at
    /// the model level via the system prompt; offline the harness gates the
    /// retrieval short-circuit directly against an empty store instead.
    /// </summary>
    private static readonly string[] RefusalPhrases =
    {
        "could not find", "cannot find", "can not find", "unable to find",
        "do not contain", "does not contain", "doesn't contain",
        "do not mention", "does not mention", "doesn't mention",
        "do not cover", "does not cover", "not covered",
        "do not know", "do not have", "don't have", "no relevant", "no information",
    };

    /// <summary>True when an answer explicitly states the context lacks the answer.</summary>
    public static bool LooksLikeRefusal(string answer)
    {
        var lower = answer.ToLowerInvariant();
        return RefusalPhrases.Any(phrase => lower.Contains(phrase, StringComparison.Ordinal));
    }

    /// <summary>Splits an answer into sentences for faithfulness scoring.</summary>
    public static IReadOnlyList<string> Sentences(string answer) =>
        SentenceSplitRegex()
            .Split(answer.Trim())
            .Where(sentence => !string.IsNullOrWhiteSpace(sentence))
            .ToList();

    /// <summary>
    /// Faithfulness ratio: the share of answer sentences that share at least two
    /// content tokens with the retrieved excerpts. Extractive answers score 1.0;
    /// a hallucinating model scores lower because invented sentences share tokens
    /// with nothing that was supplied as context.
    /// </summary>
    public static double FaithfulnessRatio(string answer, string contextExcerpts)
    {
        var sentences = Sentences(answer);
        if (sentences.Count == 0)
        {
            return 0d;
        }

        var contextTokens = Tokens(contextExcerpts);
        var grounded = sentences.Count(sentence =>
            Tokens(sentence).Count(token => contextTokens.Contains(token)) >= 2);

        return (double)grounded / sentences.Count;
    }
}