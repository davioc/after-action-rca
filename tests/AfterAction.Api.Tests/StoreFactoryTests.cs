using System.Collections.Generic;
using AfterAction.Core.Ingest;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AfterAction.Api.Tests;

/// <summary>
/// Hermetic coverage for the phase 10 store switch. The Azure SQL store is
/// constructed without connecting, so these tests never touch the network;
/// the SQLite path uses a temp db that is removed afterwards.
/// </summary>
public class StoreFactoryTests : IDisposable
{
    private readonly string _root;

    public StoreFactoryTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"afteraction-store-factory-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Default_ResolveSqliteStore()
    {
        var configuration = BuildConfig(("AfterAction:DbPath", Path.Combine(_root, "afteraction.db")));

        using var store = StoreFactory.Create(configuration);

        Assert.IsType<SqliteSectionStore>(store);
    }

    [Fact]
    public void AzureSql_ResolveSqlServerStore_WithoutConnecting()
    {
        var configuration = BuildConfig(
            ("AfterAction:Store", "azure-sql"),
            ("AfterAction:SqlServer:ConnectionString", "Server=tcp:dummy.database.windows.net,1433;Database=afteraction;Authentication=Active Directory Default;"));

        using var store = StoreFactory.Create(configuration);

        Assert.IsType<SqlServerSectionStore>(store);
    }

    [Fact]
    public void AzureSql_MissingConnectionString_Throws()
    {
        var configuration = BuildConfig(("AfterAction:Store", "azure-sql"));

        var ex = Assert.Throws<InvalidOperationException>(() => StoreFactory.Create(configuration));
        Assert.Contains("AfterAction:SqlServer:ConnectionString", ex.Message);
    }

    [Fact]
    public void UnknownStoreKind_Throws()
    {
        var configuration = BuildConfig(("AfterAction:Store", "mongodb"));

        var ex = Assert.Throws<InvalidOperationException>(() => StoreFactory.Create(configuration));
        Assert.Contains("mongodb", ex.Message);
    }

    [Fact]
    public void SqlServerStore_RejectsEmptyConnectionString()
    {
        Assert.Throws<ArgumentException>(() => new SqlServerSectionStore(" "));
    }

    private static IConfiguration BuildConfig(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(entry => entry.Key, entry => (string?)entry.Value))
            .Build();

    public void Dispose()
    {
        // Microsoft.Data.Sqlite pools connections, so the pooled handle would
        // keep afteraction.db locked during directory cleanup.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}