using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace OpenKern.CrossCutting.Authentication;

internal static class AuthenticationRegistration
{
    public static IServiceCollection AddInstallationAuthentication(this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            options.Authority = configuration["Authentication:Authority"];
            options.Audience = configuration["Authentication:Audience"];
            options.MapInboundClaims = false;
            options.IncludeErrorDetails = false;
            options.Events.OnTokenValidated = context =>
            {
                var subject = context.Principal?.FindFirst("sub")?.Value;
                if (string.IsNullOrWhiteSpace(subject) || subject.Contains('\0') ||
                    string.IsNullOrWhiteSpace(context.Principal?.FindFirst("iss")?.Value))
                    context.Fail("An issuer and subject are required.");
                return Task.CompletedTask;
            };
        });
        services.AddAuthorization(options => options.FallbackPolicy = options.DefaultPolicy);
        return services;
    }
}