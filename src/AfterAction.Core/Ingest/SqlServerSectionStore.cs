using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace AfterAction.Core.Ingest;

/// <summary>
/// Azure SQL Database implementation of <see cref="ISectionStore"/> (phase 10).
/// Mirrors the SQLite store's schema and semantics: T-SQL dialect, one
/// connection per operation, schema created lazily on first use so the
/// constructor never touches the network. Auth follows the connection string,
/// which in production uses Microsoft Entra managed identity.
/// </summary>
public sealed class SqlServerSectionStore : ISectionStore
{
    /// <summary>
    /// Command timeout in seconds. A serverless database resuming from
    /// auto-pause can take the better part of a minute on the first query, so
    /// the default 30-second command timeout is too tight for a cold wake.
    /// </summary>
    internal const int CommandTimeoutSeconds = 90;

    private readonly string _connectionString;
    private readonly object _initLock = new();
    private bool _schemaEnsured;

    public SqlServerSectionStore(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A connection string is required.", nameof(connectionString));
        }

        // The free-tier database auto-pauses when idle, and the first connect
        // after a pause pays the resume cost. Retries bridge the wake unless
        // the operator supplied their own retry settings.
        var builder = new SqlConnectionStringBuilder(connectionString);
        if (!connectionString.Contains("ConnectRetryCount", StringComparison.OrdinalIgnoreCase))
        {
            builder.ConnectRetryCount = 3;
            builder.ConnectRetryInterval = 10;
        }

        _connectionString = builder.ConnectionString;
    }

    /// <summary>
    /// Replaces all stored sections for one file in a single transaction, so
    /// re-ingesting a document is idempotent and never duplicates rows.
    /// </summary>
    public void ReplaceFileSections(string filePath, IEnumerable<SectionChunk> chunks)
    {
        EnsureSchema();
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var delete = NewCommand(connection))
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM Sections WHERE FilePath = @path;";
            delete.Parameters.AddWithValue("@path", filePath);
            delete.ExecuteNonQuery();
        }

        foreach (var chunk in chunks)
        {
            using var insert = NewCommand(connection);
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO Sections (FilePath, Title, Heading, Ordinal, [Date], Content)
                VALUES (@path, @title, @heading, @ordinal, @date, @content);
                """;
            insert.Parameters.AddWithValue("@path", chunk.FilePath);
            insert.Parameters.AddWithValue("@title", chunk.Title);
            insert.Parameters.AddWithValue("@heading", chunk.Heading);
            insert.Parameters.AddWithValue("@ordinal", chunk.Ordinal);
            insert.Parameters.AddWithValue("@date", (object?)chunk.Date ?? DBNull.Value);
            insert.Parameters.AddWithValue("@content", chunk.Content);
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public IReadOnlyList<SectionChunk> All()
    {
        EnsureSchema();
        using var connection = OpenConnection();
        using var command = NewCommand(connection);
        command.CommandText = """
            SELECT FilePath, Title, Heading, Ordinal, [Date], Content
            FROM Sections
            ORDER BY FilePath, Ordinal;
            """;

        using var reader = command.ExecuteReader();
        var results = new List<SectionChunk>();
        while (reader.Read())
        {
            results.Add(new SectionChunk(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5)));
        }

        return results;
    }

    public int Count()
    {
        EnsureSchema();
        using var connection = OpenConnection();
        using var command = NewCommand(connection);
        command.CommandText = "SELECT COUNT(*) FROM Sections;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>Sections that have no stored embedding yet, in corpus order.</summary>
    public IReadOnlyList<(int Id, string Content)> GetUnembeddedSections()
    {
        EnsureSchema();
        using var connection = OpenConnection();
        using var command = NewCommand(connection);
        command.CommandText = """
            SELECT s.Id, s.Content
            FROM Sections s
            LEFT JOIN SectionEmbeddings e ON e.SectionId = s.Id
            WHERE e.SectionId IS NULL
            ORDER BY s.FilePath, s.Ordinal;
            """;

        using var reader = command.ExecuteReader();
        var results = new List<(int, string)>();
        while (reader.Read())
        {
            results.Add((reader.GetInt32(0), reader.GetString(1)));
        }

        return results;
    }

    /// <summary>
    /// Persists embeddings for section rows in one transaction. Re-embedding a
    /// section replaces its previous vector.
    /// </summary>
    public void UpsertEmbeddings(IReadOnlyList<SectionEmbedding> embeddings)
    {
        ArgumentNullException.ThrowIfNull(embeddings);
        EnsureSchema();

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        foreach (var embedding in embeddings)
        {
            using var command = NewCommand(connection);
            command.Transaction = transaction;
            command.CommandText = """
                IF EXISTS (SELECT 1 FROM SectionEmbeddings WHERE SectionId = @id)
                    UPDATE SectionEmbeddings
                    SET Provider = @provider, Model = @model, Dimensions = @dimensions, Vector = @vector
                    WHERE SectionId = @id;
                ELSE
                    INSERT INTO SectionEmbeddings (SectionId, Provider, Model, Dimensions, Vector)
                    VALUES (@id, @provider, @model, @dimensions, @vector);
                """;
            command.Parameters.AddWithValue("@id", embedding.SectionId);
            command.Parameters.AddWithValue("@provider", embedding.Provider);
            command.Parameters.AddWithValue("@model", embedding.Model);
            command.Parameters.AddWithValue("@dimensions", embedding.Vector.Length);
            command.Parameters.AddWithValue("@vector", JsonSerializer.Serialize(embedding.Vector));
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>All sections that have a stored embedding, in corpus order.</summary>
    public IReadOnlyList<EmbeddedSection> GetEmbeddedSections()
    {
        EnsureSchema();
        using var connection = OpenConnection();
        using var command = NewCommand(connection);
        command.CommandText = """
            SELECT s.FilePath, s.Title, s.Heading, s.Ordinal, s.[Date], s.Content, e.Vector
            FROM Sections s
            INNER JOIN SectionEmbeddings e ON e.SectionId = s.Id
            ORDER BY s.FilePath, s.Ordinal;
            """;

        using var reader = command.ExecuteReader();
        var results = new List<EmbeddedSection>();
        while (reader.Read())
        {
            var vector = JsonSerializer.Deserialize<float[]>(reader.GetString(6))
                ?? throw new InvalidOperationException("Stored embedding vector failed to deserialize.");

            results.Add(new EmbeddedSection(
                new SectionChunk(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5)),
                vector));
        }

        return results;
    }

    public int CountEmbedded()
    {
        EnsureSchema();
        using var connection = OpenConnection();
        using var command = NewCommand(connection);
        command.CommandText = "SELECT COUNT(*) FROM SectionEmbeddings;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>Removes every stored embedding (sections keep their rows).</summary>
    public void ClearEmbeddings()
    {
        EnsureSchema();
        using var connection = OpenConnection();
        using var command = NewCommand(connection);
        command.CommandText = "DELETE FROM SectionEmbeddings;";
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Creates the schema once per process on first use. Idempotent DDL keeps a
    /// half-created schema from a failed cold start recoverable, matching the
    /// empty-store seeding discipline in the API host.
    /// </summary>
    private void EnsureSchema()
    {
        if (_schemaEnsured)
        {
            return;
        }

        lock (_initLock)
        {
            if (_schemaEnsured)
            {
                return;
            }

            using var connection = OpenConnection();
            using var command = NewCommand(connection);
            command.CommandText = """
                IF OBJECT_ID(N'Sections', N'U') IS NULL
                CREATE TABLE Sections (
                    Id INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
                    FilePath NVARCHAR(1024) NOT NULL,
                    Title NVARCHAR(512) NOT NULL,
                    Heading NVARCHAR(512) NOT NULL,
                    Ordinal INT NOT NULL,
                    [Date] NVARCHAR(64) NULL,
                    Content NVARCHAR(MAX) NOT NULL
                );
                IF NOT EXISTS (
                    SELECT 1 FROM sys.indexes
                    WHERE name = N'IX_Sections_FilePath_Ordinal' AND object_id = OBJECT_ID(N'Sections'))
                CREATE UNIQUE INDEX IX_Sections_FilePath_Ordinal ON Sections (FilePath, Ordinal);
                IF OBJECT_ID(N'SectionEmbeddings', N'U') IS NULL
                CREATE TABLE SectionEmbeddings (
                    SectionId INT NOT NULL PRIMARY KEY,
                    Provider NVARCHAR(128) NOT NULL,
                    Model NVARCHAR(128) NOT NULL,
                    Dimensions INT NOT NULL,
                    Vector NVARCHAR(MAX) NOT NULL,
                    CONSTRAINT FK_SectionEmbeddings_Sections FOREIGN KEY (SectionId)
                        REFERENCES Sections (Id) ON DELETE CASCADE
                );
                """;
            command.ExecuteNonQuery();
            _schemaEnsured = true;
        }
    }

    private SqlConnection OpenConnection()
    {
        var connection = new SqlConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private SqlCommand NewCommand(SqlConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandTimeout = CommandTimeoutSeconds;
        return command;
    }

    public void Dispose()
    {
        // Connections are opened per operation; nothing to release.
    }
}