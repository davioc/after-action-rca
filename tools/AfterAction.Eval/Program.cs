using System.Net.Http.Json;
using System.Text.Json;
using AfterAction.Api.Contracts;
using AfterAction.Core.Ask;
using AfterAction.Core.Embeddings;
using AfterAction.Core.Ingest;
using AfterAction.Core.Retrieval;
using AfterAction.Eval;

// AfterAction eval harness (ROADMAP phase 7). Two modes:
//   offline (default): hermetic run against the committed corpus with the stub
//     embedder and the extractive eval provider; exits non-zero below gate.
//   live (--live <baseUrl>): same golden set against a deployed API; report-only.
var options = EvalOptions.Parse(args);
var goldenSet = LoadGoldenSet(options.GoldenSetPath);

Console.WriteLine($"AfterAction eval harness (phase 7), golden set version {goldenSet.Version}");
Console.WriteLine(options.LiveBaseUrl is null
    ? $"mode: offline (stub embedder + extractive provider), corpus: {options.CorpusDirectory}"
    : $"mode: live {options.LiveBaseUrl} (report-only, never gates CI)");
Console.WriteLine($"golden set: {options.GoldenSetPath} ({goldenSet.Cases.Count} cases, topK {options.TopK})");
Console.WriteLine();

var outcomes = options.LiveBaseUrl is null
    ? await RunOfflineAsync(goldenSet, options)
    : await RunLiveAsync(goldenSet, options);

foreach (var outcome in outcomes)
{
    var verdict = Passed(outcome) ? "PASS" : "FAIL";
    Console.WriteLine($"{verdict} {outcome.Case.Id,-32} {outcome.Detail}");
}

var summary = Summary.Outcomes(outcomes);
Console.WriteLine();
Console.WriteLine($"recall@{options.TopK}           {summary.Recall,5:P1}  gate >= {options.RecallThreshold:P1}  {(summary.Recall >= options.RecallThreshold ? "PASS" : "FAIL")}");
Console.WriteLine($"citation accuracy      {summary.Citation,5:P1}  gate >= {options.CitationThreshold:P1}  {(summary.Citation >= options.CitationThreshold ? "PASS" : "FAIL")}");
Console.WriteLine($"faithfulness           {summary.Faithfulness,5:P1}  gate >= {options.FaithfulnessThreshold:P1}  {(summary.Faithfulness >= options.FaithfulnessThreshold ? "PASS" : "FAIL")}");
Console.WriteLine($"refusal correctness    {summary.Refusal,5:P1}  gate == 100.0%  {(summary.Refusal >= 1d ? "PASS" : "FAIL")}");

var gatePassed = summary.Recall >= options.RecallThreshold
    && summary.Citation >= options.CitationThreshold
    && summary.Faithfulness >= options.FaithfulnessThreshold
    && summary.Refusal >= 1d;

if (options.LiveBaseUrl is not null)
{
    Console.WriteLine();
    Console.WriteLine("Live mode is report-only; the gate above reflects the same thresholds for comparison.");
    return 0;
}

Console.WriteLine();
Console.WriteLine(gatePassed ? "GATE: PASS" : "GATE: FAIL");
return gatePassed ? 0 : 1;

static bool Passed(CaseOutcome outcome) =>
    outcome.RecallOk && outcome.CitationOk && outcome.FaithfulOk && outcome.RefusalOk;

static GoldenSet LoadGoldenSet(string path)
{
    var json = File.ReadAllText(path);
    var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip };
    var set = JsonSerializer.Deserialize<GoldenSet>(json, options)
        ?? throw new InvalidOperationException($"Golden set at '{path}' deserialized to null.");
    if (set.Cases.Count == 0)
    {
        throw new InvalidOperationException("Golden set contains no cases.");
    }

    return set;
}

static async Task<List<CaseOutcome>> RunOfflineAsync(GoldenSet goldenSet, EvalOptions options)
{
    var root = Path.Combine(Path.GetTempPath(), $"afteraction-eval-{Guid.NewGuid():N}");
    Directory.CreateDirectory(root);
    try
    {
        var dbPath = Path.Combine(root, "eval.db");
        using var store = new SqliteSectionStore(dbPath);
        IngestRunner.IngestDirectory(options.CorpusDirectory, store);
        await EmbeddingRunner.EmbedMissingAsync(store, new StubEmbeddingProvider());

        var corpusFiles = IngestRunner
            .FindCorpusFiles(options.CorpusDirectory)
            .Select(path => Scoring.NormalizePath(Path.GetRelativePath(options.CorpusDirectory, path)))
            .ToHashSet(StringComparer.Ordinal);

        var search = new SectionSearch(store, new StubEmbeddingProvider());
        var ask = new GroundedAskService(search, new ExtractiveEvalChatProvider());

        // Refusal cases marked emptyStore gate the retrieval short-circuit:
        // an empty store must yield the no-context answer and zero sources.
        var emptyStore = new SqliteSectionStore(Path.Combine(root, "empty.db"));
        var emptySearch = new SectionSearch(emptyStore, new StubEmbeddingProvider());
        var emptyAsk = new GroundedAskService(emptySearch, new ExtractiveEvalChatProvider());

        var outcomes = new List<CaseOutcome>();
        foreach (var goldenCase in goldenSet.Cases)
        {
            if (goldenCase.IsRefusal && goldenCase.EmptyStore)
            {
                var emptyResults = await emptySearch.SearchAsync(goldenCase.Question, options.TopK);
                var emptyResult = await emptyAsk.AskAsync(goldenCase.Question, options.TopK);
                outcomes.Add(ScoreCase(
                    goldenCase,
                    options.TopK,
                    corpusFiles,
                    emptyResults.Select(result => result.FilePath).ToList(),
                    emptyResult.Answer,
                    emptyResult.Sources.Select(source => source.FilePath).ToList(),
                    string.Empty,
                    offline: true));
                continue;
            }

            outcomes.Add(await ScoreCaseAsync(goldenCase, options.TopK, corpusFiles,
                () => search.SearchAsync(goldenCase.Question, options.TopK),
                () => ask.AskAsync(goldenCase.Question, options.TopK)));
        }

        emptyStore.Dispose();
        return outcomes;
    }
    finally
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup; the OS temp dir reclaims it.
        }
    }
}

static async Task<List<CaseOutcome>> RunLiveAsync(GoldenSet goldenSet, EvalOptions options)
{
    using var http = new HttpClient { BaseAddress = new Uri(options.LiveBaseUrl!) };
    var outcomes = new List<CaseOutcome>();
    foreach (var goldenCase in goldenSet.Cases)
    {
        var searchRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/search")
        {
            Content = JsonContent.Create(new SearchRequest(goldenCase.Question, options.TopK)),
        };
        var searchResponse = await http.SendAsync(searchRequest);
        searchResponse.EnsureSuccessStatusCode();
        var searchPayload = await searchResponse.Content.ReadFromJsonAsync<SearchResponse>(JsonOptions())
            ?? throw new InvalidOperationException("Search response deserialized to null.");

        var askRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/ask")
        {
            Content = JsonContent.Create(new AskRequest(goldenCase.Question, options.TopK)),
        };
        var askResponse = await http.SendAsync(askRequest);
        askResponse.EnsureSuccessStatusCode();
        var askPayload = await askResponse.Content.ReadFromJsonAsync<AskResponse>(JsonOptions())
            ?? throw new InvalidOperationException("Ask response deserialized to null.");

        outcomes.Add(ScoreCase(
            goldenCase,
            options.TopK,
            corpusFiles: null,
            searchResults: searchPayload.Results.Select(result => result.FilePath).ToList(),
            answer: askPayload.Answer,
            sourceFiles: askPayload.Sources.Select(source => source.FilePath).ToList(),
            sourceExcerpts: string.Join("\n", askPayload.Sources.Select(source => source.Excerpt)),
            offline: false));
    }

    return outcomes;
}

static JsonSerializerOptions JsonOptions() => new() { PropertyNameCaseInsensitive = true };

static CaseOutcome ScoreCase(
    GoldenCase goldenCase,
    int topK,
    HashSet<string>? corpusFiles,
    IReadOnlyList<string> searchResults,
    string answer,
    IReadOnlyList<string> sourceFiles,
    string sourceExcerpts,
    bool offline)
{
    var expected = goldenCase.ExpectedFiles.Select(Scoring.NormalizePath).ToHashSet(StringComparer.Ordinal);

    if (goldenCase.IsRefusal)
    {
        // Offline empty-store cases gate the retrieval short-circuit exactly;
        // live cases accept the model's content-level refusal, since retrieval
        // on a populated store always returns some positive-cosine context.
        var refusalOk = offline
            ? answer == GroundedAskService.NoContextAnswer && sourceFiles.Count == 0
            : Scoring.LooksLikeRefusal(answer) || answer == GroundedAskService.NoContextAnswer;
        return new CaseOutcome(
            goldenCase,
            RecallOk: true,
            CitationOk: offline ? sourceFiles.Count == 0 : true,
            FaithfulOk: true,
            RefusalOk: refusalOk,
            FaithfulnessRatio: 1d,
            Detail: refusalOk
                ? (offline ? "short-circuit refused with no sources, as expected" : "refused at model level, as expected")
                : $"expected refusal but answer asserts context: \"{Snippet(answer)}\"");
    }

    var normalizedSearch = searchResults.Select(Scoring.NormalizePath).ToHashSet(StringComparer.Ordinal);
    var normalizedSources = sourceFiles.Select(Scoring.NormalizePath).ToHashSet(StringComparer.Ordinal);
    var recallOk = expected.IsSubsetOf(normalizedSearch);
    var citationOk = expected.IsSubsetOf(normalizedSources)
        && (corpusFiles is null || normalizedSources.IsSubsetOf(corpusFiles));
    var ratio = Scoring.FaithfulnessRatio(answer, sourceExcerpts);

    return new CaseOutcome(
        goldenCase,
        recallOk,
        citationOk,
        FaithfulOk: ratio >= 0.5,
        RefusalOk: true,
        FaithfulnessRatio: ratio,
        Detail: $"recall {(recallOk ? "ok" : "MISS")}, citation {(citationOk ? "ok" : "MISS")}, faithfulness {ratio:P0}");
}

static async Task<CaseOutcome> ScoreCaseAsync(
    GoldenCase goldenCase,
    int topK,
    HashSet<string> corpusFiles,
    Func<Task<IReadOnlyList<SearchResult>>> search,
    Func<Task<AskResult>> ask)
{
    var results = await search();
    var result = await ask();
    return ScoreCase(
        goldenCase,
        topK,
        corpusFiles,
        results.Select(item => item.FilePath).ToList(),
        result.Answer,
        result.Sources.Select(source => source.FilePath).ToList(),
        string.Join("\n", result.Sources.Select(source => source.Excerpt)),
        offline: true);
}

static string Snippet(string answer, int length = 72)
{
    var trimmed = answer.Trim();
    return trimmed.Length <= length ? trimmed : string.Concat(trimmed.AsSpan(0, length), "...");
}

internal sealed record Summary(double Recall, double Citation, double Faithfulness, double Refusal)
{
    public static Summary Outcomes(IReadOnlyList<CaseOutcome> outcomes)
    {
        var grounded = outcomes.Where(outcome => outcome.Case.IsGrounded).ToList();
        var refusals = outcomes.Where(outcome => outcome.Case.IsRefusal).ToList();

        return new Summary(
            Recall: Ratio(grounded.Count(outcome => outcome.RecallOk), grounded.Count),
            Citation: Ratio(grounded.Count(outcome => outcome.CitationOk), grounded.Count),
            Faithfulness: grounded.Count == 0
                ? 1d
                : grounded.Average(outcome => outcome.FaithfulnessRatio),
            Refusal: Ratio(refusals.Count(outcome => outcome.RefusalOk), refusals.Count));
    }

    private static double Ratio(int pass, int total) => total == 0 ? 1d : (double)pass / total;
}

internal sealed record EvalOptions(
    string? LiveBaseUrl,
    string CorpusDirectory,
    string GoldenSetPath,
    int TopK,
    double RecallThreshold,
    double CitationThreshold,
    double FaithfulnessThreshold)
{
    public static EvalOptions Parse(string[] args)
    {
        string? liveBaseUrl = null;
        string? corpusDirectory = null;
        string? goldenSetPath = null;
        int? topK = null;
        double recallThreshold = 0.9;
        double citationThreshold = 0.9;
        double faithfulnessThreshold = 0.9;

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--live":
                    liveBaseUrl = args[++index];
                    break;
                case "--corpus":
                    corpusDirectory = args[++index];
                    break;
                case "--golden-set":
                    goldenSetPath = args[++index];
                    break;
                case "--top-k":
                    topK = int.Parse(args[++index]);
                    break;
                case "--recall-threshold":
                    recallThreshold = double.Parse(args[++index]);
                    break;
                case "--citation-threshold":
                    citationThreshold = double.Parse(args[++index]);
                    break;
                case "--faithfulness-threshold":
                    faithfulnessThreshold = double.Parse(args[++index]);
                    break;
                default:
                    throw new ArgumentException($"Unknown argument '{args[index]}'.");
            }
        }

        return new EvalOptions(
            LiveBaseUrl: liveBaseUrl,
            CorpusDirectory: corpusDirectory ?? FindCorpusDirectory(),
            GoldenSetPath: goldenSetPath ?? FindFile("eval", "golden-set.json"),
            TopK: topK ?? 5,
            recallThreshold,
            citationThreshold,
            faithfulnessThreshold);
    }

    private static string FindCorpusDirectory() => FindFile("data", "postmortems");

    private static string FindFile(params string[] segments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, Path.Combine(segments));
            if (Directory.Exists(candidate) || File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not locate '{Path.Combine(segments)}' above '{AppContext.BaseDirectory}'. Pass it explicitly.");
    }
}