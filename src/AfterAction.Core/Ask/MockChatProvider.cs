using System.Text.RegularExpressions;

namespace AfterAction.Core.Ask;

/// <summary>
/// Deterministic offline chat provider for tests and local demos. It echoes
/// the question and reports how many context blocks were supplied, which is
/// enough to verify the grounding pipeline end to end without any network.
/// </summary>
public sealed partial class MockChatProvider : IChatProvider
{
    [GeneratedRegex(@"(?m)^\[\d+\] ")]
    private static partial Regex ContextBlockRegex();

    public string ProviderName => "mock";

    public string ModelName => "offline-v1";

    public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var userMessage = messages.LastOrDefault(message => message.Role == "user")?.Content ?? string.Empty;
        var question = ExtractQuestion(userMessage);
        var contextBlocks = messages
            .Where(message => message.Role == "user")
            .Sum(message => ContextBlockRegex().Matches(message.Content).Count);

        // The marker keeps mock output unmistakable in demos and test asserts.
        var answer = $"[mock] Answer for: {question} ({contextBlocks} context block(s) supplied).";
        return Task.FromResult(new ChatCompletion(answer));
    }

    /// <summary>Pulls the question back out of the grounded prompt's "Question: ..." line.</summary>
    private static string ExtractQuestion(string userMessage)
    {
        const string prefix = "Question: ";
        if (!userMessage.StartsWith(prefix, StringComparison.Ordinal))
        {
            return userMessage;
        }

        var body = userMessage[prefix.Length..];
        var separator = body.IndexOf(Environment.NewLine + Environment.NewLine, StringComparison.Ordinal);
        return separator >= 0 ? body[..separator] : body;
    }
}