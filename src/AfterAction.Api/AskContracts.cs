namespace AfterAction.Api.Contracts;

/// <summary>Request body for POST /api/v1/ask. Question is required; TopK defaults to 5.</summary>
public sealed record AskRequest(string? Question, int? TopK);

/// <summary>Response body for POST /api/v1/ask.</summary>
public sealed record AskResponse(
    string Question,
    string Answer,
    IReadOnlyList<AskSourceDto> Sources,
    string Provider,
    string Model);

/// <summary>
/// One source behind the answer. Citation fields identify the section;
/// Excerpt is the first ~240 characters of its content.
/// </summary>
public sealed record AskSourceDto(
    int Rank,
    string FilePath,
    string Title,
    string Heading,
    string? Date,
    string Excerpt);