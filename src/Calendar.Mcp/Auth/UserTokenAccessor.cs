using System;
using Microsoft.AspNetCore.Http;

namespace GarageGroup.Internal.Calendar.Mcp;

internal interface IUserTokenAccessor
{
    // The bearer token of the current request. It has already been validated by the authentication middleware
    string GetUserToken();

    // The sign-in name of the user from the validated token, or null if the token has none
    string? GetUserEmail();
}

internal sealed class HttpUserTokenAccessor(IHttpContextAccessor httpContextAccessor) : IUserTokenAccessor
{
    private const string BearerPrefix = "Bearer ";

    public string GetUserToken()
    {
        var header = httpContextAccessor.HttpContext?.Request.Headers.Authorization.ToString();

        if (string.IsNullOrEmpty(header) || header.StartsWith(BearerPrefix, StringComparison.OrdinalIgnoreCase) is false)
        {
            throw new InvalidOperationException("The request has no bearer token.");
        }

        return header[BearerPrefix.Length..].Trim();
    }

    // 'preferred_username' is in a v2 token, 'upn' is in a v1 token
    public string? GetUserEmail()
    {
        var user = httpContextAccessor.HttpContext?.User;
        return user?.FindFirst("preferred_username")?.Value ?? user?.FindFirst("upn")?.Value ?? user?.FindFirst("email")?.Value;
    }
}
