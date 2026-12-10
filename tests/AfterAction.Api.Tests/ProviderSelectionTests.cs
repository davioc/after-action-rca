using AfterAction.Core.Ask;
using AfterAction.Core.Embeddings;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace AfterAction.Api.Tests;

/// <summary>
/// Verifies the Phase 4 provider switch: Azure OpenAI when configured, offline
/// stub/mock otherwise. Provider construction is offline-safe (no network until
/// a call is made), so these tests need no credentials and stay hermetic.
/// </summary>
public sealed class ProviderSelectionTests
{
    [Fact]
    public void WithAzureConfig_ResolvesAzureOpenAiProviders()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AzureOpenAI:Endpoint", "https://example.openai.azure.com");
            builder.UseSetting("AzureOpenAI:ApiKey", "test-key");
        });

        var embeddings = factory.Services.GetRequiredService<IEmbeddingProvider>();
        var chat = factory.Services.GetRequiredService<IChatProvider>();

        Assert.Equal("azure-openai", embeddings.ProviderName);
        Assert.Equal("text-embedding-3-small", embeddings.ModelName); // default deployment
        Assert.Equal(1536, embeddings.Dimensions); // default dimensions
        Assert.Equal("azure-openai", chat.ProviderName);
        Assert.Equal("gpt-4.1-mini", chat.ModelName); // default deployment
    }

    [Fact]
    public void WithAzureConfig_HonorsCustomDeploymentsAndDimensions()
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("AzureOpenAI:Endpoint", "https://example.openai.azure.com");
            builder.UseSetting("AzureOpenAI:ApiKey", "test-key");
            builder.UseSetting("AzureOpenAI:EmbeddingDeployment", "embeddings-large");
            builder.UseSetting("AzureOpenAI:ChatDeployment", "gpt-4o");
            builder.UseSetting("AzureOpenAI:EmbeddingDimensions", "3072");
        });

        var embeddings = factory.Services.GetRequiredService<IEmbeddingProvider>();
        var chat = factory.Services.GetRequiredService<IChatProvider>();

        Assert.Equal("embeddings-large", embeddings.ModelName);
        Assert.Equal(3072, embeddings.Dimensions);
        Assert.Equal("gpt-4o", chat.ModelName);
    }

    [Fact]
    public void WithoutAzureConfig_ResolvesOfflineProviders()
    {
        using var factory = new WebApplicationFactory<Program>();

        var embeddings = factory.Services.GetRequiredService<IEmbeddingProvider>();
        var chat = factory.Services.GetRequiredService<IChatProvider>();

        Assert.Equal("stub", embeddings.ProviderName);
        Assert.Equal("mock", chat.ProviderName);
    }
}