using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Calendar.Mcp;

partial class CalendarService
{
    private const int MaxDetailsDescriptionLength = 4000;

    // Who the user is in the company: the rules of booking time depend on the department, the manager and the direct reports
    internal async ValueTask<UserProfile> GetMyProfileAsync(CancellationToken cancellationToken)
    {
        var graphToken = await GetGraphTokenAsync(cancellationToken).ConfigureAwait(false);
        var profile = await CallGraphAsync(() => graphApi.GetMyProfileAsync(graphToken, cancellationToken)).ConfigureAwait(false);

        return new(
            Name: profile.Me.DisplayName.OrEmpty(),
            Email: NullIfEmpty(profile.Me.Mail) ?? userTokenAccessor.GetUserEmail().OrEmpty(),
            JobTitle: NullIfEmpty(profile.Me.JobTitle),
            Department: NullIfEmpty(profile.Me.Department),
            Manager: profile.Manager is null ? null : ToPerson(profile.Manager),
            DirectReports: [.. profile.DirectReports.Select(ToPerson)]);
    }

    // Everything about one meeting: the card the user asks for by its time or title
    internal async ValueTask<MeetingDetails> GetMeetingAsync(MeetingLocator locator, CancellationToken cancellationToken)
    {
        var graphToken = await GetGraphTokenAsync(cancellationToken).ConfigureAwait(false);
        var value = await CallGraphAsync(() => FindEventAsync(graphToken, locator, cancellationToken)).ConfigureAwait(false);

        var meeting = ToMeeting(value);
        var userEmail = userTokenAccessor.GetUserEmail();
        var start = CalendarTime.ParseGraphUtc(value.Start);

        // The project has a row of its own in the card: its line in the text is not repeated
        var description = NullIfEmpty(RemoveLine(MeetingText.WithoutTeamsBlock(value.Body?.Content), meeting.Project?.TextLine));

        // A meeting in Telemost, Zoom or another service has its link only in the text: it becomes the link to join
        var joinUrl = meeting.JoinUrl;
        if (joinUrl is null && MeetingText.FindCallLink(description) is string callLink)
        {
            joinUrl = callLink;
            description = MeetingText.WithoutLink(description, callLink);
        }
        if (description?.Length > MaxDetailsDescriptionLength)
        {
            description = description[..MaxDetailsDescriptionLength] + "…";
        }

        // One meeting of a series has no rule of repeating: the rule, the first and the last date are in the series itself
        var recurrence = value.Recurrence;
        if (recurrence is null && string.IsNullOrEmpty(value.SeriesMasterId) is false)
        {
            var master = await CallGraphAsync(() => graphApi.GetEventAsync(graphToken, value.SeriesMasterId, cancellationToken)).ConfigureAwait(false);
            recurrence = master.Recurrence;
        }

        return new(
            Id: meeting.Id,
            Subject: meeting.Subject,
            Start: meeting.Start,
            End: meeting.End,
            TimeZone: zone.Id,
            UtcOffset: start is null ? null : FormatOffset(zone.GetUtcOffset(start.Value)),
            IsAllDay: meeting.IsAllDay,
            IsCancelled: meeting.IsCancelled,
            IsRecurring: meeting.IsRecurring,
            IsOrganizer: meeting.IsOrganizer,
            Organizer: ToPerson(value.Organizer?.EmailAddress),
            // The organizer has a row of its own and does not answer its own meeting, so it is not repeated among the attendees
            Attendees: [.. (value.Attendees ?? []).Where(attendee => IsUser(attendee.EmailAddress, value.Organizer?.EmailAddress?.Address?.Trim()) is false).Select(attendee => new MeetingDetailsAttendee(
                Name: NullIfEmpty(attendee.EmailAddress?.Name?.Trim()) ?? attendee.EmailAddress?.Address?.Trim() ?? string.Empty,
                Email: NullIfEmpty(attendee.EmailAddress?.Address?.Trim()),
                Response: NullIfEmpty(attendee.Status?.Response),
                IsUser: IsUser(attendee.EmailAddress, userEmail)))],
            MyResponse: meeting.IsOrganizer ? null : NullIfEmpty(value.ResponseStatus?.Response),
            Location: meeting.Location,
            IsOnlineMeeting: meeting.IsOnlineMeeting,
            JoinUrl: joinUrl,
            WebLink: meeting.WebLink,
            Description: NullIfEmpty(description))
        {
            Project = meeting.Project,
            TimesheetComment = meeting.TimesheetComment,
            Series = recurrence is null ? null : ToSeries(recurrence),
            Original = ToOriginalTime(value, start)
        };
    }

    // The time in the time zone the meeting was set in, when it is another zone than the user's:
    // a series set in Moscow keeps the Moscow time, and the user sees both. A zone without a known name is not shown
    private OriginalMeetingTime? ToOriginalTime(GraphEvent value, DateTime? start)
    {
        var name = value.OriginalStartTimeZone?.Trim();
        if (start is null || string.IsNullOrEmpty(name) || TimeZoneInfo.TryFindSystemTimeZoneById(name, out var meetingZone) is false ||
            meetingZone.HasSameRules(zone))
        {
            return null;
        }

        var end = CalendarTime.ParseGraphUtc(value.End) ?? start.Value;
        var ianaId = meetingZone.HasIanaId ? meetingZone.Id : TimeZoneInfo.TryConvertWindowsIdToIanaId(meetingZone.Id, out var iana) ? iana : meetingZone.Id;

        return new(
            TimeZone: ianaId,
            UtcOffset: FormatOffset(meetingZone.GetUtcOffset(start.Value)),
            Start: CalendarTime.Format(start.Value, meetingZone),
            End: CalendarTime.Format(end, meetingZone));
    }

    // How the series repeats and when it starts and ends. Without EndDate and Count the series has no end
    private static MeetingSeries ToSeries(GraphRecurrence recurrence)
        =>
        new(
            Repeat: recurrence.Pattern.Type,
            Interval: recurrence.Pattern.Interval,
            DaysOfWeek: recurrence.Pattern.DaysOfWeek,
            DayOfMonth: recurrence.Pattern.DayOfMonth,
            WeekOfMonth: recurrence.Pattern.Type is "relativeMonthly" ? recurrence.Pattern.Index ?? "first" : null,
            StartDate: recurrence.Range.StartDate,
            EndDate: recurrence.Range.Type is "endDate" ? NullIfEmpty(recurrence.Range.EndDate) : null,
            Count: recurrence.Range.Type is "numbered" ? recurrence.Range.NumberOfOccurrences : null);

    // "UTC+3", "UTC+5:30", "UTC-4"
    internal static string FormatOffset(TimeSpan offset)
    {
        var sign = offset < TimeSpan.Zero ? "-" : "+";
        var value = offset.Duration();

        return value.Minutes is 0 ? $"UTC{sign}{value.Hours}" : $"UTC{sign}{value.Hours}:{value.Minutes:00}";
    }

    private static Person ToPerson(GraphUser user)
        =>
        new(
            Name: user.DisplayName?.Trim() ?? user.Mail.OrEmpty(),
            Email: NullIfEmpty(user.Mail?.Trim()) ?? user.UserPrincipalName.OrEmpty(),
            JobTitle: NullIfEmpty(user.JobTitle?.Trim()),
            Department: NullIfEmpty(user.Department?.Trim()));

    private static MeetingPerson? ToPerson(GraphEmailAddress? address)
        =>
        address is null
            ? null
            : new(NullIfEmpty(address.Name?.Trim()) ?? address.Address?.Trim() ?? string.Empty, NullIfEmpty(address.Address?.Trim()));
}

internal sealed record class UserProfile(
    string Name, string Email, string? JobTitle, string? Department, Person? Manager, IReadOnlyList<Person> DirectReports);

internal sealed record class MeetingPerson(string Name, string? Email);

// IsUser marks the user among the attendees: the card shows the answer of the user too
internal sealed record class MeetingDetailsAttendee(string Name, string? Email, string? Response, bool IsUser);

internal sealed record class MeetingDetails(
    string Id,
    string Subject,
    string Start,
    string End,
    string TimeZone,
    string? UtcOffset,
    bool IsAllDay,
    bool IsCancelled,
    bool IsRecurring,
    bool IsOrganizer,
    MeetingPerson? Organizer,
    IReadOnlyList<MeetingDetailsAttendee> Attendees,
    string? MyResponse,
    string? Location,
    bool IsOnlineMeeting,
    string? JoinUrl,
    string? WebLink,
    string? Description)
{
    public MeetingProject? Project { get; init; }

    public string? TimesheetComment { get; init; }

    // Only for a meeting of a series
    public MeetingSeries? Series { get; init; }

    // Only for a meeting set in another time zone than the user's
    public OriginalMeetingTime? Original { get; init; }

    // The title with the start in brackets, as in list_meetings: the bot remembers the meeting and its series by it
    public string Name
        =>
        Start.Length >= 16 ? $"{Subject} ({Start[..10]} {Start[11..16]})" : Subject;
}

// The start and the end of a meeting in the time zone it was set in
internal sealed record class OriginalMeetingTime(string TimeZone, string UtcOffset, string Start, string End);

// Repeat: daily, weekly, absoluteMonthly, relativeMonthly, absoluteYearly or relativeYearly
internal sealed record class MeetingSeries(
    string Repeat, int Interval, IReadOnlyList<string>? DaysOfWeek, int? DayOfMonth, string? WeekOfMonth, string StartDate, string? EndDate, int? Count);
