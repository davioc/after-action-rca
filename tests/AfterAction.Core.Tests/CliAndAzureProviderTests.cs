using AfterAction.Core.Ask;
using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;

namespace AfterAction.Core.Tests;

/// <summary>
/// Covers the CLI verbs (ingest/embed), shared path resolution, and the
/// offline-safe branches of the Azure OpenAI providers. Every test is
/// hermetic: temp directories only, no network, no ambient state.
/// </summary>
public sealed class CliAndAzureProviderTests
{
    private const string Postmortem = """
        # Checkout DB pool exhaustion

        **Date:** 2026-04-17

        ## Root cause

        A retry loop leaked connections faster than the pool could recycle them.
        """;

    // --- IngestCli ---------------------------------------------------------

    [Fact]
    public void IngestCli_WithExplicitCorpusAndDb_IngestsAndReturnsZero()
    {
        using var temp = new TempDirectory();
        var corpus = SeedCorpus(temp);
        var dbPath = temp.Combine("out.db");

        var exitCode = IngestCli.Run(new[] { "ingest", "--corpus", corpus, "--db", dbPath });

        Assert.Equal(0, exitCode);
        using var store = new SqliteSectionStore(dbPath);
        Assert.NotEmpty(store.All());
    }

    [Fact]
    public void IngestCli_UnknownOption_ReturnsOne()
    {
        var exitCode = IngestCli.Run(new[] { "ingest", "--bogus" });

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public void IngestCli_IncompleteOption_ReturnsOne()
    {
        var exitCode = IngestCli.Run(new[] { "ingest", "--db" });

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public void IngestCli_MissingCorpus_ReturnsOne()
    {
        using var temp = new TempDirectory();

        var exitCode = IngestCli.Run(new[] { "ingest", "--corpus", temp.Combine("nope"), "--db", temp.Combine("out.db") });

        Assert.Equal(1, exitCode);
    }

    // --- EmbedCli ----------------------------------------------------------

    [Fact]
    public async Task EmbedCli_MissingDatabase_ReturnsOne()
    {
        using var temp = new TempDirectory();

        var exitCode = await EmbedCli.RunAsync(new[] { "embed", "--db", temp.Combine("nope.db") });

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task EmbedCli_UnknownOption_ReturnsOne()
    {
        var exitCode = await EmbedCli.RunAsync(new[] { "embed", "--bogus" });

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task EmbedCli_SecondRun_ReportsAlreadyEmbedded()
    {
        using var temp = new TempDirectory();
        var dbPath = SeedDatabase(temp);

        var firstRun = await CaptureConsoleAsync(() => EmbedCli.RunAsync(new[] { "embed", "--db", dbPath }));
        var secondRun = await CaptureConsoleAsync(() => EmbedCli.RunAsync(new[] { "embed", "--db", dbPath }));

        Assert.Equal(0, firstRun.ExitCode);
        Assert.Contains("Embedded", firstRun.Output);
        Assert.Equal(0, secondRun.ExitCode);
        Assert.Contains("already embedded", secondRun.Output);
    }

    [Fact]
    public async Task EmbedCli_Force_ReembedsEverySection()
    {
        using var temp = new TempDirectory();
        var dbPath = SeedDatabase(temp);
        await EmbedCli.RunAsync(new[] { "embed", "--db", dbPath });

        var forced = await CaptureConsoleAsync(() => EmbedCli.RunAsync(new[] { "embed", "--db", dbPath, "--force" }));

        Assert.Equal(0, forced.ExitCode);
        Assert.Contains("Embedded", forced.Output);
    }

    // --- CliPaths ----------------------------------------------------------

    [Fact]
    public void ResolveCorpusDirectory_ExplicitExistingDirectory_ReturnsFullPath()
    {
        using var temp = new TempDirectory();
        var corpus = SeedCorpus(temp);

        var resolved = CliPaths.ResolveCorpusDirectory(corpus);

        Assert.Equal(Path.GetFullPath(corpus), resolved);
    }

    [Fact]
    public void ResolveCorpusDirectory_ExplicitMissingDirectory_ReturnsNull()
    {
        using var temp = new TempDirectory();

        Assert.Null(CliPaths.ResolveCorpusDirectory(temp.Combine("nope")));
    }

    [Fact]
    public void ResolveDatabasePath_ExplicitDb_ReturnsFullPath()
    {
        using var temp = new TempDirectory();
        var dbPath = temp.Combine("custom.db");

        Assert.Equal(Path.GetFullPath(dbPath), CliPaths.ResolveDatabasePath(corpusArg: null, dbArg: dbPath));
    }

    [Fact]
    public void ResolveDatabasePath_NearCorpus_ResolvesNextToDataDirectory()
    {
        using var temp = new TempDirectory();
        var corpus = SeedCorpus(temp);

        var resolved = CliPaths.ResolveDatabasePath(corpus, dbArg: null);

        Assert.EndsWith(Path.Combine("afteraction.db"), resolved);
        Assert.Equal(Path.GetFullPath(temp.Combine("afteraction.db")), resolved);
    }

    // --- AzureOpenAiChatProvider (offline branches only) ------------------

    [Fact]
    public void AzureChatProvider_Constructor_RejectsBlankArguments()
    {
        Assert.Throws<ArgumentException>(() => new AzureOpenAiChatProvider("", "key", "deployment"));
        Assert.Throws<ArgumentException>(() => new AzureOpenAiChatProvider("https://test.openai.azure.com", "", "deployment"));
        Assert.Throws<ArgumentException>(() => new AzureOpenAiChatProvider("https://test.openai.azure.com", "key", ""));
    }

    [Fact]
    public async Task AzureChatProvider_CompleteAsync_RejectsNullAndEmptyMessages_BeforeAnyNetwork()
    {
        var provider = new AzureOpenAiChatProvider("https://test.openai.azure.com", "key", "deployment");

        await Assert.ThrowsAsync<ArgumentNullException>(() => provider.CompleteAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() => provider.CompleteAsync(Array.Empty<ChatMessage>()));
    }

    [Fact]
    public async Task AzureChatProvider_CompleteAsync_RejectsUnsupportedRole_BeforeAnyNetwork()
    {
        var provider = new AzureOpenAiChatProvider("https://test.openai.azure.com", "key", "deployment");
        var messages = new List<ChatMessage> { new("assistant", "nope") };

        await Assert.ThrowsAsync<ArgumentException>(() => provider.CompleteAsync(messages));
    }

    // --- AzureOpenAiEmbeddingProvider (offline branches only) -------------

    [Fact]
    public void AzureEmbeddingProvider_Constructor_RejectsBlankArguments()
    {
        Assert.Throws<ArgumentException>(() => new AzureOpenAiEmbeddingProvider("", "key", "deployment", 1536));
        Assert.Throws<ArgumentException>(() => new AzureOpenAiEmbeddingProvider("https://test.openai.azure.com", "", "deployment", 1536));
        Assert.Throws<ArgumentException>(() => new AzureOpenAiEmbeddingProvider("https://test.openai.azure.com", "key", "", 1536));
    }

    [Fact]
    public async Task AzureEmbeddingProvider_EmptyBatch_ReturnsEmptyWithoutNetwork()
    {
        var provider = new AzureOpenAiEmbeddingProvider("https://test.openai.azure.com", "key", "deployment", 1536);

        var vectors = await provider.EmbedAsync(Array.Empty<string>());

        Assert.Empty(vectors);
    }

    // --- Helpers -----------------------------------------------------------

    private static string SeedCorpus(TempDirectory temp)
    {
        var corpus = temp.Combine("postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(Path.Combine(corpus, "2026-04-17-checkout-db-pool-exhaustion.md"), Postmortem);
        return corpus;
    }

    private static string SeedDatabase(TempDirectory temp)
    {
        var dbPath = temp.Combine("seeded.db");
        using var store = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(SeedCorpus(temp), store);
        return dbPath;
    }

    private static async Task<(int ExitCode, string Output)> CaptureConsoleAsync(Func<Task<int>> action)
    {
        var original = Console.Out;
        var writer = new StringWriter();
        try
        {
            Console.SetOut(writer);
            var exitCode = await action();
            return (exitCode, writer.ToString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}