using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Calendar.Mcp;

partial class CalendarService
{
    private const int MaxPeopleCount = 10;

    internal async ValueTask<IReadOnlyList<Person>> FindPeopleAsync(string? text, CancellationToken cancellationToken)
    {
        var query = text?.Trim();
        if (string.IsNullOrEmpty(query) || query.Length < 2 || query.Length > 100)
        {
            throw new CalendarRequestException("'text' must be from 2 to 100 characters: a first name, a last name or the beginning of an address.");
        }

        var graphToken = await GetGraphTokenAsync(cancellationToken).ConfigureAwait(false);

        // The text as written, then its Latin spellings; when nobody is found by the whole name, by the last name only
        var people = await SearchPeopleAsync(graphToken, GetSpellings(query), cancellationToken).ConfigureAwait(false);

        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (people.Count is 0 && words.Length > 1)
        {
            people = await SearchPeopleAsync(graphToken, GetSpellings(words[^1]), cancellationToken).ConfigureAwait(false);
        }

        // A name in another case ('Яковлеву', 'Петровым') is found by its stem: the search matches the beginning of a word
        var stem = GetStem(words[^1]);
        if (people.Count is 0 && stem is not null)
        {
            people = await SearchPeopleAsync(graphToken, GetSpellings(stem), cancellationToken).ConfigureAwait(false);
        }

        return people;
    }

    private static readonly string[] CaseEndings = ["ой", "ей", "ым", "им", "ом", "ем", "у", "ю", "а", "я", "е", "ы", "и"];

    // The word without its case ending, or null when the word is too short to cut
    internal static string? GetStem(string word)
    {
        if (NameTransliteration.HasCyrillic(word) is false || word.Length < 5)
        {
            return null;
        }

        var ending = Array.Find(CaseEndings, ending => word.EndsWith(ending, StringComparison.OrdinalIgnoreCase));
        return ending is null ? null : word[..^ending.Length];
    }

    private static IReadOnlyList<string> GetSpellings(string text)
        =>
        NameTransliteration.HasCyrillic(text) ? [text, .. NameTransliteration.GetVariants(text)] : [text];

    private async ValueTask<IReadOnlyList<Person>> SearchPeopleAsync(
        string graphToken, IReadOnlyList<string> spellings, CancellationToken cancellationToken)
    {
        var people = new List<Person>();

        foreach (var spelling in spellings)
        {
            var users = await CallGraphAsync(() => graphApi.SearchUsersAsync(graphToken, spelling, MaxPeopleCount, cancellationToken)).ConfigureAwait(false);

            foreach (var user in users.Where(static user => string.IsNullOrWhiteSpace(user.Mail) is false))
            {
                var email = user.Mail!.Trim();
                if (people.Count < MaxPeopleCount && people.Exists(person => string.Equals(person.Email, email, StringComparison.OrdinalIgnoreCase)) is false)
                {
                    people.Add(new(
                        Name: user.DisplayName?.Trim() ?? email,
                        Email: email,
                        JobTitle: NullIfEmpty(user.JobTitle?.Trim()),
                        Department: NullIfEmpty(user.Department?.Trim())));
                }
            }
        }

        return people;
    }

    internal async ValueTask<Meeting> UpdateMeetingAsync(MeetingUpdateRequest request, CancellationToken cancellationToken)
    {
        var graphToken = await GetGraphTokenAsync(cancellationToken).ConfigureAwait(false);
        var target = await GetTargetAsync(
            graphToken, new(request.MeetingId, request.MeetingStart, request.MeetingSubject), request.Scope, cancellationToken).ConfigureAwait(false);

        if (target.Event.IsOrganizer is false)
        {
            throw new CalendarRequestException(
                "Only the organizer can change this meeting. The user can only answer the invitation with respond_meeting.");
        }

        var update = new GraphEventUpdate
        {
            Subject = ParseSubject(request.Subject),
            Location = request.Location is null ? null : new(request.Location.Trim()),
            IsOnlineMeeting = request.IsOnlineMeeting,
            OnlineMeetingProvider = request.IsOnlineMeeting is true ? "teamsForBusiness" : null
        };

        update = target.IsSeries
            ? ChangeSeriesTime(update, target.Event, request)
            : ChangeOccurrenceTime(update, target.Event, request);

        update = ChangeAttendees(update, target.Event, request);
        update = ChangeTextAndProject(update, target.Event, request, out var project);

        // null keeps the comment, an empty text removes it
        var timesheetComment = MeetingProject.ReadTimesheetComment(target.Event.SingleValueExtendedProperties);
        if (request.TimesheetComment is not null)
        {
            timesheetComment = ParseTimesheetComment(request.TimesheetComment);
            update = update with
            {
                SingleValueExtendedProperties =
                [
                    .. update.SingleValueExtendedProperties ?? [],
                    new(MeetingProject.TimesheetCommentPropertyId, timesheetComment ?? string.Empty)
                ]
            };
        }

        if (update == new GraphEventUpdate())
        {
            throw new CalendarRequestException("Nothing to change: pass at least one new value.");
        }

        var updated = await CallGraphAsync(
            () => graphApi.UpdateEventAsync(graphToken, target.Event.Id.OrEmpty(), update, cancellationToken)).ConfigureAwait(false);

        // The answer has the time in the calendar time zone and the project that is saved now
        var meeting = ToMeeting(updated with { Start = null, End = null });
        return meeting with
        {
            Start = FormatGraphTime(updated.Start) ?? FormatGraphTime(target.Event.Start).OrEmpty(),
            End = FormatGraphTime(updated.End) ?? FormatGraphTime(target.Event.End).OrEmpty(),
            Project = project,
            TimesheetComment = timesheetComment,
            IsRecurring = target.IsSeries || meeting.IsRecurring
        };
    }

    internal async ValueTask<MeetingActionResult> CancelMeetingAsync(MeetingActionRequest request, CancellationToken cancellationToken)
    {
        var graphToken = await GetGraphTokenAsync(cancellationToken).ConfigureAwait(false);
        var target = await GetTargetAsync(
            graphToken, new(request.MeetingId, request.MeetingStart, request.MeetingSubject), request.Scope, cancellationToken).ConfigureAwait(false);

        if (target.Event.IsOrganizer is false)
        {
            throw new CalendarRequestException(
                "Only the organizer can cancel this meeting. The user can decline the invitation with respond_meeting instead.");
        }

        // A meeting with other people is cancelled, so they get a notice; a meeting of the user alone is removed
        var userEmail = userTokenAccessor.GetUserEmail();
        var hasOthers = target.Event.Attendees?.Any(attendee => IsUser(attendee.EmailAddress, userEmail) is false) is true;

        var comment = NullIfEmpty(request.Comment?.Trim());
        await CallGraphAsync(
            async () =>
            {
                await graphApi.PostEventActionAsync(
                    graphToken, target.Event.Id.OrEmpty(), hasOthers ? "cancel" : "delete", new() { Comment = comment }, cancellationToken)
                    .ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);

        return new(hasOthers ? "cancelled" : "deleted", target.Event.Subject.OrEmpty(), FormatGraphTime(target.Event.Start).OrEmpty(), target.IsSeries);
    }

    internal async ValueTask<MeetingActionResult> RespondMeetingAsync(
        MeetingActionRequest request, string? response, CancellationToken cancellationToken)
    {
        var action = response?.Trim().ToLowerInvariant() switch
        {
            "accept" => "accept",
            "decline" => "decline",
            "tentative" => "tentativelyAccept",
            _ => throw new CalendarRequestException("'response' must be one of: accept, decline, tentative.")
        };

        var graphToken = await GetGraphTokenAsync(cancellationToken).ConfigureAwait(false);
        var target = await GetTargetAsync(
            graphToken, new(request.MeetingId, request.MeetingStart, request.MeetingSubject), request.Scope, cancellationToken).ConfigureAwait(false);

        if (target.Event.IsOrganizer is true)
        {
            throw new CalendarRequestException("The user organizes this meeting, so there is no invitation to answer.");
        }

        var comment = NullIfEmpty(request.Comment?.Trim());
        await CallGraphAsync(
            async () =>
            {
                await graphApi.PostEventActionAsync(
                    graphToken, target.Event.Id.OrEmpty(), action, new() { Comment = comment, SendResponse = true }, cancellationToken)
                    .ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);

        return new(response!.Trim().ToLowerInvariant(), target.Event.Subject.OrEmpty(), FormatGraphTime(target.Event.Start).OrEmpty(), target.IsSeries);
    }

    // The meeting itself or, for the scope 'series', the series it belongs to
    private async ValueTask<MeetingTarget> GetTargetAsync(string graphToken, MeetingLocator locator, string? scope, CancellationToken cancellationToken)
    {
        var isSeries = scope?.Trim().ToLowerInvariant() switch
        {
            null or "" or "occurrence" => false,
            "series" => true,
            _ => throw new CalendarRequestException("'scope' must be 'occurrence' (this meeting only) or 'series' (the whole series).")
        };

        var meeting = await CallGraphAsync(() => FindEventAsync(graphToken, locator, cancellationToken)).ConfigureAwait(false);

        if (isSeries is false || meeting.Type is "seriesMaster")
        {
            return new(meeting, isSeries || meeting.Type is "seriesMaster");
        }

        if (string.IsNullOrEmpty(meeting.SeriesMasterId))
        {
            throw new CalendarRequestException("The meeting is not a part of a series: use the scope 'occurrence'.");
        }

        var master = await CallGraphAsync(() => graphApi.GetEventAsync(graphToken, meeting.SeriesMasterId, cancellationToken)).ConfigureAwait(false);
        return new(master, true);
    }

    // A single meeting or one meeting of a series is moved by a new start and end. Only a new start keeps the duration
    private GraphEventUpdate ChangeOccurrenceTime(GraphEventUpdate update, GraphEvent meeting, MeetingUpdateRequest request)
    {
        if (request.StartTime is not null || request.EndTime is not null || HasRecurrenceChange(request))
        {
            throw new CalendarRequestException(
                "'startTime', 'endTime' and the repetition are changed only for the whole series: use the scope 'series', or 'start' and 'end' for one meeting.");
        }

        if (request.Start is null && request.End is null)
        {
            return update;
        }

        var oldStart = CalendarTime.ParseGraphUtc(meeting.Start);
        var oldEnd = CalendarTime.ParseGraphUtc(meeting.End);
        var duration = oldStart is not null && oldEnd is not null ? oldEnd.Value - oldStart.Value : TimeSpan.FromMinutes(30);

        var meetingZone = ParseTimeZone(request.TimeZone);
        var startUtc = request.Start is null ? oldStart ?? throw new CalendarRequestException("'start' must be specified.") : ParseTime(request.Start, "start", meetingZone);
        var endUtc = request.End is null ? startUtc + duration : ParseTime(request.End, "end", meetingZone);

        if (endUtc <= startUtc)
        {
            throw new CalendarRequestException("'end' must be later than 'start'.");
        }

        return update with { Start = ToGraphTime(startUtc, meetingZone), End = ToGraphTime(endUtc, meetingZone) };
    }

    // A series keeps its days: its meetings get a new time of day, other days of the week or another end
    private GraphEventUpdate ChangeSeriesTime(GraphEventUpdate update, GraphEvent master, MeetingUpdateRequest request)
    {
        if (request.Start is not null || request.End is not null)
        {
            throw new CalendarRequestException(
                "A series is moved with 'startTime' and 'endTime' (HH:mm) and 'repeatDays'; 'start' and 'end' are for one meeting.");
        }

        // A time zone the user named becomes the zone of the series: the new time of day is the time there over the year
        var seriesZone = ParseTimeZone(request.TimeZone);
        var hasZone = string.IsNullOrWhiteSpace(request.TimeZone) is false;

        if (request.StartTime is not null || request.EndTime is not null || hasZone)
        {
            var startUtc = CalendarTime.ParseGraphUtc(master.Start) ?? throw new CalendarRequestException("The series has no start.");
            var oldStart = TimeZoneInfo.ConvertTimeFromUtc(startUtc, seriesZone);
            var oldEnd = TimeZoneInfo.ConvertTimeFromUtc(CalendarTime.ParseGraphUtc(master.End) ?? startUtc, seriesZone);

            var startTime = request.StartTime is null ? TimeOnly.FromDateTime(oldStart) : ParseTimeOfDay(request.StartTime, "startTime");
            var newStart = oldStart.Date + startTime.ToTimeSpan();
            var newEnd = request.EndTime is null ? newStart + (oldEnd - oldStart) : oldStart.Date + ParseTimeOfDay(request.EndTime, "endTime").ToTimeSpan();

            if (newEnd <= newStart)
            {
                throw new CalendarRequestException("'endTime' must be later than 'startTime'.");
            }

            update = update with
            {
                Start = ToGraphTime(TimeZoneInfo.ConvertTimeToUtc(newStart, seriesZone), seriesZone),
                End = ToGraphTime(TimeZoneInfo.ConvertTimeToUtc(newEnd, seriesZone), seriesZone)
            };
        }

        if (HasRecurrenceChange(request) is false && hasZone is false)
        {
            return update;
        }

        var recurrence = master.Recurrence ?? throw new CalendarRequestException("The series has no repetition to change.");
        var pattern = recurrence.Pattern;
        var range = hasZone ? recurrence.Range with { RecurrenceTimeZone = CalendarTime.GetWindowsId(seriesZone) ?? "UTC" } : recurrence.Range;

        var startOfSeries = DateTime.SpecifyKind(
            DateOnly.Parse(range.StartDate, CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);

        // Another type of repetition is a new rule, the same as for a new series. Days of a weekly series stay unless new ones are passed
        // A week of the month alone makes a monthly series on a day of the week
        if (string.IsNullOrWhiteSpace(request.Repeat) is false || string.IsNullOrWhiteSpace(request.RepeatWeekOfMonth) is false)
        {
            var repeat = string.IsNullOrWhiteSpace(request.Repeat) ? "monthly" : request.Repeat.Trim();
            var keepsDays = repeat.Equals("weekly", StringComparison.OrdinalIgnoreCase) && pattern.Type is "weekly" ||
                string.IsNullOrWhiteSpace(request.RepeatWeekOfMonth) is false && pattern.Type is "relativeMonthly";
            var days = request.RepeatDays is { Count: > 0 } newDays ? newDays : keepsDays ? pattern.DaysOfWeek : null;

            var parsed = MeetingRecurrence.Parse(
                new(repeat, days, request.RepeatInterval, null, 1, request.RepeatWeekOfMonth),
                startOfSeries,
                range.RecurrenceTimeZone,
                checkStartDay: false);

            pattern = parsed!.Pattern;
        }
        else if (request.RepeatDays is { Count: > 0 } days)
        {
            if (pattern.Type is not "weekly")
            {
                throw new CalendarRequestException("'repeatDays' are changed only for a weekly series.");
            }

            var parsed = MeetingRecurrence.Parse(
                new("weekly", days, pattern.Interval, null, 1),
                DateTime.SpecifyKind(DateOnly.Parse(range.StartDate, CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified),
                range.RecurrenceTimeZone,
                checkStartDay: false);

            pattern = pattern with { DaysOfWeek = parsed!.Pattern.DaysOfWeek };
        }

        if (string.IsNullOrWhiteSpace(request.Repeat) && string.IsNullOrWhiteSpace(request.RepeatWeekOfMonth) && request.RepeatInterval is int interval)
        {
            if (interval is < 1 or > 99)
            {
                throw new CalendarRequestException("'repeatInterval' must be from 1 to 99.");
            }

            pattern = pattern with { Interval = interval };
        }

        if (string.IsNullOrWhiteSpace(request.RepeatUntil) is false || request.RepeatCount is not null)
        {
            var startDate = DateOnly.Parse(range.StartDate, CultureInfo.InvariantCulture);
            var parsed = MeetingRecurrence.Parse(
                new(pattern.Type is "daily" ? "daily" : "weekly", null, 1, request.RepeatUntil, request.RepeatCount),
                startDate.ToDateTime(TimeOnly.MinValue),
                range.RecurrenceTimeZone,
                checkStartDay: false);

            range = parsed!.Range;
        }

        return update with { Recurrence = new(pattern, range) };
    }

    private GraphEventUpdate ChangeAttendees(GraphEventUpdate update, GraphEvent meeting, MeetingUpdateRequest request)
    {
        if (request.AddAttendees is not { Count: > 0 } && request.RemoveAttendees is not { Count: > 0 })
        {
            return update;
        }

        var removed = new HashSet<string>((request.RemoveAttendees ?? []).Select(ParseAddress), StringComparer.OrdinalIgnoreCase);

        var attendees = (meeting.Attendees ?? [])
            .Where(attendee => removed.Contains(attendee.EmailAddress?.Address?.Trim() ?? string.Empty) is false)
            .ToList();

        foreach (var address in (request.AddAttendees ?? []).Select(ParseAddress))
        {
            if (attendees.Exists(attendee => string.Equals(attendee.EmailAddress?.Address, address, StringComparison.OrdinalIgnoreCase)) is false)
            {
                attendees.Add(new(new(address), "required"));
            }
        }

        if (attendees.Count > MaxAttendeeCount)
        {
            throw new CalendarRequestException($"A meeting may have at most {MaxAttendeeCount} attendees.");
        }

        // Graph takes the attendees without their answers: the answers stay with the people that remain
        return update with { Attendees = [.. attendees.Select(static attendee => attendee with { Status = null })] };
    }

    // The text keeps the line of the project in sync with the hidden project properties
    private static GraphEventUpdate ChangeTextAndProject(
        GraphEventUpdate update, GraphEvent meeting, MeetingUpdateRequest request, out MeetingProject? project)
    {
        var oldProject = MeetingProject.FromExtendedProperties(meeting.SingleValueExtendedProperties);
        project = oldProject;

        var isProjectChanged = request.RemoveProject || request.ProjectId is not null || request.ProjectType is not null || request.ProjectName is not null;
        if (request.Description is null && isProjectChanged is false)
        {
            return update;
        }

        if (request.RemoveProject)
        {
            project = null;
            update = update with
            {
                SingleValueExtendedProperties = [new(MeetingProject.IdPropertyId, string.Empty), new(MeetingProject.TypePropertyId, string.Empty), new(MeetingProject.NamePropertyId, string.Empty)]
            };
        }
        else if (isProjectChanged)
        {
            project = ParseProject(request.ProjectId, request.ProjectType, request.ProjectName);
            update = update with { SingleValueExtendedProperties = project?.ToExtendedProperties() };
        }

        // A new description replaces the text; otherwise the current text keeps everything except the old project line
        var description = request.Description?.Trim();
        if (description?.Length > MaxDescriptionLength)
        {
            throw new CalendarRequestException($"'description' must not be longer than {MaxDescriptionLength} characters.");
        }

        // The model may pass the text with the project line it was shown: the line is written once
        var text = description is null
            ? RemoveLine(meeting.Body?.Content, oldProject?.TextLine)
            : RemoveLine(RemoveLine(description, oldProject?.TextLine), project?.TextLine);
        text = project is null ? text : string.IsNullOrWhiteSpace(text) ? project.TextLine : text.TrimEnd() + "\n\n" + project.TextLine;

        return update with { Body = new("text", text ?? string.Empty) };
    }

    private static string? RemoveLine(string? text, string? line)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(line))
        {
            return text?.Trim();
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return string.Join('\n', lines.Where(item => string.Equals(item.Trim(), line, StringComparison.Ordinal) is false)).Trim();
    }

    private static string? ParseSubject(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var subject = value.Trim();
        return subject.Length is 0 or > MaxSubjectLength
            ? throw new CalendarRequestException($"'subject' must be from 1 to {MaxSubjectLength} characters.")
            : subject;
    }

    private static bool HasRecurrenceChange(MeetingUpdateRequest request)
        =>
        string.IsNullOrWhiteSpace(request.Repeat) is false || string.IsNullOrWhiteSpace(request.RepeatWeekOfMonth) is false || request.RepeatDays is { Count: > 0 } || request.RepeatInterval is not null || string.IsNullOrWhiteSpace(request.RepeatUntil) is false || request.RepeatCount is not null;

    private static TimeOnly ParseTimeOfDay(string value, string name)
        =>
        TimeOnly.TryParseExact(value.Trim(), ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
            ? time
            : throw new CalendarRequestException($"'{name}' must be a time of day in the format HH:mm, for example 15:30.");

    // The time is saved in the calendar time zone, the same way as when a meeting is created
    private GraphDateTime ToGraphTime(DateTime utc)
        =>
        ToGraphTime(utc, zone);

    private static GraphDateTime ToGraphTime(DateTime utc, TimeZoneInfo timeZone)
    {
        var windowsTimeZone = CalendarTime.GetWindowsId(timeZone);
        return windowsTimeZone is null
            ? new(GraphCalendarApi.FormatUtc(utc), "UTC")
            : new(GraphCalendarApi.FormatUtc(TimeZoneInfo.ConvertTimeFromUtc(utc, timeZone)), windowsTimeZone);
    }

    // An answer of Graph can have the time in any zone the request has set
    private string? FormatGraphTime(GraphDateTime? value)
    {
        if (value is null || DateTime.TryParse(value.DateTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) is false)
        {
            return null;
        }

        var sourceZone = value.TimeZone is "UTC" or "" or null
            ? TimeZoneInfo.Utc
            : TimeZoneInfo.TryFindSystemTimeZoneById(value.TimeZone, out var found) ? found : TimeZoneInfo.Utc;

        return CalendarTime.Format(TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), sourceZone), zone);
    }

    private sealed record class MeetingTarget(GraphEvent Event, bool IsSeries);
}

internal sealed record class Person(string Name, string Email, string? JobTitle, string? Department);

internal sealed record class MeetingActionRequest(string? MeetingId, string? Scope, string? Comment)
{
    public string? MeetingStart { get; init; }

    public string? MeetingSubject { get; init; }
}

// What happened to the meeting: cancelled, deleted, accept, decline or tentative
internal sealed record class MeetingActionResult(string Result, string Subject, string Start, bool IsSeries);

internal sealed record class MeetingUpdateRequest(string? MeetingId, string? Scope)
{
    public string? MeetingStart { get; init; }

    public string? MeetingSubject { get; init; }

    public string? Subject { get; init; }

    public string? Start { get; init; }

    public string? End { get; init; }

    public string? StartTime { get; init; }

    public string? EndTime { get; init; }

    public string? Description { get; init; }

    public string? Location { get; init; }

    public bool? IsOnlineMeeting { get; init; }

    public IReadOnlyCollection<string>? AddAttendees { get; init; }

    public IReadOnlyCollection<string>? RemoveAttendees { get; init; }

    public string? ProjectId { get; init; }

    public string? ProjectType { get; init; }

    public string? ProjectName { get; init; }

    public bool RemoveProject { get; init; }

    // null keeps the comment, an empty text removes it
    public string? TimesheetComment { get; init; }

    public string? TimeZone { get; init; }

    public string? Repeat { get; init; }

    public IReadOnlyCollection<string>? RepeatDays { get; init; }

    public int? RepeatInterval { get; init; }

    public string? RepeatWeekOfMonth { get; init; }

    public string? RepeatUntil { get; init; }

    public int? RepeatCount { get; init; }
}
