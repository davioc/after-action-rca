namespace AfterAction.Core.Ask;

/// <summary>One chat turn. Role is "system" or "user".</summary>
public sealed record ChatMessage(string Role, string Content);

/// <summary>The provider's reply text.</summary>
public sealed record ChatCompletion(string Content);

/// <summary>
/// Text-completion provider for grounded answers. The offline mock keeps tests
/// hermetic; Phase 4 swaps in Azure OpenAI behind this same interface.
/// </summary>
public interface IChatProvider
{
    /// <summary>Stable identifier for the provider family, e.g. "mock".</summary>
    string ProviderName { get; }

    /// <summary>Stable identifier for the exact model.</summary>
    string ModelName { get; }

    /// <summary>Completes the conversation; messages arrive in order.</summary>
    Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default);
}