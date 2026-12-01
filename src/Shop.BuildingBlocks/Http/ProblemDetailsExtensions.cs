using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Shop.BuildingBlocks.Http;

/// <summary>RFC 9457 problem details shared by every Shop API (CONVENTIONS section 7).</summary>
public static class ProblemDetailsExtensions
{
    /// <summary>Registers problem details with a stable <c>traceId</c> extension.</summary>
    public static IServiceCollection AddShopProblemDetails(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                string traceId = Activity.Current?.TraceId.ToString() ?? context.HttpContext.TraceIdentifier;
                context.ProblemDetails.Extensions["traceId"] = traceId;
            };
        });

        return services;
    }

    /// <summary>Turns unhandled exceptions into problem details instead of an empty 500.</summary>
    public static IApplicationBuilder UseShopProblemDetails(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        return app.UseExceptionHandler();
    }
}
