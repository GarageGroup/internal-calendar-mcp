using System;

namespace GarageGroup.Internal.Calendar.Mcp;

internal sealed record class CalendarMcpOption
{
    public required string TenantId { get; init; }

    // The App Registration that receives the user token from the bot and exchanges it for a Microsoft Graph token
    public required string ClientId { get; init; }

    // Accepted 'aud' values of the incoming user token
    public required string[] Audiences { get; init; }

    // Applications ('azp' or 'appid') that may call the server on behalf of a user
    public required string[] AllowedClientIds { get; init; }

    // The secret is used only for a local run. In Azure the application authenticates with a Managed Identity
    public string? ClientSecret { get; init; }

    public string? ManagedIdentityClientId { get; init; }

    public required TimeZoneInfo TimeZone { get; init; }

    public Uri GraphBaseAddress { get; init; } = new("https://graph.microsoft.com/v1.0/");

    // The longest period the model may read at once
    public int MaxListDays { get; init; } = 62;

    // The most meetings returned by one call
    public int MaxListCount { get; init; } = 300;

    // With more meetings than this the answer is compact: no attendees, place, text and links
    public int CompactListThreshold { get; init; } = 50;
}
