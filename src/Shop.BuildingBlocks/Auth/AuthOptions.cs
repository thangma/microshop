namespace Shop.BuildingBlocks.Auth;

/// <summary>
/// JWT bearer settings, bound from the <c>Auth</c> section (docs/INFRA.md section 3).
/// The discovery address is separate from the issuer on purpose: containers reach
/// Keycloak as <c>http://keycloak:8080</c> while the token issuer stays
/// <c>http://localhost:8180/realms/shop</c>.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Expected <c>iss</c> claim. Absolute URI.</summary>
    public string ValidIssuer { get; set; } = string.Empty;

    /// <summary>OIDC discovery document used to fetch signing keys.</summary>
    public string MetadataAddress { get; set; } = string.Empty;

    /// <summary>Expected <c>aud</c> claim.</summary>
    public string Audience { get; set; } = string.Empty;

    /// <summary>Realm roles claim carrying <c>admin</c> / <c>customer</c>.</summary>
    public string RoleClaimType { get; set; } = "roles";

    /// <summary>Username claim, used for logs and problem details.</summary>
    public string NameClaimType { get; set; } = "preferred_username";

    /// <summary>Local Keycloak speaks plain HTTP, so this defaults to false for the demo stack.</summary>
    public bool RequireHttpsMetadata { get; set; }

    /// <summary>Tolerated clock drift between Keycloak and the API.</summary>
    public int ClockSkewSeconds { get; set; } = 30;
}
