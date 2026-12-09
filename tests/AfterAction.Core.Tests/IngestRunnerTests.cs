using AfterAction.Core.Ingest;

namespace AfterAction.Core.Tests;

/// <summary>
/// End-to-end runner tests over a fixture corpus in a temp directory
/// (hermetic-tests rule: no ambient state, explicit fixtures only).
/// </summary>
public class IngestRunnerTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    [Fact]
    public void IngestDirectory_chunks_every_markdown_file_and_persists_sections()
    {
        var corpus = _temp.Combine("postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(
            _temp.Combine("postmortems", "2026-04-17-checkout.md"),
            """
            # Checkout incident

            **Date:** 2026-04-17

            ## Summary

            Pool exhaustion.

            ## Resolution

            Rolled back.
            """);
        Directory.CreateDirectory(_temp.Combine("postmortems", "runbooks"));
        File.WriteAllText(
            _temp.Combine("postmortems", "runbooks", "dr-drill.md"),
            """
            ## Drill steps

            1. Fail over.
            """);

        using var store = new SqliteSectionStore(_temp.Combine("afteraction.db"));
        var sections = IngestRunner.IngestDirectory(corpus, store);

        Assert.Equal(4, sections.Count);
        Assert.Equal(store.Count(), sections.Count);

        var checkout = sections.Where(s => s.FilePath == "2026-04-17-checkout.md").ToList();
        Assert.Equal(3, checkout.Count);
        Assert.Equal("2026-04-17", checkout[0].Date);

        var runbook = Assert.Single(sections.Where(s => s.FilePath.Contains("dr-drill")));
        Assert.Equal(Path.Join("runbooks", "dr-drill.md"), runbook.FilePath);
        Assert.Null(runbook.Date);
    }

    [Fact]
    public void FindCorpusFiles_returns_markdown_files_in_a_deterministic_order()
    {
        var corpus = _temp.Combine("postmortems");
        Directory.CreateDirectory(corpus);
        File.WriteAllText(_temp.Combine("postmortems", "b.md"), "# B");
        File.WriteAllText(_temp.Combine("postmortems", "a.md"), "# A");
        File.WriteAllText(_temp.Combine("postmortems", "notes.txt"), "ignored");

        var files = IngestRunner.FindCorpusFiles(corpus);

        Assert.Equal(2, files.Count);
        Assert.EndsWith("a.md", files[0]);
        Assert.EndsWith("b.md", files[1]);
    }

    public void Dispose() => _temp.Dispose();
}