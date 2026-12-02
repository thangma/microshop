using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Shop.BuildingBlocks.Http;

/// <summary>
/// The pass-through a BFF needs: take the request exactly as the client sent it, send it to the
/// downstream under the path that module exposes, and hand the answer back unchanged - status, content
/// type and body. The bearer token is already on the outgoing call (see
/// <see cref="TokenForwardingHandler"/>), so Core still decides who the customer is.
/// </summary>
public static class DownstreamForwarding
{
    /// <summary>The header a client retries a checkout with (docs/CONTRACTS.md section 2).</summary>
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>
    /// Forwards <paramref name="context"/>'s request to the named downstream client under
    /// <paramref name="path"/>, keeping the query string.
    /// </summary>
    /// <param name="context">The BFF request in flight.</param>
    /// <param name="client">Name of the downstream client, for example <see cref="DownstreamExtensions.Core"/>.</param>
    /// <param name="path">Downstream path, for example <c>/api/v1/cart</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The downstream answer, or a <c>503</c> problem detail when it cannot be reached.</returns>
    public static async Task<IResult> ForwardAsync(
        HttpContext context,
        string client,
        string path,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        HttpClient downstream = context.RequestServices
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(client);

        string url = context.Request.QueryString.HasValue
            ? $"{path}{context.Request.QueryString.Value}"
            : path;

        using var request = new HttpRequestMessage(new HttpMethod(context.Request.Method), url);

        if (context.Request.ContentLength > 0)
        {
            byte[] body;

            using (var buffer = new MemoryStream())
            {
                await context.Request.Body.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
                body = buffer.ToArray();
            }

            request.Content = new ByteArrayContent(body);

            if (context.Request.ContentType is { Length: > 0 } contentType)
            {
                request.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }
        }

        if (context.Request.Headers.TryGetValue(IdempotencyKeyHeader, out StringValues idempotencyKey))
        {
            request.Headers.TryAddWithoutValidation(IdempotencyKeyHeader, idempotencyKey.ToString());
        }

        try
        {
            using HttpResponseMessage response = await downstream.SendAsync(request, cancellationToken)
                .ConfigureAwait(false);

            byte[] answer = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

            return new DownstreamResult(
                (int)response.StatusCode,
                response.Content.Headers.ContentType?.ToString(),
                answer,
                response.Headers.TryGetValues("Retry-After", out IEnumerable<string>? retryAfter)
                    ? retryAfter.FirstOrDefault()
                    : null);
        }
        catch (DownstreamUnavailableException exception)
        {
            context.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(DownstreamForwarding))
                .LogWarning(exception, "The {Path} request could not be served by {Client}", path, client);

            return Unavailable(exception);
        }
    }

    /// <summary>The <c>503</c> problem detail of an unreachable downstream (RFC 9457).</summary>
    /// <param name="exception">Why the downstream is unavailable.</param>
    /// <returns>An <c>IResult</c> that writes the problem detail.</returns>
    public static IResult Unavailable(DownstreamUnavailableException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        return Results.Problem(
            title: "Downstream unavailable",
            detail: exception.Message,
            statusCode: (int)HttpStatusCode.ServiceUnavailable,
            type: "https://shop.local/problems/downstream-unavailable");
    }
}

/// <summary>
/// The downstream answer, copied to the client as it came back: the BFF adds no envelope, no renaming
/// and no status of its own, so the pass-through sections of docs/CONTRACTS.md are literally the same
/// request and the same response as Core's.
/// </summary>
public sealed class DownstreamResult(int statusCode, string? contentType, byte[] body, string? retryAfter)
    : IResult
{
    /// <inheritdoc />
    public async Task ExecuteAsync(HttpContext httpContext)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        httpContext.Response.StatusCode = statusCode;

        if (!string.IsNullOrWhiteSpace(contentType))
        {
            httpContext.Response.ContentType = contentType;
        }

        if (!string.IsNullOrWhiteSpace(retryAfter))
        {
            httpContext.Response.Headers.RetryAfter = retryAfter;
        }

        if (body.Length > 0)
        {
            await httpContext.Response.Body.WriteAsync(body, httpContext.RequestAborted).ConfigureAwait(false);
        }
    }
}
