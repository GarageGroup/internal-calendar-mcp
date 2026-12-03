using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Calendar.Mcp;

internal interface IUserTimeZoneProvider
{
    // The time zone of the user's Outlook, in which meetings are shown and created
    ValueTask<TimeZoneInfo> GetAsync(string graphToken, string? userKey, CancellationToken cancellationToken);
}

// Reads the time zone from the mailbox settings of the user. Without the permission or the setting
// the configured time zone is used, so the calendar keeps working
internal sealed class GraphUserTimeZoneProvider(
    IGraphCalendarApi graphApi, CalendarMcpOption option, TimeProvider timeProvider, ILogger<GraphUserTimeZoneProvider> logger)
    : IUserTimeZoneProvider
{
    private static readonly TimeSpan FoundLifetime = TimeSpan.FromHours(6);

    // A failure is not repeated on every call, but the setting is read again soon after the permission is granted
    private static readonly TimeSpan FallbackLifetime = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<string, CachedZone> zones = new(StringComparer.OrdinalIgnoreCase);

    public async ValueTask<TimeZoneInfo> GetAsync(string graphToken, string? userKey, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        if (string.IsNullOrEmpty(userKey) is false && zones.TryGetValue(userKey, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Zone;
        }

        var (zone, lifetime) = await ReadAsync(graphToken, cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrEmpty(userKey) is false)
        {
            zones[userKey] = new(zone, now.Add(lifetime));
        }

        return zone;
    }

    private async ValueTask<(TimeZoneInfo Zone, TimeSpan Lifetime)> ReadAsync(string graphToken, CancellationToken cancellationToken)
    {
        string? id;
        try
        {
            id = await graphApi.GetMailboxTimeZoneAsync(graphToken, cancellationToken).ConfigureAwait(false);
        }
        catch (GraphApiException exception)
        {
            logger.LogWarning(exception, "The time zone of the mailbox could not be read; {zone} is used", option.TimeZone.Id);
            return (option.TimeZone, FallbackLifetime);
        }

        // Outlook keeps a Windows name ('Russian Standard Time') or an IANA name ('Asia/Yekaterinburg')
        if (string.IsNullOrWhiteSpace(id) is false && TimeZoneInfo.TryFindSystemTimeZoneById(id.Trim(), out var zone))
        {
            return (zone, FoundLifetime);
        }

        logger.LogWarning("The mailbox time zone '{mailboxZone}' is unknown; {zone} is used", id, option.TimeZone.Id);
        return (option.TimeZone, FallbackLifetime);
    }

    private sealed record class CachedZone(TimeZoneInfo Zone, DateTimeOffset ExpiresAt);
}
