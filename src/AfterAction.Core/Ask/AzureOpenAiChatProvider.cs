using System.ClientModel;
using Azure.AI.OpenAI;
using OpenAI.Chat;

namespace AfterAction.Core.Ask;

/// <summary>
/// Azure OpenAI chat provider. Wraps the SDK behind IChatProvider so the
/// grounded-ask pipeline is unchanged when it replaces the offline mock.
/// Construction is offline-safe: no network until CompleteAsync.
/// </summary>
public sealed class AzureOpenAiChatProvider : IChatProvider
{
    private readonly ChatClient _client;

    public AzureOpenAiChatProvider(string endpoint, string apiKey, string deploymentName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(deploymentName);

        var openAiClient = new AzureOpenAIClient(new Uri(endpoint), new ApiKeyCredential(apiKey));
        _client = openAiClient.GetChatClient(deploymentName);

        ProviderName = "azure-openai";
        ModelName = deploymentName;
    }

    public string ProviderName { get; }

    public string ModelName { get; }

    public async Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0)
        {
            throw new ArgumentException("At least one message is required.", nameof(messages));
        }

        // Fully qualify: our own ChatMessage/ChatCompletion records win
        // unqualified inside this namespace.
        var sdkMessages = new List<OpenAI.Chat.ChatMessage>();
        foreach (var message in messages)
        {
            sdkMessages.Add(message.Role switch
            {
                "system" => new SystemChatMessage(message.Content),
                "user" => new UserChatMessage(message.Content),
                _ => throw new ArgumentException($"Unsupported chat role '{message.Role}'.", nameof(messages)),
            });
        }

        // Fully qualify the SDK type: our own ChatCompletion record wins
        // unqualified inside this namespace.
        OpenAI.Chat.ChatCompletion completion =
            await _client.CompleteChatAsync(sdkMessages, null, cancellationToken);

        // Content arrives as typed parts; keep only text and concatenate.
        var text = string.Concat(completion.Content.Select(part => part.Text));
        return new ChatCompletion(text);
    }
}