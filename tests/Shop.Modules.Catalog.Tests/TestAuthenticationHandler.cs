using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;

namespace Shop.Modules.Catalog.Tests;

/// <summary>
/// Authenticates from test headers so the API tests need no identity provider: send
/// <c>X-Test-Roles: admin</c> to act as an administrator, nothing at all to be anonymous.
/// </summary>
internal sealed class TestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal const string SchemeName = "Test";

    internal const string SubjectHeader = "X-Test-Sub";

    private const string _rolesHeader = "X-Test-Roles";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(_rolesHeader, out StringValues roles) || StringValues.IsNullOrEmpty(roles))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        string subject = Request.Headers.TryGetValue(SubjectHeader, out StringValues subjectHeader)
            && !StringValues.IsNullOrEmpty(subjectHeader)
                ? subjectHeader.ToString()
                : "test-user";

        List<Claim> claims = [new Claim("sub", subject)];

        foreach (string role in roles.ToString()
                     .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            claims.Add(new Claim("roles", role));
        }

        ClaimsIdentity identity = new(claims, Scheme.Name, "sub", "roles");
        AuthenticationTicket ticket = new(new ClaimsPrincipal(identity), Scheme.Name);

        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
