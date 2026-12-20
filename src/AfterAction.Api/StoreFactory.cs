using AfterAction.Core.Ingest;

namespace AfterAction.Api;

/// <summary>
/// Resolves the section store from configuration, mirroring the provider
/// switch: SQLite is the default for local runs and hermetic tests, while
/// <c>AfterAction:Store=azure-sql</c> selects the Azure SQL Serverless store
/// configured through <c>AfterAction:SqlServer:ConnectionString</c>.
/// </summary>
public static class StoreFactory
{
    public const string SqliteStore = "sqlite";
    public const string AzureSqlStore = "azure-sql";

    public static ISectionStore Create(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var storeKind = configuration.GetValue("AfterAction:Store", SqliteStore);
        if (storeKind == AzureSqlStore)
        {
            var connectionString = configuration["AfterAction:SqlServer:ConnectionString"];
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException(
                    "AfterAction:Store=azure-sql requires AfterAction:SqlServer:ConnectionString.");
            }

            return new SqlServerSectionStore(connectionString);
        }

        if (!string.Equals(storeKind, SqliteStore, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Unknown store kind '{storeKind}'. Supported kinds: sqlite, azure-sql.");
        }

        return new SqliteSectionStore(
            configuration["AfterAction:DbPath"] ?? CliPaths.ResolveDatabasePath(corpusArg: null, dbArg: null));
    }
}