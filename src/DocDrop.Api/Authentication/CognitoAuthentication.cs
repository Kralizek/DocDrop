using DocDrop.Api.Configuration;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;

namespace DocDrop.Api.Authentication;

public static class CognitoAuthentication
{
    public const string DocumentOwnerPolicy = "DocumentOwner";

    public static IServiceCollection AddCognitoAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<CognitoOptions>>((jwt, cognito) =>
            {
                jwt.Authority = cognito.Value.Authority;
                jwt.MapInboundClaims = false;
                jwt.RequireHttpsMetadata = cognito.Value.RequireHttpsMetadata;

                // Cognito access tokens have no "aud" claim: the app client is carried in "client_id"
                // and checked by the authorization policy below.
                jwt.TokenValidationParameters.ValidateAudience = false;
                jwt.TokenValidationParameters.ValidIssuer = cognito.Value.Authority;
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(DocumentOwnerPolicy, policy => policy
                .RequireAuthenticatedUser()
                .RequireClaim("token_use", "access")
                .RequireClaim("sub")
                .RequireAssertion(context =>
                {
                    var expected = context.Resource is HttpContext http
                        ? http.RequestServices.GetRequiredService<IOptions<CognitoOptions>>().Value.ClientId
                        : null;

                    return expected is not null && context.User.HasClaim("client_id", expected);
                }));

        return services;
    }
}
