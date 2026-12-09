using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Calendar.Mcp;

partial class CalendarService
{
    private const int MaxScheduleDays = 31;

    private const int MaxSchedulePeople = 20;

    private const int DefaultSlotMinutes = 30;

    private const int MinSlotMinutes = 5;

    private const int MaxSlotMinutes = 24 * 60;

    // A long period has many free intervals: the first ones are enough to offer a time
    private const int MaxFreeSlotCount = 50;

    internal const string FreeStatus = "free";

    internal const string UnknownStatus = "unknown";

    // The statuses from the weakest to the strongest: the status of a person within a period is the strongest one
    private static readonly string[] StatusOrder = [FreeStatus, "workingElsewhere", "tentative", "busy", "oof"];

    // When people are not free within a period and when all of them are free at once
    internal async ValueTask<ScheduleResult> GetScheduleAsync(ScheduleRequest request, CancellationToken cancellationToken)
    {
        var graphToken = await GetGraphTokenAsync(cancellationToken).ConfigureAwait(false);

        var requestZone = ParseTimeZone(request.TimeZone);
        var fromUtc = ParseTime(request.From, "from", requestZone);
        var toUtc = ParseTime(request.To, "to", requestZone);

        if (toUtc <= fromUtc)
        {
            throw new CalendarRequestException("'to' must be later than 'from'.");
        }

        if (toUtc - fromUtc > TimeSpan.FromDays(MaxScheduleDays))
        {
            throw new CalendarRequestException($"The period must not be longer than {MaxScheduleDays} days. Split it into shorter periods.");
        }

        var slotMinutes = request.Duration ?? DefaultSlotMinutes;
        if (slotMinutes is < MinSlotMinutes or > MaxSlotMinutes)
        {
            throw new CalendarRequestException($"'duration' must be from {MinSlotMinutes} to {MaxSlotMinutes} minutes.");
        }

        var addresses = ParseScheduleAddresses(request.People);
        var schedules = await CallGraphAsync(
            () => graphApi.GetScheduleAsync(graphToken, addresses, fromUtc, toUtc, cancellationToken)).ConfigureAwait(false);

        var userEmail = userTokenAccessor.GetUserEmail();
        var period = new TimeRange(fromUtc, toUtc);

        var people = new List<SchedulePerson>(addresses.Count);
        List<TimeRange> commonFree = [period];
        var hasKnownSchedule = false;

        foreach (var address in addresses)
        {
            var schedule = schedules.FirstOrDefault(value => string.Equals(value.ScheduleId?.Trim(), address, StringComparison.OrdinalIgnoreCase));
            var isUser = string.Equals(address, userEmail, StringComparison.OrdinalIgnoreCase);

            if (schedule is null || schedule.Error is not null)
            {
                // The reason of Microsoft Graph is technical: the model gets what to tell the user
                people.Add(new(address, isUser, UnknownStatus, WorkingHours: null, Items: [])
                {
                    Error = "The schedule of this person is not available."
                });
                continue;
            }

            var items = ReadItems(schedule, period);
            var workingZone = FindWorkingZone(schedule.WorkingHours);
            var working = GetWorkingRanges(schedule.WorkingHours, workingZone, period);

            hasKnownSchedule = true;
            commonFree = Intersect(commonFree, Subtract(working, [.. items.Select(static item => item.Range)]));

            people.Add(
                new(
                    Email: address,
                    IsUser: isUser,
                    Status: items.Select(static item => item.Status).DefaultIfEmpty(FreeStatus).MaxBy(static status => Array.IndexOf(StatusOrder, status))!,
                    WorkingHours: ToWorkingHours(schedule.WorkingHours, workingZone, fromUtc),
                    Items: [.. items.Select(item => new ScheduleItem(
                        CalendarTime.Format(item.Range.Start, zone), CalendarTime.Format(item.Range.End, zone), item.Status, item.Subject))]));
        }

        var minLength = TimeSpan.FromMinutes(slotMinutes);

        return new(
            TimeZone: zone.Id,
            People: people,
            FreeSlots: hasKnownSchedule
                ? [.. commonFree
                    .Where(range => range.End - range.Start >= minLength)
                    .Take(MaxFreeSlotCount)
                    .Select(range => new ScheduleSlot(CalendarTime.Format(range.Start, zone), CalendarTime.Format(range.End, zone)))]
                : []);
    }

    private List<string> ParseScheduleAddresses(IReadOnlyCollection<string>? people)
    {
        if (people is null || people.Count is 0)
        {
            throw new CalendarRequestException("'people' must have at least one email address, or 'me' for the user.");
        }

        if (people.Count > MaxSchedulePeople)
        {
            throw new CalendarRequestException($"The schedule may be requested for at most {MaxSchedulePeople} people at once.");
        }

        var result = new List<string>(people.Count);
        foreach (var person in people)
        {
            var address = ParseAddress(person);
            if (result.Contains(address, StringComparer.OrdinalIgnoreCase) is false)
            {
                result.Add(address);
            }
        }

        return result;
    }

    // The time that is not free, within the period and in the order of its start. An interval marked as free takes no time
    private static List<(TimeRange Range, string Status, string? Subject)> ReadItems(GraphSchedule schedule, TimeRange period)
    {
        var result = new List<(TimeRange Range, string Status, string? Subject)>();

        foreach (var item in schedule.ScheduleItems ?? [])
        {
            var status = Array.Find(StatusOrder, status => string.Equals(status, item.Status?.Trim(), StringComparison.OrdinalIgnoreCase));
            var start = ParseScheduleTime(item.Start);
            var end = ParseScheduleTime(item.End);

            if (status is null or FreeStatus || start is null || end is null || end <= period.Start || start >= period.End || end <= start)
            {
                continue;
            }

            var subject = item.IsPrivate ? null : NullIfEmpty(item.Subject?.Trim());
            result.Add((new(Max(start.Value, period.Start), Min(end.Value, period.End)), status, subject));
        }

        return [.. result.OrderBy(static item => item.Range.Start)];
    }

    // The time is requested in UTC. Another zone is converted, should Microsoft Graph return the time in it
    private static DateTime? ParseScheduleTime(GraphDateTime? value)
    {
        if (value is null || string.IsNullOrWhiteSpace(value.TimeZone) || value.TimeZone.Trim() is "UTC")
        {
            return CalendarTime.ParseGraphUtc(value);
        }

        if (TimeZoneInfo.TryFindSystemTimeZoneById(value.TimeZone.Trim(), out var itemZone) is false ||
            DateTime.TryParse(value.DateTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) is false)
        {
            return null;
        }

        return ToUtcOrNull(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), itemZone);
    }

    // The working hours are set in the time zone of the mailbox. A zone without a known name is taken as the zone of the user
    private TimeZoneInfo FindWorkingZone(GraphWorkingHours? workingHours)
        =>
        workingHours?.TimeZone?.Name?.Trim() is { Length: > 0 } name && TimeZoneInfo.TryFindSystemTimeZoneById(name, out var workingZone)
            ? workingZone
            : zone;

    // The working time of a person within the period. Without working hours the whole period is taken:
    // the time is then limited only by the working hours of the other people
    private static List<TimeRange> GetWorkingRanges(GraphWorkingHours? workingHours, TimeZoneInfo workingZone, TimeRange period)
    {
        if (TryReadWorkingHours(workingHours, out var days, out var startTime, out var endTime) is false)
        {
            return [period];
        }

        var result = new List<TimeRange>();
        var firstDate = TimeZoneInfo.ConvertTimeFromUtc(period.Start, workingZone).Date.AddDays(-1);
        var lastDate = TimeZoneInfo.ConvertTimeFromUtc(period.End, workingZone).Date;

        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            if (days.Contains(date.DayOfWeek) is false)
            {
                continue;
            }

            // Working hours over midnight end on the next day
            var start = ToUtcOrNull(date + startTime, workingZone);
            var end = ToUtcOrNull(date + endTime + (endTime <= startTime ? TimeSpan.FromDays(1) : TimeSpan.Zero), workingZone);

            if (start is null || end is null || end <= period.Start || start >= period.End)
            {
                continue;
            }

            result.Add(new(Max(start.Value, period.Start), Min(end.Value, period.End)));
        }

        return result;
    }

    private static bool TryReadWorkingHours(
        GraphWorkingHours? workingHours, out HashSet<DayOfWeek> days, out TimeSpan startTime, out TimeSpan endTime)
    {
        days = [];
        startTime = default;
        endTime = default;

        foreach (var day in workingHours?.DaysOfWeek ?? [])
        {
            if (Enum.TryParse<DayOfWeek>(day?.Trim(), ignoreCase: true, out var parsed))
            {
                days.Add(parsed);
            }
        }

        return days.Count > 0 &&
            TimeSpan.TryParse(workingHours?.StartTime, CultureInfo.InvariantCulture, out startTime) &&
            TimeSpan.TryParse(workingHours?.EndTime, CultureInfo.InvariantCulture, out endTime);
    }

    // The working hours as the user sees them: the time of day in the time zone of the user on the first day of the period
    private ScheduleWorkingHours? ToWorkingHours(GraphWorkingHours? workingHours, TimeZoneInfo workingZone, DateTime fromUtc)
    {
        if (TryReadWorkingHours(workingHours, out var days, out var startTime, out var endTime) is false)
        {
            return null;
        }

        var date = TimeZoneInfo.ConvertTimeFromUtc(fromUtc, workingZone).Date;
        var start = ToUtcOrNull(date + startTime, workingZone);
        var end = ToUtcOrNull(date + endTime, workingZone);

        if (start is null || end is null)
        {
            return null;
        }

        return new(
            Days: [.. days.Order().Select(static day => day.ToString().ToLowerInvariant())],
            Start: TimeZoneInfo.ConvertTimeFromUtc(start.Value, zone).ToString("HH:mm", CultureInfo.InvariantCulture),
            End: TimeZoneInfo.ConvertTimeFromUtc(end.Value, zone).ToString("HH:mm", CultureInfo.InvariantCulture));
    }

    // A time the clocks skip when they are moved forward does not exist in the zone
    private static DateTime? ToUtcOrNull(DateTime local, TimeZoneInfo timeZone)
        =>
        timeZone.IsInvalidTime(local) ? null : TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), timeZone);

    private static DateTime Max(DateTime left, DateTime right)
        =>
        left > right ? left : right;

    private static DateTime Min(DateTime left, DateTime right)
        =>
        left < right ? left : right;

    // The parts of the ranges that none of the taken ranges covers
    internal static List<TimeRange> Subtract(IReadOnlyList<TimeRange> ranges, IReadOnlyList<TimeRange> taken)
    {
        var result = new List<TimeRange>();
        var ordered = taken.OrderBy(static range => range.Start).ToArray();

        foreach (var range in ranges.OrderBy(static range => range.Start))
        {
            var start = range.Start;
            foreach (var item in ordered)
            {
                if (item.End <= start || item.Start >= range.End)
                {
                    continue;
                }

                if (item.Start > start)
                {
                    result.Add(new(start, item.Start));
                }

                start = Max(start, item.End);
            }

            if (start < range.End)
            {
                result.Add(new(start, range.End));
            }
        }

        return result;
    }

    // The time that both lists of ranges cover. The ranges of each list do not overlap
    internal static List<TimeRange> Intersect(IReadOnlyList<TimeRange> left, IReadOnlyList<TimeRange> right)
    {
        var result = new List<TimeRange>();

        foreach (var first in left)
        {
            foreach (var second in right)
            {
                var start = Max(first.Start, second.Start);
                var end = Min(first.End, second.End);

                if (start < end)
                {
                    result.Add(new(start, end));
                }
            }
        }

        return [.. result.OrderBy(static range => range.Start)];
    }
}

// A range of time in UTC
internal readonly record struct TimeRange(DateTime Start, DateTime End);

internal sealed record class ScheduleRequest(IReadOnlyCollection<string>? People, string? From, string? To, int? Duration, string? TimeZone);

// FreeSlots: the time within the period when every person with a known schedule is free and in the working hours
internal sealed record class ScheduleResult(string TimeZone, IReadOnlyList<SchedulePerson> People, IReadOnlyList<ScheduleSlot> FreeSlots);

// Status is the strongest status of the person within the whole period: free, workingElsewhere, tentative, busy, oof or unknown
internal sealed record class SchedulePerson(
    string Email, bool IsUser, string Status, ScheduleWorkingHours? WorkingHours, IReadOnlyList<ScheduleItem> Items)
{
    // Set when the schedule of the person is not available: then the status is unknown
    public string? Error { get; init; }
}

// The working days and the time of day in the time zone of the user
internal sealed record class ScheduleWorkingHours(IReadOnlyList<string> Days, string Start, string End);

// An interval that is not free. The title is set only when the person shares it
internal sealed record class ScheduleItem(string Start, string End, string Status, string? Subject);

internal sealed record class ScheduleSlot(string Start, string End);
