using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Shop.BuildingBlocks.Http;

/// <summary>
/// Copies the caller's bearer token onto every downstream call (docs/ARCHITECTURE.md section 8: the
/// gateway validates, forwards, and each service validates again). A BFF never mints a token and never
/// keeps one: the token of the request in flight is the only token it has.
/// </summary>
public sealed class TokenForwardingHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    /// <summary>The header the token travels in.</summary>
    public const string AuthorizationHeader = "Authorization";

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (accessor.HttpContext is { } context
            && context.Request.Headers.TryGetValue(AuthorizationHeader, out StringValues token)
            && !string.IsNullOrWhiteSpace(token))
        {
            request.Headers.TryAddWithoutValidation(AuthorizationHeader, token.ToString());
        }

        return base.SendAsync(request, cancellationToken);
    }
}
