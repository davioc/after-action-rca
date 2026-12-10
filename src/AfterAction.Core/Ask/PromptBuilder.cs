using AfterAction.Core.Retrieval;

namespace AfterAction.Core.Ask;

/// <summary>
/// Builds the grounded-ask conversation: a system prompt that forbids
/// answering outside the retrieved context and demands citations, plus a user
/// message carrying the question and the top-k sections verbatim.
/// </summary>
public static class PromptBuilder
{
    public const string SystemPrompt =
        "You are AfterAction, an assistant for root-cause analysis. Answer the question " +
        "using ONLY the retrieved postmortem context provided by the user. Cite the sources " +
        "you used as [filePath :: heading]. If the context does not contain the answer, say " +
        "you do not know and suggest rephrasing or ingesting more documents. Never invent " +
        "facts, dates, or citations.";

    /// <summary>
    /// Builds the system + user messages for one grounded ask. Callers must
    /// have already decided the question has retrieval context; an empty
    /// result list still produces a valid (ungrounded) prompt.
    /// </summary>
    public static IReadOnlyList<ChatMessage> Build(string question, IReadOnlyList<SearchResult> results)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        ArgumentNullException.ThrowIfNull(results);

        var context = string.Join(
            Environment.NewLine + Environment.NewLine,
            results.Select(result =>
                $"[{result.Rank}] {result.FilePath} :: {result.Heading} ({result.Date ?? "undated"})" +
                Environment.NewLine +
                result.Excerpt));

        var userMessage =
            $"Question: {question}" +
            Environment.NewLine + Environment.NewLine +
            "Retrieved context:" +
            Environment.NewLine +
            context;

        return new ChatMessage[]
        {
            new("system", SystemPrompt),
            new("user", userMessage),
        };
    }
}