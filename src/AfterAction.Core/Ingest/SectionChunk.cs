namespace AfterAction.Core.Ingest;

/// <summary>
/// One heading-delimited section of a markdown postmortem, ready to be
/// embedded and cited. FilePath is relative to the corpus root so citations
/// stay stable across machines.
/// </summary>
public sealed record SectionChunk(
    string FilePath,
    string Title,
    string Heading,
    int Ordinal,
    string? Date,
    string Content);