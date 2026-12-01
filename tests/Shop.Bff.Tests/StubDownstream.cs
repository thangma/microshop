using System.Net;
using System.Text;
using System.Text.Json;

namespace Shop.Bff.Tests;

/// <summary>
/// One downstream, scripted. The BFFs are tested against this instead of real services: the point of
/// P5.1 is what the BFF does with an answer, an error and a silence, not what Core computes.
/// </summary>
internal sealed class StubDownstream : HttpMessageHandler
{
    private readonly Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> _routes =
        new(StringComparer.Ordinal);

    /// <summary>Every request the BFF sent, in order, with the headers that matter.</summary>
    public List<RecordedRequest> Requests { get; } = [];

    /// <summary>Answers <paramref name="pathAndQuery"/> (prefix match) with a JSON body and a status.</summary>
    /// <param name="pathAndQuery">Prefix of the path, for example <c>/api/v1/catalog/products</c>.</param>
    /// <param name="json">The body.</param>
    /// <param name="status">The status code.</param>
    /// <returns>This stub, for chaining.</returns>
    public StubDownstream Returns(string pathAndQuery, string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes[pathAndQuery] = _ => Json(json, status);

        return this;
    }

    /// <summary>Answers every request with a transport failure, as an unreachable service does.</summary>
    /// <param name="pathAndQuery">Prefix of the path.</param>
    /// <returns>This stub, for chaining.</returns>
    public StubDownstream Throws(string pathAndQuery)
    {
        _routes[pathAndQuery] = _ => throw new HttpRequestException($"{pathAndQuery} is down");

        return this;
    }

    /// <summary>Forgets the script and the requests, so one test cannot see another's.</summary>
    public void Reset()
    {
        _routes.Clear();
        Requests.Clear();
    }

    /// <summary>The requests sent to a path prefix, in order.</summary>
    /// <param name="pathAndQuery">Prefix of the path.</param>
    /// <returns>The requests.</returns>
    public IReadOnlyList<RecordedRequest> RequestsTo(string pathAndQuery) =>
        [.. Requests.Where(request => request.Path.StartsWith(pathAndQuery, StringComparison.Ordinal))];

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        string? body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        Requests.Add(new RecordedRequest(
            request.Method.Method,
            request.RequestUri?.PathAndQuery ?? string.Empty,
            request.Headers.TryGetValues("Authorization", out IEnumerable<string>? authorization)
                ? authorization.FirstOrDefault()
                : null,
            request.Headers.TryGetValues("Idempotency-Key", out IEnumerable<string>? key)
                ? key.FirstOrDefault()
                : null,
            body));

        // Longest prefix first: a route for one product must win over the route for the collection.
        foreach ((string prefix, Func<HttpRequestMessage, HttpResponseMessage> route) in _routes
                     .OrderByDescending(entry => entry.Key.Length))
        {
            if (request.RequestUri?.PathAndQuery.StartsWith(prefix, StringComparison.Ordinal) == true)
            {
                return route(request);
            }
        }

        return Json("""{"type":"https://shop.local/problems/not-found","title":"Not found","status":404}""",
            HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}

/// <summary>A request the BFF made, as the stub saw it.</summary>
/// <param name="Method">HTTP method.</param>
/// <param name="Path">Path and query.</param>
/// <param name="Authorization">Bearer token, when one was forwarded.</param>
/// <param name="IdempotencyKey">Idempotency key, when one was forwarded.</param>
/// <param name="Body">Body, when there was one.</param>
internal sealed record RecordedRequest(
    string Method,
    string Path,
    string? Authorization,
    string? IdempotencyKey,
    string? Body)
{
    /// <summary>Reads the body as JSON, for assertions on what the BFF forwarded.</summary>
    /// <returns>The parsed body.</returns>
    public JsonElement Json() => JsonDocument.Parse(Body ?? "null").RootElement.Clone();
}
