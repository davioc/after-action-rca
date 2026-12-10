using AfterAction.Core.Ask;
using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;
using AfterAction.Core.Retrieval;

namespace AfterAction.Core.Tests;

public sealed class PromptBuilderTests
{
    [Fact]
    public void Build_SystemPrompt_DemandsGroundingAndCitations()
    {
        var messages = PromptBuilder.Build("what failed?", Array.Empty<SearchResult>());

        var system = Assert.Single(messages, message => message.Role == "system");
        Assert.Contains("ONLY the retrieved postmortem context", system.Content);
        Assert.Contains("[filePath :: heading]", system.Content);
        Assert.Contains("you do not know", system.Content);
    }

    [Fact]
    public void Build_UserMessage_CarriesQuestionAndCitableContext()
    {
        var results = new[]
        {
            new SearchResult(1, 0.5f, "2026-04-17-checkout.md", "Checkout", "Root cause", "2026-04-17", "The pool was exhausted."),
            new SearchResult(2, 0.3f, "2026-05-11-dns.md", "DNS", "Summary", null, "A CNAME typo."),
        };

        var messages = PromptBuilder.Build("what failed?", results);
        var user = Assert.Single(messages, message => message.Role == "user");

        Assert.Contains("Question: what failed?", user.Content);
        Assert.Contains("[1] 2026-04-17-checkout.md :: Root cause (2026-04-17)", user.Content);
        Assert.Contains("The pool was exhausted.", user.Content);
        Assert.Contains("[2] 2026-05-11-dns.md :: Summary (undated)", user.Content);

        // Context must appear after the question, in rank order.
        Assert.True(user.Content.IndexOf("[1] ", StringComparison.Ordinal) < user.Content.IndexOf("[2] ", StringComparison.Ordinal));
    }

    [Fact]
    public void Build_BlankQuestion_Throws()
    {
        Assert.Throws<ArgumentException>(() => PromptBuilder.Build("   ", Array.Empty<SearchResult>()));
    }
}

public sealed class GroundedAskServiceTests
{
    private const string PoolExhaustionPostmortem = """
        # Checkout DB pool exhaustion

        **Date:** 2026-04-17

        ## Summary

        The checkout service exhausted its database connection pool during a deploy.

        ## Root cause

        A retry loop leaked connections faster than the pool could recycle them.

        ## Resolution

        Cap retries and alert on pool saturation.
        """;

    private const string DnsPostmortem = """
        # DNS misconfiguration delays failover

        **Date:** 2026-05-11

        ## Summary

        A typo in a CNAME record delayed failover for the notifications service.

        ## Root cause

        The CNAME pointed at a staging hostname instead of the production alias.
        """;

    [Fact]
    public async Task Ask_WithRetrieval_ReturnsGroundedAnswerWithSources()
    {
        using var temp = new TempDirectory();
        var (store, provider) = SeedCorpus(temp);
        var search = new SectionSearch(store, provider);
        var ask = new GroundedAskService(search, new MockChatProvider());

        var result = await ask.AskAsync("pool exhaustion", topK: 3);

        Assert.Equal("pool exhaustion", result.Question);
        Assert.StartsWith("[mock]", result.Answer);
        Assert.Contains("context block(s) supplied", result.Answer);
        Assert.Equal("mock", result.Provider);
        Assert.Equal("offline-v1", result.Model);

        Assert.NotEmpty(result.Sources);
        var top = result.Sources[0];
        Assert.Equal(1, top.Rank);
        Assert.EndsWith("2026-04-17-checkout-db-pool-exhaustion.md", top.FilePath);
        Assert.Equal("Checkout DB pool exhaustion", top.Title);
        Assert.Equal("2026-04-17", top.Date);
        Assert.False(string.IsNullOrWhiteSpace(top.Heading));
        Assert.NotEmpty(top.Excerpt);
    }

    [Fact]
    public async Task Ask_WithoutRetrieval_ReturnsNoContextAnswer_WithoutCallingProvider()
    {
        using var temp = new TempDirectory();
        var dbPath = temp.Combine("afteraction.db");
        using var store = new SqliteSectionStore(dbPath);

        var provider = new CountingChatProvider();
        var search = new SectionSearch(store, new StubEmbeddingProvider());
        var ask = new GroundedAskService(search, provider);

        var result = await ask.AskAsync("quantum flux capacitor", topK: 5);

        Assert.Equal(GroundedAskService.NoContextAnswer, result.Answer);
        Assert.Empty(result.Sources);
        Assert.Equal(0, provider.CallCount); // never asks a provider without grounding
    }

    [Fact]
    public async Task Ask_BlankQuestion_Throws()
    {
        using var temp = new TempDirectory();
        var dbPath = temp.Combine("afteraction.db");
        using var store = new SqliteSectionStore(dbPath);
        var ask = new GroundedAskService(new SectionSearch(store, new StubEmbeddingProvider()), new MockChatProvider());

        await Assert.ThrowsAsync<ArgumentException>(() => ask.AskAsync("  "));
    }

    /// <summary>Writes the fixture corpus to a temp dir, ingests, and embeds it.</summary>
    private static (SqliteSectionStore Store, StubEmbeddingProvider Provider) SeedCorpus(TempDirectory temp)
    {
        var corpus = temp.Combine("postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "2026-04-17-checkout-db-pool-exhaustion.md"), PoolExhaustionPostmortem);
        File.WriteAllText(Path.Combine(corpus, "2026-05-11-dns-misconfiguration.md"), DnsPostmortem);

        var dbPath = temp.Combine("afteraction.db");
        var store = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(corpus, store);

        var provider = new StubEmbeddingProvider();
        EmbeddingRunner.EmbedMissingAsync(store, provider).GetAwaiter().GetResult();

        return (store, provider);
    }

    private sealed class CountingChatProvider : IChatProvider
    {
        public int CallCount { get; private set; }

        public string ProviderName => "counting";

        public string ModelName => "test";

        public Task<ChatCompletion> CompleteAsync(IReadOnlyList<ChatMessage> messages, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(new ChatCompletion("should never be called"));
        }
    }
}