using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Calendar.Mcp;

internal interface IOboTokenClient
{
    // Exchanges the user token received from the bot for a Microsoft Graph token of the same user
    ValueTask<string> GetGraphTokenAsync(string userToken, CancellationToken cancellationToken);
}

// The On-Behalf-Of flow: https://learn.microsoft.com/entra/identity-platform/v2-oauth2-on-behalf-of-flow
internal sealed class OboTokenClient(
    HttpClient httpClient,
    CalendarMcpOption option,
    Func<CancellationToken, ValueTask<string>>? clientAssertionProvider,
    TimeProvider timeProvider)
    : IOboTokenClient
{
    internal const string ClientAssertionScope = "api://AzureADTokenExchange/.default";

    private const string GraphScope = "https://graph.microsoft.com/.default";

    private static readonly TimeSpan ExpirationReserve = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, CachedToken> tokens = new(StringComparer.Ordinal);

    public async ValueTask<string> GetGraphTokenAsync(string userToken, CancellationToken cancellationToken)
    {
        // The user token itself is not kept in memory: its hash is the cache key
        var key = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(userToken)));
        var now = timeProvider.GetUtcNow();

        if (tokens.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Value;
        }

        RemoveExpired(now);

        var parameters = new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
            ["requested_token_use"] = "on_behalf_of",
            ["assertion"] = userToken,
            ["scope"] = GraphScope,
            ["client_id"] = option.ClientId
        };

        if (string.IsNullOrEmpty(option.ClientSecret) is false)
        {
            parameters["client_secret"] = option.ClientSecret;
        }
        else if (clientAssertionProvider is not null)
        {
            parameters["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
            parameters["client_assertion"] = await clientAssertionProvider.Invoke(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException("Neither a client secret nor a client assertion provider is configured.");
        }

        using var request = new HttpRequestMessage(
            HttpMethod.Post, $"https://login.microsoftonline.com/{Uri.EscapeDataString(option.TenantId)}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(parameters)
        };

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        TokenJson? token;
        try
        {
            token = JsonSerializer.Deserialize<TokenJson>(content);
        }
        catch (JsonException exception)
        {
            throw new OboTokenException($"The token endpoint has returned an unexpected response with the status {(int)response.StatusCode}.", exception);
        }

        if (response.IsSuccessStatusCode is false || string.IsNullOrEmpty(token?.AccessToken))
        {
            // The description never contains tokens
            throw new OboTokenException($"The token exchange has failed: {token?.Error}. {token?.ErrorDescription}");
        }

        var lifetime = TimeSpan.FromSeconds(token.ExpiresIn) - ExpirationReserve;
        if (lifetime > TimeSpan.Zero)
        {
            tokens[key] = new(token.AccessToken, now.Add(lifetime));
        }

        return token.AccessToken;
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        foreach (var pair in tokens)
        {
            if (pair.Value.ExpiresAt <= now)
            {
                _ = tokens.TryRemove(pair.Key, out _);
            }
        }
    }

    private sealed record class CachedToken(string Value, DateTimeOffset ExpiresAt);

    private sealed record class TokenJson
    {
        [JsonPropertyName("access_token")]
        public string? AccessToken { get; init; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; init; }

        [JsonPropertyName("error")]
        public string? Error { get; init; }

        [JsonPropertyName("error_description")]
        public string? ErrorDescription { get; init; }
    }
}

internal sealed class OboTokenException : Exception
{
    public OboTokenException(string message)
        : base(message)
    {
    }

    public OboTokenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
