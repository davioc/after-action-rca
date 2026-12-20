using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AfterAction.Core.Ingest;

/// <summary>
/// SQLite persistence for section chunks. Phase 2 adds embeddings on top of
/// the same table and migrates to Azure AI Search behind the same interface.
/// </summary>
public sealed class SqliteSectionStore : ISectionStore
{
    private readonly string _connectionString;

    public SqliteSectionStore(string dbPath)
    {
        var fullPath = Path.GetFullPath(dbPath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connectionString = new SqliteConnectionStringBuilder { DataSource = fullPath }.ToString();

        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS Sections (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                FilePath TEXT NOT NULL,
                Title TEXT NOT NULL,
                Heading TEXT NOT NULL,
                Ordinal INTEGER NOT NULL,
                Date TEXT NULL,
                Content TEXT NOT NULL
            );
            CREATE UNIQUE INDEX IF NOT EXISTS IX_Sections_FilePath_Ordinal
                ON Sections (FilePath, Ordinal);
            CREATE TABLE IF NOT EXISTS SectionEmbeddings (
                SectionId INTEGER PRIMARY KEY REFERENCES Sections(Id) ON DELETE CASCADE,
                Provider TEXT NOT NULL,
                Model TEXT NOT NULL,
                Dimensions INTEGER NOT NULL,
                Vector TEXT NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// Replaces all stored sections for one file in a single transaction, so
    /// re-ingesting a document is idempotent and never duplicates rows.
    /// </summary>
    public void ReplaceFileSections(string filePath, IEnumerable<SectionChunk> chunks)
    {
        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM Sections WHERE FilePath = $path;";
            delete.Parameters.AddWithValue("$path", filePath);
            delete.ExecuteNonQuery();
        }

        foreach (var chunk in chunks)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO Sections (FilePath, Title, Heading, Ordinal, Date, Content)
                VALUES ($path, $title, $heading, $ordinal, $date, $content);
                """;
            insert.Parameters.AddWithValue("$path", chunk.FilePath);
            insert.Parameters.AddWithValue("$title", chunk.Title);
            insert.Parameters.AddWithValue("$heading", chunk.Heading);
            insert.Parameters.AddWithValue("$ordinal", chunk.Ordinal);
            insert.Parameters.AddWithValue("$date", (object?)chunk.Date ?? DBNull.Value);
            insert.Parameters.AddWithValue("$content", chunk.Content);
            insert.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    public IReadOnlyList<SectionChunk> All()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT FilePath, Title, Heading, Ordinal, Date, Content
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
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM Sections;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>
    /// Sections that have no stored embedding yet, in corpus order.
    /// </summary>
    public IReadOnlyList<(int Id, string Content)> GetUnembeddedSections()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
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

        using var connection = OpenConnection();
        using var transaction = connection.BeginTransaction();

        foreach (var embedding in embeddings)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR REPLACE INTO SectionEmbeddings (SectionId, Provider, Model, Dimensions, Vector)
                VALUES ($id, $provider, $model, $dimensions, $vector);
                """;
            command.Parameters.AddWithValue("$id", embedding.SectionId);
            command.Parameters.AddWithValue("$provider", embedding.Provider);
            command.Parameters.AddWithValue("$model", embedding.Model);
            command.Parameters.AddWithValue("$dimensions", embedding.Vector.Length);
            command.Parameters.AddWithValue("$vector", JsonSerializer.Serialize(embedding.Vector));
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>All sections that have a stored embedding, in corpus order.</summary>
    public IReadOnlyList<EmbeddedSection> GetEmbeddedSections()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.FilePath, s.Title, s.Heading, s.Ordinal, s.Date, s.Content, e.Vector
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
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM SectionEmbeddings;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    /// <summary>Removes every stored embedding (sections keep their rows).</summary>
    public void ClearEmbeddings()
    {
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM SectionEmbeddings;";
        command.ExecuteNonQuery();
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();

        // Enforce ON DELETE CASCADE so re-ingesting a file drops its stale embeddings.
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        pragma.ExecuteNonQuery();

        return connection;
    }

    public void Dispose()
    {
        // Connections are opened per operation; nothing to release.
    }
}