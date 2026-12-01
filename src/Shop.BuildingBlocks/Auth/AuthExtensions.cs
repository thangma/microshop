using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Shop.BuildingBlocks.Auth;

/// <summary>JWT bearer authentication and the role policies every host uses.</summary>
public static class AuthExtensions
{
    /// <summary>
    /// Registers JWT bearer authentication from the <c>Auth</c> section, validates the options on
    /// start, and adds the <c>shop-admin</c> / <c>shop-customer</c> policies.
    /// </summary>
    public static IServiceCollection AddShopAuth(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<AuthOptions>()
            .Bind(configuration.GetSection(AuthOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<AuthOptions>, AuthOptionsValidator>();

        AuthOptions auth = configuration.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = auth.ValidIssuer;
                options.MetadataAddress = auth.MetadataAddress;
                options.Audience = auth.Audience;
                options.RequireHttpsMetadata = auth.RequireHttpsMetadata;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = auth.ValidIssuer,
                    ValidateAudience = true,
                    ValidAudience = auth.Audience,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    RoleClaimType = auth.RoleClaimType,
                    NameClaimType = auth.NameClaimType,
                    ClockSkew = TimeSpan.FromSeconds(auth.ClockSkewSeconds),
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(ShopRoles.AdminPolicy, policy => policy.RequireAuthenticatedUser().RequireRole(ShopRoles.Admin))
            .AddPolicy(ShopRoles.CustomerPolicy, policy => policy.RequireAuthenticatedUser().RequireRole(ShopRoles.Customer));

        return services;
    }
}
