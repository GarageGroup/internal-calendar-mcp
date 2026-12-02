using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace GarageGroup.Internal.Calendar.Mcp;

// The repetition of a meeting series as the model passes it
internal sealed record class MeetingRecurrenceRequest(
    string? Repeat,
    IReadOnlyCollection<string>? Days,
    int? Interval,
    string? Until,
    int? Count);

internal static class MeetingRecurrence
{
    internal const int MaxCount = 200;

    // A series longer than this is most likely a mistake of the model
    private static readonly TimeSpan MaxDuration = TimeSpan.FromDays(731);

    private static readonly string[] Weekdays = ["monday", "tuesday", "wednesday", "thursday", "friday"];

    internal static readonly IReadOnlyCollection<string> Repeats = ["daily", "weekdays", "weekly", "monthly"];

    // Returns the Graph recurrence or null for a single meeting. The start is the local start of the first meeting
    internal static GraphRecurrence? Parse(
        MeetingRecurrenceRequest request, DateTime localStart, string recurrenceTimeZone, bool checkStartDay = true)
    {
        var repeat = request.Repeat?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(repeat))
        {
            return request.Days is { Count: > 0 } || request.Interval is not null || string.IsNullOrWhiteSpace(request.Until) is false || request.Count is not null
                ? throw new CalendarRequestException("'repeat' must be specified for a series of meetings.")
                : null;
        }

        var interval = request.Interval ?? 1;
        if (interval is < 1 or > 99)
        {
            throw new CalendarRequestException("'repeatInterval' must be from 1 to 99.");
        }

        var startDay = localStart.DayOfWeek.ToString().ToLowerInvariant();
        var startDate = DateOnly.FromDateTime(localStart);

        var pattern = repeat switch
        {
            "daily" => new GraphRecurrencePattern("daily", interval),
            "weekdays" => new GraphRecurrencePattern("weekly", interval)
            {
                DaysOfWeek = [.. Weekdays],
                FirstDayOfWeek = "monday"
            },
            "weekly" => new GraphRecurrencePattern("weekly", interval)
            {
                DaysOfWeek = ParseDays(request.Days, startDay),
                FirstDayOfWeek = "monday"
            },
            "monthly" => new GraphRecurrencePattern("absoluteMonthly", interval)
            {
                DayOfMonth = localStart.Day
            },
            _ => throw new CalendarRequestException($"'repeat' must be one of: {string.Join(", ", Repeats)}.")
        };

        // The first meeting must be one of the meetings of the series, otherwise Outlook moves the series
        if (checkStartDay && pattern.DaysOfWeek is { } days && days.Contains(startDay) is false)
        {
            throw new CalendarRequestException(
                $"'start' falls on {startDay}, but the series repeats on {string.Join(", ", days)}. Start the series on one of these days.");
        }

        return new(pattern, ParseRange(request, startDate, recurrenceTimeZone));
    }

    private static List<string> ParseDays(IReadOnlyCollection<string>? days, string startDay)
    {
        if (days is null || days.Count is 0)
        {
            return [startDay];
        }

        var result = new List<string>();
        foreach (var day in days)
        {
            var value = day?.Trim().ToLowerInvariant();
            if (Enum.TryParse<DayOfWeek>(value, ignoreCase: true, out var parsed) is false || int.TryParse(value, out _))
            {
                throw new CalendarRequestException($"'{day}' is not a day of the week. Use monday, tuesday, ..., sunday.");
            }

            var name = parsed.ToString().ToLowerInvariant();
            if (result.Contains(name) is false)
            {
                result.Add(name);
            }
        }

        return result;
    }

    private static GraphRecurrenceRange ParseRange(MeetingRecurrenceRequest request, DateOnly startDate, string recurrenceTimeZone)
    {
        var hasUntil = string.IsNullOrWhiteSpace(request.Until) is false;

        if (hasUntil && request.Count is not null)
        {
            throw new CalendarRequestException("Pass either 'repeatUntil' or 'repeatCount', not both.");
        }

        var start = startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        if (request.Count is int count)
        {
            return count is < 1 or > MaxCount
                ? throw new CalendarRequestException($"'repeatCount' must be from 1 to {MaxCount}.")
                : new GraphRecurrenceRange("numbered", start, recurrenceTimeZone) { NumberOfOccurrences = count };
        }

        if (hasUntil is false)
        {
            throw new CalendarRequestException("A series must end: pass 'repeatUntil' or 'repeatCount'.");
        }

        if (DateOnly.TryParseExact(request.Until!.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) is false)
        {
            throw new CalendarRequestException("'repeatUntil' must be a date in the format YYYY-MM-DD.");
        }

        if (until < startDate)
        {
            throw new CalendarRequestException("'repeatUntil' must not be earlier than the start of the series.");
        }

        if (until.DayNumber - startDate.DayNumber > MaxDuration.TotalDays)
        {
            throw new CalendarRequestException("A series must not be longer than two years.");
        }

        return new("endDate", start, recurrenceTimeZone) { EndDate = until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
    }
}
