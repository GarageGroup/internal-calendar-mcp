using System;
using System.Globalization;

namespace GarageGroup.Internal.Calendar.Mcp;

internal static class CalendarTime
{
    // A value with an offset ('2026-12-01T10:00:00+03:00', '...Z') is taken as is.
    // A value without an offset ('2026-12-01T10:00') is a time in the calendar time zone
    internal static bool TryParseToUtc(string? value, TimeZoneInfo timeZone, out DateTime utc)
    {
        utc = default;

        if (string.IsNullOrWhiteSpace(value) ||
            DateTime.TryParse(value.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) is false)
        {
            return false;
        }

        utc = parsed.Kind switch
        {
            DateTimeKind.Utc => parsed,
            DateTimeKind.Local => parsed.ToUniversalTime(),
            _ => TimeZoneInfo.ConvertTimeToUtc(parsed, timeZone)
        };

        return true;
    }

    // Microsoft Graph returns '2026-12-01T07:00:00.0000000' in the time zone requested by the 'Prefer' header (UTC)
    internal static DateTime? ParseGraphUtc(GraphDateTime? value)
    {
        if (value is null ||
            DateTime.TryParse(value.DateTime, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed) is false)
        {
            return null;
        }

        return DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
    }

    // Microsoft Graph takes a time zone by its Windows name, for example 'Russian Standard Time' for Europe/Moscow
    internal static string? GetWindowsId(TimeZoneInfo timeZone)
    {
        if (timeZone.HasIanaId is false)
        {
            return timeZone.Id;
        }

        return TimeZoneInfo.TryConvertIanaIdToWindowsId(timeZone.Id, out var windowsId) ? windowsId : null;
    }

    internal static string Format(DateTime utc, TimeZoneInfo timeZone)
    {
        var local = TimeZoneInfo.ConvertTime(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)), timeZone);
        return local.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
    }
}
