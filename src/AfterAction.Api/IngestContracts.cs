namespace AfterAction.Api.Contracts;

/// <summary>
/// One markdown document in a POST /api/v1/ingest request. Path is
/// corpus-relative (for example "2026-04-17-checkout-db-pool-exhaustion.md")
/// and stays as the citation key for every stored section.
/// </summary>
public sealed record IngestDocumentRequest(string? Path, string? Markdown);

/// <summary>Request body for POST /api/v1/ingest.</summary>
public sealed record IngestRequest(IReadOnlyList<IngestDocumentRequest>? Documents);

/// <summary>
/// Response body for POST /api/v1/ingest. Embedded counts sections that had
/// no stored vector and received one during this request.
/// </summary>
public sealed record IngestResponse(int Documents, int Sections, int Embedded);