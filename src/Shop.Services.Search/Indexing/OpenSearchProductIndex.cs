using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Shop.Services.Search.Indexing;

/// <summary>
/// The index of an OpenSearch cluster, over its REST API. The client is an ordinary
/// <see cref="HttpClient"/>, so the service needs no client package: the calls it makes are four
/// (create, index, delete, search) and the request bodies are easier to read as JSON than through a
/// builder API (docs/QUESTIONS.md Q22).
/// </summary>
public sealed partial class OpenSearchProductIndex : IProductIndex
{
    /// <summary>Name of the <see cref="HttpClient"/> this index uses.</summary>
    public const string ClientName = "opensearch";

    private static readonly JsonSerializerOptions _serializerOptions = new(JsonSerializerDefaults.Web);

    private static readonly string[] _searchFields = ["name^3", "description"];

    private static readonly string[] _sourceFields = ["productId", "sku", "name", "price", "currency"];

    private readonly HttpClient _client;
    private readonly SearchOptions _options;
    private readonly ILogger<OpenSearchProductIndex> _logger;

    /// <summary>Creates the index.</summary>
    /// <param name="client">Client whose base address is the cluster.</param>
    /// <param name="options">Index name.</param>
    /// <param name="logger">Logger.</param>
    public OpenSearchProductIndex(
        HttpClient client,
        IOptions<SearchOptions> options,
        ILogger<OpenSearchProductIndex> logger)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _client = client;
        _options = options.Value;
        _logger = logger;
    }

    private string IndexName => Uri.EscapeDataString(_options.IndexName);

    /// <inheritdoc />
    public async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        using var head = new HttpRequestMessage(HttpMethod.Head, IndexName);
        using HttpResponseMessage existing = await _client.SendAsync(head, cancellationToken).ConfigureAwait(false);

        if (existing.IsSuccessStatusCode)
        {
            return;
        }

        // One shard and no replica: the demo cluster is a single node, so a replica could never be
        // assigned and the index would stay yellow for a reason that has nothing to do with the data.
        string body = JsonSerializer.Serialize(
            new
            {
                settings = new { number_of_shards = 1, number_of_replicas = 0 },
                mappings = new
                {
                    properties = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["productId"] = new { type = "keyword" },
                        ["sku"] = new { type = "keyword" },
                        ["name"] = new { type = "text" },
                        ["description"] = new { type = "text" },
                        ["category"] = new { type = "keyword" },
                        ["price"] = new { type = "double" },
                        ["currency"] = new { type = "keyword" },
                        ["version"] = new { type = "integer" },
                    },
                },
            },
            _serializerOptions);

        using var request = new HttpRequestMessage(HttpMethod.Put, IndexName) { Content = Json(body) };
        using HttpResponseMessage created = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (created.StatusCode is HttpStatusCode.BadRequest)
        {
            string error = await created.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            // Two replicas starting together both find no index and both create it; the loser reads
            // `resource_already_exists_exception`, which is exactly the state it wanted.
            if (error.Contains("resource_already_exists_exception", StringComparison.Ordinal))
            {
                return;
            }
        }

        created.EnsureSuccessStatusCode();
    }

    /// <inheritdoc />
    public async Task UpsertAsync(ProductDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        string body = JsonSerializer.Serialize(
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["productId"] = document.ProductId,
                ["sku"] = document.Sku,
                ["name"] = document.Name,
                ["description"] = document.Description,
                ["category"] = document.Category,
                ["price"] = document.Price,
                ["currency"] = document.Currency,
                ["version"] = document.Version,
            },
            _serializerOptions);

        // `external_gte` makes the cluster refuse an older version, which is the consumer rule of
        // docs/CONTRACTS.md section 1: a duplicate or a reordered event is a no-op, not a rewrite.
        var target = new Uri(
            $"{IndexName}/_doc/{document.ProductId}?version={Version(document.Version)}&version_type=external_gte",
            UriKind.Relative);

        using var request = new HttpRequestMessage(HttpMethod.Put, target) { Content = Json(body) };
        using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        await AcceptAsync(response, FormattableString.Invariant($"index {document.ProductId}"), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid productId, int version, CancellationToken cancellationToken)
    {
        var target = new Uri(
            $"{IndexName}/_doc/{productId}?version={Version(version)}&version_type=external_gte",
            UriKind.Relative);

        using var request = new HttpRequestMessage(HttpMethod.Delete, target);
        using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        await AcceptAsync(response, FormattableString.Invariant($"delete {productId}"), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ProductPage> SearchAsync(ProductSearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        List<object> must = [];

        if (!string.IsNullOrWhiteSpace(query.Text))
        {
            must.Add(new
            {
                multi_match = new
                {
                    query = query.Text,
                    fields = _searchFields,
                    fuzziness = "AUTO",
                },
            });
        }
        else
        {
            must.Add(new Dictionary<string, object>(StringComparer.Ordinal) { ["match_all"] = new Dictionary<string, object>(StringComparer.Ordinal) });
        }

        List<object> filter = [];

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            filter.Add(new
            {
                term = new Dictionary<string, object>(StringComparer.Ordinal) { ["category"] = query.Category },
            });
        }

        string body = JsonSerializer.Serialize(
            new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["from"] = query.Offset,
                ["size"] = query.PageSize,
                ["track_total_hits"] = true,
                ["_source"] = _sourceFields,
                ["query"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["bool"] = new Dictionary<string, object>(StringComparer.Ordinal)
                    {
                        ["must"] = must,
                        ["filter"] = filter,
                    },
                },
            },
            _serializerOptions);

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{IndexName}/_search") { Content = Json(body) };
        using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using JsonDocument parsed = await JsonDocument
            .ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        List<ProductHit> hits = [];
        long total = 0;

        if (parsed.RootElement.TryGetProperty("hits", out JsonElement hitsElement))
        {
            total = ReadTotal(hitsElement);

            if (hitsElement.TryGetProperty("hits", out JsonElement documents))
            {
                foreach (JsonElement document in documents.EnumerateArray())
                {
                    if (document.TryGetProperty("_source", out JsonElement source))
                    {
                        hits.Add(ToHit(source, document));
                    }
                }
            }
        }

        return new ProductPage(hits, total);
    }

    private static long ReadTotal(JsonElement hitsElement)
    {
        if (!hitsElement.TryGetProperty("total", out JsonElement totalElement))
        {
            return 0;
        }

        return totalElement.ValueKind == JsonValueKind.Number
            ? totalElement.GetInt64()
            : totalElement.TryGetProperty("value", out JsonElement value) ? value.GetInt64() : 0;
    }

    private static ProductHit ToHit(JsonElement source, JsonElement document)
    {
        double score = document.TryGetProperty("_score", out JsonElement value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : 1d;

        return new ProductHit(
            Guid.Parse(source.GetProperty("productId").GetString() ?? Guid.Empty.ToString()),
            source.GetProperty("sku").GetString() ?? string.Empty,
            source.GetProperty("name").GetString() ?? string.Empty,
            source.GetProperty("price").GetDecimal(),
            source.GetProperty("currency").GetString() ?? string.Empty,
            score);
    }

    private async Task AcceptAsync(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken)
    {
        // 404: nothing to delete. 409: the index holds a newer version. Both mean the consumer has
        // already applied a message at least as new as this one.
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            LogIgnored(_logger, operation, response.StatusCode);

            return;
        }

        if (!response.IsSuccessStatusCode)
        {
            string error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            throw new HttpRequestException(
                $"OpenSearch refused to {operation}: {(int)response.StatusCode} {error}",
                null,
                response.StatusCode);
        }
    }

    private static string Version(int version) => version.ToString(CultureInfo.InvariantCulture);

    private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

    // Source-generated: the status code is an enum and would box on every ignored message (CA1873).
    [LoggerMessage(Level = LogLevel.Information, Message = "Ignored {Operation}: the index holds a newer version or no document ({Status})")]
    private static partial void LogIgnored(ILogger logger, string operation, HttpStatusCode status);
}
