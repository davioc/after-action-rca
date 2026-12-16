using System.Text.RegularExpressions;
using AfterAction.Core.Ask;

namespace AfterAction.Eval;

/// <summary>
/// Offline chat provider used only by the eval harness. It answers extractively:
/// it copies two sentences verbatim from the retrieved context block that best
/// matches the question. Because the sentences are copied from the same excerpts
/// the API reports as sources, the faithfulness scorer has real wiring signal
/// offline (a prompt-assembly bug that drops or mutates context fails the gate),
/// while live runs apply the identical scorer to a real model's prose.
/// </summary>
public sealed partial class ExtractiveEvalChatProvider : IChatProvider
{
    [GeneratedRegex(@"(?ms)^\[\d+\][^\r\n]*\r?\n(?<body>.*?)(?=(?:\r?\n){2}\[\d+\]|\Z)")]
    private static partial Regex ContextBlockRegex();

    [GeneratedRegex(@"^Question:\s?(?<question>[^\r\n]*)", RegexOptions.Multiline)]
    private static partial Regex QuestionRegex();

    public string ProviderName => "extractive-eval";

    public string ModelName => "eval-extractive-v1";

    public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var userMessage = messages.LastOrDefault(message => message.Role == "user")?.Content ?? string.Empty;
        var question = QuestionRegex().Match(userMessage).Groups["question"].Value;
        var answer = ExtractAnswer(userMessage, question);
        return Task.FromResult(new ChatCompletion(answer));
    }

    private static string ExtractAnswer(string userMessage, string question)
    {
        var blocks = ContextBlockRegex().Matches(userMessage).ToList();
        if (blocks.Count == 0)
        {
            return GroundedAskService.NoContextAnswer;
        }

        var questionTokens = Scoring.Tokens(question);
        var best = blocks
            .Select(block => new
            {
                Body = block.Groups["body"].Value,
                Overlap = Scoring.Tokens(block.Groups["body"].Value).Count(questionTokens.Contains),
            })
            .OrderByDescending(candidate => candidate.Overlap)
            .First();

        var sentences = Scoring.Sentences(best.Body);
        var chosen = sentences.Take(2).ToList();
        return chosen.Count == 0 ? best.Body.Trim() : string.Join(" ", chosen);
    }
}