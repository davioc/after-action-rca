namespace AfterAction.Api.Contracts;

/// <summary>Request body for POST /api/v1/search. Query is required; TopK defaults to 5.</summary>
public sealed record SearchRequest(string? Query, int? TopK);

/// <summary>Response body for POST /api/v1/search.</summary>
public sealed record SearchResponse(string Query, IReadOnlyList<SearchResultDto> Results);

/// <summary>
/// One ranked hit. Citation fields (FilePath, Title, Heading, Date) identify
/// the source section; Excerpt is the first ~240 characters of its content.
/// </summary>
public sealed record SearchResultDto(
    int Rank,
    double Score,
    string FilePath,
    string Title,
    string Heading,
    string? Date,
    string Excerpt);