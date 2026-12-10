using AfterAction.Core.Retrieval;

namespace AfterAction.Core.Ask;

/// <summary>One source behind a grounded answer.</summary>
public sealed record AskSource(int Rank, string FilePath, string Title, string Heading, string? Date, string Excerpt);

/// <summary>The grounded answer plus everything needed to verify it.</summary>
public sealed record AskResult(
    string Question,
    string Answer,
    IReadOnlyList<AskSource> Sources,
    string Provider,
    string Model);

/// <summary>
/// Retrieval-augmented ask: retrieves the top-k sections for the question,
/// short-circuits with an explicit "no relevant context" answer when retrieval
/// is empty (never calls the provider without grounding), otherwise builds the
/// grounded prompt and returns the completion with its sources attached.
/// </summary>
public sealed class GroundedAskService
{
    /// <summary>Returned verbatim when retrieval finds nothing; never sent to a provider.</summary>
    public const string NoContextAnswer =
        "I could not find any relevant postmortem sections for that question. " +
        "Try rephrasing, or ingest and embed more documents first.";

    private readonly SectionSearch _search;
    private readonly IChatProvider _provider;

    public GroundedAskService(SectionSearch search, IChatProvider provider)
    {
        _search = search;
        _provider = provider;
    }

    public async Task<AskResult> AskAsync(string question, int topK = 5, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentOutOfRangeException.ThrowIfLessThan(topK, 1);

        var results = await _search.SearchAsync(question, topK, cancellationToken);
        if (results.Count == 0)
        {
            return new AskResult(question, NoContextAnswer, Array.Empty<AskSource>(), _provider.ProviderName, _provider.ModelName);
        }

        var messages = PromptBuilder.Build(question, results);
        var completion = await _provider.CompleteAsync(messages, cancellationToken);

        var sources = results
            .Select(result => new AskSource(result.Rank, result.FilePath, result.Title, result.Heading, result.Date, result.Excerpt))
            .ToList();

        return new AskResult(question, completion.Content, sources, _provider.ProviderName, _provider.ModelName);
    }
}