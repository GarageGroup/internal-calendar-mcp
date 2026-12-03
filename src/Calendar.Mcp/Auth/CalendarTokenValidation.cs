using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace GarageGroup.Internal.Calendar.Mcp;

internal static class CalendarTokenValidation
{
    internal static void Configure(JwtBearerOptions jwt, CalendarMcpOption option)
    {
        jwt.Authority = $"https://login.microsoftonline.com/{option.TenantId}/v2.0";
        jwt.MapInboundClaims = false;

        jwt.TokenValidationParameters.ValidAudiences = option.Audiences;

        // The issuer depends on the token version of the App Registration ('accessTokenAcceptedVersion')
        jwt.TokenValidationParameters.ValidIssuers =
        [
            $"https://login.microsoftonline.com/{option.TenantId}/v2.0",
            $"https://sts.windows.net/{option.TenantId}/"
        ];

        jwt.Events = new()
        {
            OnTokenValidated = context =>
            {
                var failure = Validate(context.Principal, option);
                if (failure is not null)
                {
                    context.Fail(failure);
                }

                return Task.CompletedTask;
            }
        };
    }

    // Returns the reason the token is rejected or null if it is accepted
    internal static string? Validate(ClaimsPrincipal? principal, CalendarMcpOption option)
    {
        if (principal is null)
        {
            return "The token has no claims.";
        }

        // Only a token issued to a user is accepted: an application token has no 'scp' claim
        if (string.IsNullOrEmpty(principal.FindFirst("scp")?.Value))
        {
            return "The token is not a user token.";
        }

        // 'azp' is the client of a v2 token, 'appid' is the client of a v1 token
        var clientId = principal.FindFirst("azp")?.Value ?? principal.FindFirst("appid")?.Value;
        if (option.AllowedClientIds.Contains(clientId, StringComparer.OrdinalIgnoreCase) is false)
        {
            return "The client application is not allowed.";
        }

        return null;
    }
}
