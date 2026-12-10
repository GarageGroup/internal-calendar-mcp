using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Calendar.Mcp;

internal sealed partial class CalendarService(
    IUserTokenAccessor userTokenAccessor,
    IOboTokenClient oboTokenClient,
    IGraphCalendarApi graphApi,
    IUserTimeZoneProvider timeZoneProvider,
    CalendarMcpOption option,
    ILogger<CalendarService> logger)
{
    // The time zone of the user's Outlook. It is read with the first Graph token of the request
    private TimeZoneInfo zone = option.TimeZone;

    private const int MaxSubjectLength = 255;

    private const int MaxDescriptionLength = 4000;

    private const int MaxAttendeeCount = 50;

    internal ValueTask<MeetingList> ListMeetingsAsync(string from, string to, CancellationToken cancellationToken)
        =>
        ListMeetingsAsync(from, to, includeCancelled: false, cancellationToken);

    // A cancelled meeting is left out unless asked for: it did not take place, so it is neither shown nor booked
    internal async ValueTask<MeetingList> ListMeetingsAsync(string from, string to, bool includeCancelled, CancellationToken cancellationToken)
    {
        var graphToken = await GetGraphTokenAsync(cancellationToken).ConfigureAwait(false);

        var fromUtc = ParseTime(from, nameof(from));
        var toUtc = ParseTime(to, nameof(to));

        if (toUtc <= fromUtc)
        {
            throw new CalendarRequestException("'to' must be later than 'from'.");
        }

        if (toUtc - fromUtc > TimeSpan.FromDays(option.MaxListDays))
        {
            throw new CalendarRequestException($"The period must not be longer than {option.MaxListDays} days. Split it into shorter periods.");
        }

        var page = await CallGraphAsync(
            () => graphApi.GetEventsAsync(graphToken, fromUtc, toUtc, option.MaxListCount, cancellationToken)).ConfigureAwait(false);

        // A long list keeps only what is needed to see the schedule and to book the time: the model context is limited
        var meetings = page.Value.Where(value => includeCancelled || value.IsCancelled is false).Select(ToMeeting).ToArray();
        var isCompact = meetings.Length > option.CompactListThreshold;

        return new(
            TimeZone: zone.Id,
            Meetings: isCompact ? meetings.Select(ToCompact).ToArray() : meetings,
            HasMore: string.IsNullOrEmpty(page.NextLink) is false)
        {
            IsCompact = isCompact
        };
    }

    internal async ValueTask<Meeting> CreateMeetingAsync(MeetingCreateRequest request, CancellationToken cancellationToken)
    {
        var graphToken = await GetGraphTokenAsync(cancellationToken).ConfigureAwait(false);

        var subject = request.Subject?.Trim();
        if (string.IsNullOrEmpty(subject))
        {
            throw new CalendarRequestException("'subject' must be specified.");
        }

        if (subject.Length > MaxSubjectLength)
        {
            throw new CalendarRequestException($"'subject' must not be longer than {MaxSubjectLength} characters.");
        }

        // A meeting in a time zone the user named is saved in that zone: a series keeps its time there over the year
        var meetingZone = ParseTimeZone(request.TimeZone);
        var startUtc = ParseTime(request.Start, "start", meetingZone);
        var endUtc = ParseTime(request.End, "end", meetingZone);

        if (endUtc <= startUtc)
        {
            throw new CalendarRequestException("'end' must be later than 'start'.");
        }

        var description = request.Description?.Trim();
        if (description?.Length > MaxDescriptionLength)
        {
            throw new CalendarRequestException($"'description' must not be longer than {MaxDescriptionLength} characters.");
        }

        var attendees = ParseAttendees(request.Attendees);
        var location = request.Location?.Trim();
        var project = ParseProject(request.ProjectId, request.ProjectType, request.ProjectName);
        var timesheetComment = ParseTimesheetComment(request.TimesheetComment);

        // The project is also written as a line of the text, so people see it in Outlook. A line the model passed is not repeated
        description = project is null ? description : RemoveLine(description, project.TextLine);
        var text = project is null
            ? description
            : string.IsNullOrEmpty(description) ? project.TextLine : description + "\n\n" + project.TextLine;

        // The meeting is saved in the time zone of the calendar, so a series keeps its local time over the year.
        // If the zone has no Windows name, the meeting is saved in UTC
        var windowsTimeZone = CalendarTime.GetWindowsId(meetingZone);
        var localStart = TimeZoneInfo.ConvertTimeFromUtc(startUtc, meetingZone);
        var localEnd = TimeZoneInfo.ConvertTimeFromUtc(endUtc, meetingZone);

        var recurrence = MeetingRecurrence.Parse(
            new(request.Repeat, request.RepeatDays, request.RepeatInterval, request.RepeatUntil, request.RepeatCount, request.RepeatWeekOfMonth),
            localStart,
            windowsTimeZone ?? "UTC");

        var graphRequest = new GraphEventCreate
        {
            Subject = subject,
            Start = windowsTimeZone is null ? new(GraphCalendarApi.FormatUtc(startUtc), "UTC") : new(GraphCalendarApi.FormatUtc(localStart), windowsTimeZone),
            End = windowsTimeZone is null ? new(GraphCalendarApi.FormatUtc(endUtc), "UTC") : new(GraphCalendarApi.FormatUtc(localEnd), windowsTimeZone),
            Recurrence = recurrence,
            Body = string.IsNullOrEmpty(text) ? null : new("text", text),
            Location = string.IsNullOrEmpty(location) ? null : new(location),
            Attendees = attendees.Count is 0 ? null : attendees,
            IsOnlineMeeting = request.IsOnlineMeeting,
            OnlineMeetingProvider = request.IsOnlineMeeting ? "teamsForBusiness" : null,
            SingleValueExtendedProperties = JoinProperties(project?.ToExtendedProperties(), timesheetComment)
        };

        var created = await CallGraphAsync(() => graphApi.CreateEventAsync(graphToken, graphRequest, cancellationToken)).ConfigureAwait(false);

        // Microsoft Graph does not return extended properties of a created event: the saved project is the requested one.
        // The created event is returned in its own time zone, so its time is taken from the request
        return ToMeeting(created) with
        {
            Start = CalendarTime.Format(startUtc, zone),
            End = CalendarTime.Format(endUtc, zone),
            Project = project,
            TimesheetComment = timesheetComment,
            IsRecurring = recurrence is not null
        };
    }

    // An empty comment is no comment
    private static string? ParseTimesheetComment(string? value)
    {
        var comment = value?.Trim();
        if (string.IsNullOrEmpty(comment))
        {
            return null;
        }

        return comment.Length > MeetingProject.MaxTimesheetCommentLength
            ? throw new CalendarRequestException($"'timesheetComment' must not be longer than {MeetingProject.MaxTimesheetCommentLength} characters.")
            : comment;
    }

    private static List<GraphExtendedProperty>? JoinProperties(List<GraphExtendedProperty>? properties, string? timesheetComment)
    {
        if (timesheetComment is null)
        {
            return properties;
        }

        return [.. properties ?? [], new(MeetingProject.TimesheetCommentPropertyId, timesheetComment)];
    }

    // A project is optional, but its identifier, type and name come together from the Timesheet search results
    private static MeetingProject? ParseProject(string? projectId, string? projectType, string? projectName)
    {
        var id = projectId?.Trim();
        var name = projectName?.Trim();

        if (string.IsNullOrEmpty(id) && string.IsNullOrWhiteSpace(projectType) && string.IsNullOrEmpty(name))
        {
            return null;
        }

        if (Guid.TryParse(id, out var guid) is false)
        {
            throw new CalendarRequestException(
                "'projectId' must be the identifier of a project, an opportunity, a lead or an incident from the Timesheet search results.");
        }

        var type = MeetingProject.NormalizeType(projectType)
            ?? throw new CalendarRequestException($"'projectType' must be one of: {string.Join(", ", MeetingProject.Types)}.");

        if (string.IsNullOrEmpty(name))
        {
            throw new CalendarRequestException("'projectName' must be specified together with 'projectId'.");
        }

        if (name.Length > MeetingProject.MaxNameLength)
        {
            throw new CalendarRequestException($"'projectName' must not be longer than {MeetingProject.MaxNameLength} characters.");
        }

        return new(guid.ToString(), type, name);
    }

    private DateTime ParseTime(string? value, string name)
        =>
        ParseTime(value, name, zone);

    private static DateTime ParseTime(string? value, string name, TimeZoneInfo timeZone)
        =>
        CalendarTime.TryParseToUtc(value, timeZone, out var utc)
            ? utc
            : throw new CalendarRequestException($"'{name}' must be a date and time in the ISO 8601 format, for example 2026-12-01T10:00:00+03:00.");

    private List<GraphAttendee> ParseAttendees(IReadOnlyCollection<string>? attendees)
    {
        var result = new List<GraphAttendee>();
        if (attendees is null)
        {
            return result;
        }

        if (attendees.Count > MaxAttendeeCount)
        {
            throw new CalendarRequestException($"A meeting may have at most {MaxAttendeeCount} attendees.");
        }

        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var attendee in attendees)
        {
            var address = ParseAddress(attendee);
            if (addresses.Add(address))
            {
                result.Add(new(new(address), "required"));
            }
        }

        return result;
    }

    // An email address, or 'me' for the user: the address of the user is taken from the token, not from the model
    private string ParseAddress(string? attendee)
    {
        var value = attendee?.Trim();

        if (string.Equals(value, MeKeyword, StringComparison.OrdinalIgnoreCase))
        {
            return userTokenAccessor.GetUserEmail()
                ?? throw new CalendarRequestException("The address of the user is unknown. Ask the user for it.");
        }

        if (string.IsNullOrEmpty(value) || MailAddress.TryCreate(value, out var address) is false || address.Address != value)
        {
            throw new CalendarRequestException(
                $"'{attendee}' is not an email address. Attendees must be email addresses: find them with find_people, or 'me' for the user.");
        }

        return address.Address;
    }

    internal const string MeKeyword = "me";

    private async ValueTask<string> GetGraphTokenAsync(CancellationToken cancellationToken)
    {
        try
        {
            var graphToken = await oboTokenClient.GetGraphTokenAsync(userTokenAccessor.GetUserToken(), cancellationToken).ConfigureAwait(false);
            zone = await timeZoneProvider.GetAsync(graphToken, userTokenAccessor.GetUserEmail(), cancellationToken).ConfigureAwait(false);
            return graphToken;
        }
        catch (OboTokenException exception)
        {
            logger.LogError(exception, "The user token could not be exchanged for a Microsoft Graph token");
            throw new CalendarRequestException(
                "Access to the calendar of the user could not be obtained. The administrator must grant the calendar permission to the bot.");
        }
    }

    private async ValueTask<T> CallGraphAsync<T>(Func<ValueTask<T>> call)
    {
        try
        {
            return await call.Invoke().ConfigureAwait(false);
        }
        catch (GraphApiException exception) when (exception.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // The same answer comes for the calendar and for the directory of people, so the message names neither
            logger.LogWarning(exception, "Microsoft Graph has denied access");
            throw new CalendarRequestException(
                "Microsoft 365 has denied access to this data. Tell the user that the operation is not available and do not retry it.");
        }
        catch (GraphApiException exception) when (exception.StatusCode is HttpStatusCode.NotFound)
        {
            logger.LogWarning(exception, "Microsoft Graph has not found the calendar item");
            throw new CalendarRequestException("The meeting is not found. Read the meetings again with list_meetings and take its id from there.");
        }
        catch (GraphApiException exception) when (exception.StatusCode is HttpStatusCode.BadRequest)
        {
            // A bad request is caused by the arguments of the model, so the reason is returned to the model
            logger.LogWarning(exception, "Microsoft Graph has rejected the calendar request");
            throw new CalendarRequestException(exception.Message);
        }
        catch (GraphApiException exception) when (exception.StatusCode is HttpStatusCode.TooManyRequests)
        {
            // The request has been retried already, so the model must not repeat it at once
            logger.LogWarning(exception, "Microsoft Graph has throttled the request and the retries have not helped");
            throw new CalendarRequestException(ThrottledMessage);
        }
        catch (GraphApiException exception)
        {
            logger.LogError(exception, "Microsoft Graph has failed with the status {status}", (int)exception.StatusCode);
            throw;
        }
    }

    internal const string ThrottledMessage =
        "Microsoft 365 is limiting the requests to the mailbox of the user right now. This operation has NOT been done. " +
        "Do not call it again in this answer. Tell the user that it was not done and can be repeated in a minute.";

    private Meeting ToMeeting(GraphEvent value)
    {
        var start = CalendarTime.ParseGraphUtc(value.Start);
        var end = CalendarTime.ParseGraphUtc(value.End);

        // The user is not listed among the people of the meeting: the agent talks to them
        var userEmail = userTokenAccessor.GetUserEmail();
        // Outlook knows the organizer even when the address of the organizer is another alias of the user
        var isOrganizer = value.IsOrganizer ?? IsUser(value.Organizer?.EmailAddress, userEmail);

        // The place of an online meeting is only the name of Teams, it says nothing new
        var location = value.IsOnlineMeeting && value.Location?.DisplayName?.Contains("Teams", StringComparison.OrdinalIgnoreCase) is true
            ? null
            : NullIfEmpty(value.Location?.DisplayName?.Trim());

        return new(
            Id: value.Id.OrEmpty(),
            Subject: value.IsCancelled ? NormalizeSubject(value.Subject) : value.Subject.OrEmpty(),
            Start: start is null ? string.Empty : CalendarTime.Format(start.Value, zone),
            End: end is null ? string.Empty : CalendarTime.Format(end.Value, zone),
            IsAllDay: value.IsAllDay,
            IsCancelled: value.IsCancelled,
            Location: location,
            Organizer: isOrganizer ? null : FormatPerson(value.Organizer?.EmailAddress),
            Attendees: value.Attendees?
                .Where(attendee => IsUser(attendee.EmailAddress, userEmail) is false)
                .Select(static attendee => new MeetingAttendee(
                    FormatPerson(attendee.EmailAddress).OrEmpty(), NullIfEmpty(attendee.Status?.Response)))
                .ToArray() ?? [],
            IsOnlineMeeting: value.IsOnlineMeeting,
            JoinUrl: NullIfEmpty(value.OnlineMeeting?.JoinUrl),
            Description: MeetingText.WithoutTeamsBlock(value.BodyPreview),
            WebLink: NullIfEmpty(value.WebLink))
        {
            Project = MeetingProject.FromExtendedProperties(value.SingleValueExtendedProperties),
            TimesheetComment = MeetingProject.ReadTimesheetComment(value.SingleValueExtendedProperties),
            IsRecurring = value.Type is "occurrence" or "exception" or "seriesMaster",
            IsOrganizer = isOrganizer
        };
    }

    private static bool IsUser(GraphEmailAddress? person, string? userEmail)
        =>
        string.IsNullOrEmpty(userEmail) is false &&
        string.Equals(person?.Address?.Trim(), userEmail, StringComparison.OrdinalIgnoreCase);

    private static Meeting ToCompact(Meeting meeting)
        =>
        meeting with
        {
            Location = null,
            Organizer = null,
            Attendees = null,
            JoinUrl = null,
            Description = null,
            WebLink = null
        };

    private static string? FormatPerson(GraphEmailAddress? value)
    {
        if (value is null)
        {
            return null;
        }

        // A person is shown by the name: the address is used only when the name is unknown
        var name = value.Name?.Trim();
        return string.IsNullOrEmpty(name) ? NullIfEmpty(value.Address?.Trim()) : name;
    }

    private static string? NullIfEmpty(string? value)
        =>
        string.IsNullOrEmpty(value) ? null : value;
}

partial class CalendarService
{
    // The time zone the user named by its IANA or Windows name; without it the time zone of the user's Outlook
    private TimeZoneInfo ParseTimeZone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return zone;
        }

        return TimeZoneInfo.TryFindSystemTimeZoneById(value.Trim(), out var timeZone)
            ? timeZone
            : throw new CalendarRequestException($"'{value}' is not a time zone. Use a name such as Europe/Moscow or Asia/Jerusalem.");
    }
}

// The message is returned to the model, so it must never contain tokens or internal details
internal sealed class CalendarRequestException(string message) : Exception(message);

internal sealed record class MeetingCreateRequest(
    string? Subject,
    string? Start,
    string? End,
    IReadOnlyCollection<string>? Attendees,
    string? Description,
    string? Location,
    bool IsOnlineMeeting)
{
    public string? ProjectId { get; init; }

    public string? ProjectType { get; init; }

    public string? ProjectName { get; init; }

    public string? TimesheetComment { get; init; }

    public string? TimeZone { get; init; }

    public string? Repeat { get; init; }

    public IReadOnlyCollection<string>? RepeatDays { get; init; }

    public int? RepeatInterval { get; init; }

    public string? RepeatWeekOfMonth { get; init; }

    public string? RepeatUntil { get; init; }

    public int? RepeatCount { get; init; }
}

internal sealed record class MeetingList(string TimeZone, IReadOnlyList<Meeting> Meetings, bool HasMore)
{
    // True when the meetings have no attendees, place, text and links because there are too many of them
    public bool IsCompact { get; init; }
}

internal sealed record class Meeting(
    string Id,
    string Subject,
    string Start,
    string End,
    bool IsAllDay,
    bool IsCancelled,
    string? Location,
    string? Organizer,
    IReadOnlyList<MeetingAttendee>? Attendees,
    bool IsOnlineMeeting,
    string? JoinUrl,
    string? Description,
    string? WebLink)
{
    // The project, opportunity, lead or incident saved in the meeting by the bot. Null for other meetings
    public MeetingProject? Project { get; init; }

    // The comment the time of the meeting is booked with, if the user has set one
    public string? TimesheetComment { get; init; }

    // True for a meeting of a series
    public bool IsRecurring { get; init; }

    // True when the user organizes the meeting. The user is never listed among the attendees
    public bool IsOrganizer { get; init; }

    // The title with the start in brackets: the bot shows it instead of the id when the user confirms a change
    public string Name
        =>
        Start.Length >= 16 ? $"{Subject} ({Start[..10]} {Start[11..16]})" : Subject;
}

internal sealed record class MeetingAttendee(string Name, string? Response);

internal static class StringExtensions
{
    internal static string OrEmpty(this string? value)
        =>
        value ?? string.Empty;
}
