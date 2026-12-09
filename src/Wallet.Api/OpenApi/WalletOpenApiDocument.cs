using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Wallet.Api.OpenApi;

/// <summary>Title, description and the bearer-token scheme, so Swagger UI can send authenticated requests.</summary>
internal sealed class WalletOpenApiDocument : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        document.Info.Title = "Wallet & Ledger API";
        document.Info.Description =
            "Double-entry wallet ledger. Amounts are in minor units (paise, cents). " +
            "Get a token from POST /api/auth/register or /api/auth/login, then use Authorize.";

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
        };
        document.Security =
        [
            new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] },
        ];
        return Task.CompletedTask;
    }
}
