using Microsoft.Data.Sqlite;

namespace AfterAction.Core.Ingest;

/// <summary>
/// SQLite persistence for section chunks. Phase 2 adds embeddings on top of
/// the same table and migrates to Azure AI Search behind the same interface.
/// </summary>
public sealed class SqliteSectionStore : IDisposable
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

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public void Dispose()
    {
        // Connections are opened per operation; nothing to release.
    }
}