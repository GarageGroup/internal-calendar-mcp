using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace GarageGroup.Internal.Calendar.Mcp;

[McpServerToolType]
internal sealed class CalendarTools(CalendarService calendarService)
{
    [McpServerTool(Name = "get_my_profile", Title = "Who am I", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Returns the user's name, address, job title and department, the manager and the direct reports with their departments. " +
        "Use it to apply the company rules of booking time that depend on the role: for example, a 1-1 with the manager or with a direct report.")]
    public async Task<UserProfile> GetMyProfileAsync(CancellationToken cancellationToken)
        =>
        await RunAsync(() => calendarService.GetMyProfileAsync(cancellationToken)).ConfigureAwait(false);

    [McpServerTool(Name = "get_meeting", Title = "Meeting details", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Returns everything about one meeting: time with the time zone and its UTC offset, organizer, every attendee with the address and the answer " +
        "(accepted, declined, tentativelyAccepted, none, notResponded), the answer of the user (myResponse), cancellation, the full text, place, " +
        "Teams link (joinUrl), Outlook link (webLink), project and timesheet comment. isUser marks the user among the attendees; the organizer is not among them. " +
        "For a meeting of a series, 'series' has the rule of repeating and the first and the last date of the series (no endDate and count: no end). " +
        "For a meeting set in another time zone than the user's, 'original' has that zone, its offset and the start and end in it.")]
    public async Task<MeetingDetails> GetMeetingAsync(
        [Description("'id' of the meeting from list_meetings, copied exactly")]
        string? meetingId = null,
        [Description("Start of the meeting as list_meetings returned it, for example 2026-12-03T12:30:00+03:00. Always pass it: the meeting is found by it if the id does not work")]
        string? meetingStart = null,
        [Description("Title of the meeting as list_meetings returned it. Always pass it")]
        string? meetingSubject = null,
        CancellationToken cancellationToken = default)
        =>
        await RunAsync(() => calendarService.GetMeetingAsync(new(meetingId, meetingStart, meetingSubject), cancellationToken)).ConfigureAwait(false);

    [McpServerTool(Name = "find_people", Title = "Find people", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Finds people of the organization by a first name, a last name or the beginning of an email address. " +
        "Pass the name as the user wrote it: a name in Cyrillic is also searched in its common Latin spellings. " +
        "Returns up to 10 people with their email addresses for the attendees of a meeting.")]
    public async Task<IReadOnlyList<Person>> FindPeopleAsync(
        [Description("A first name, a last name or both, or the beginning of an email address. At least 2 characters")]
        string text,
        CancellationToken cancellationToken)
        =>
        await RunAsync(() => calendarService.FindPeopleAsync(text, cancellationToken)).ConfigureAwait(false);

    [McpServerTool(Name = "get_schedule", Title = "Free and busy time of people", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Returns when people of the organization are not free within a period, and when all of them are free at once. " +
        "For every person: 'status' is the strongest status within the whole period (free, tentative, busy, oof - out of office, " +
        "workingElsewhere, or unknown when the schedule is not available: then 'error' is set), 'workingHours' are the working days and hours, " +
        "'items' are the intervals that are not free with their status and, only when the person shares it, the title. " +
        "'freeSlots' are the intervals within the period when every person with a known schedule is free and in the working hours, " +
        "not shorter than 'duration'. Times are returned in the time zone of the user's Outlook with the offset; 'timeZone' names it. " +
        "The details of meetings of other people (attendees, place, text) are not available.")]
    public async Task<ScheduleResult> GetScheduleAsync(
        [Description("Email addresses of the people from find_people, or 'me' for the user. From 1 to 20")]
        string[] people,
        [Description("Start of the period in ISO 8601, for example 2026-12-01T00:00:00. Without an offset it is the time of the user's Outlook time zone")]
        string from,
        [Description("End of the period in ISO 8601. Must be later than 'from', at most 31 days after it")]
        string to,
        [Description("Length of the meeting to find a time for, in minutes: shorter free intervals are left out of 'freeSlots'. 30 by default")]
        int? duration = null,
        [Description("Optional time zone of 'from' and 'to' without an offset, for example Europe/Moscow. Leave empty for the time zone of the user's Outlook")]
        string? timeZone = null,
        CancellationToken cancellationToken = default)
        =>
        await RunAsync(() => calendarService.GetScheduleAsync(new(people, from, to, duration, timeZone), cancellationToken)).ConfigureAwait(false);

    [McpServerTool(Name = "update_meeting", Title = "Change a meeting", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description(
        "Changes a meeting the user organizes: one meeting (scope 'occurrence', also one meeting of a series) or a whole series (scope 'series'). " +
        "Pass only what changes. The attendees get the updated invitation. Meetings in the past can be changed too.")]
    public async Task<Meeting> UpdateMeetingAsync(
        [Description("'id' of the meeting from list_meetings, copied exactly")]
        string? meetingId = null,
        [Description("Start of the meeting as list_meetings returned it, for example 2026-12-03T12:30:00+03:00. Always pass it: the meeting is found by it if the id does not work")]
        string? meetingStart = null,
        [Description("Title of the meeting as list_meetings returned it. Always pass it")]
        string? meetingSubject = null,
        [Description("'occurrence' for this meeting only (default) or 'series' for the whole series it belongs to")]
        string? scope = null,
        [Description("New title")]
        string? subject = null,
        [Description("New start of one meeting in ISO 8601. Only with the scope 'occurrence'")]
        string? start = null,
        [Description("New end of one meeting in ISO 8601. Without it the duration stays the same. Only with the scope 'occurrence'")]
        string? end = null,
        [Description("New start time of all meetings of a series, HH:mm. Only with the scope 'series'")]
        string? startTime = null,
        [Description("New end time of all meetings of a series, HH:mm. Without it the duration stays the same. Only with the scope 'series'")]
        string? endTime = null,
        [Description("New meeting text. It replaces the current text")]
        string? description = null,
        [Description("New place")]
        string? location = null,
        [Description("True to add a Microsoft Teams link, false to remove it")]
        bool? isOnlineMeeting = null,
        [Description("Email addresses of people to invite, or 'me' for the user")]
        string[]? addAttendees = null,
        [Description("Email addresses of people to remove from the meeting")]
        string[]? removeAttendees = null,
        [Description("Identifier of the new project, opportunity, lead or incident from the Timesheet search results")]
        string? projectId = null,
        [Description("Type of the new project: Project, Opportunity, Lead or Incident")]
        string? projectType = null,
        [Description("Name of the new project")]
        string? projectName = null,
        [Description("True to remove the project from the meeting")]
        bool removeProject = false,
        [Description("New comment the time of the meeting is booked with; an empty text removes it")]
        string? timesheetComment = null,
        [Description("Optional time zone the user named, for example Europe/Moscow or Asia/Jerusalem. The meeting is saved in it and keeps its time there over the year; 'start', 'end', 'startTime' and 'endTime' without an offset are the time in it. Leave empty for the time zone of the user's Outlook")]
        string? timeZone = null,
        [Description("New type of repetition of a series: daily, weekdays, weekly or monthly. Only with the scope 'series'")]
        string? repeat = null,
        [Description("New days of a weekly series: monday … sunday. Only with the scope 'series'")]
        string[]? repeatDays = null,
        [Description("New interval of a series: every N days, weeks or months. Only with the scope 'series'")]
        int? repeatInterval = null,
        [Description("Week of the month of a monthly series on a day of the week: first, second, third, fourth or last, with one day in 'repeatDays'. For example the first Thursday of every month. Only with the scope 'series' and the repeat 'monthly'")]
        string? repeatWeekOfMonth = null,
        [Description("New last date of a series, YYYY-MM-DD. Only with the scope 'series'")]
        string? repeatUntil = null,
        [Description("New number of meetings of a series instead of 'repeatUntil'. Only with the scope 'series'")]
        int? repeatCount = null,
        CancellationToken cancellationToken = default)
        =>
        await RunAsync(
            () => calendarService.UpdateMeetingAsync(
                new(meetingId, scope)
                {
                    MeetingStart = meetingStart,
                    MeetingSubject = meetingSubject,
                    Subject = subject,
                    Start = start,
                    End = end,
                    StartTime = startTime,
                    EndTime = endTime,
                    Description = description,
                    Location = location,
                    IsOnlineMeeting = isOnlineMeeting,
                    AddAttendees = addAttendees,
                    RemoveAttendees = removeAttendees,
                    ProjectId = projectId,
                    ProjectType = projectType,
                    ProjectName = projectName,
                    RemoveProject = removeProject,
                    TimesheetComment = timesheetComment,
                    TimeZone = timeZone,
                    Repeat = repeat,
                    RepeatDays = repeatDays,
                    RepeatInterval = repeatInterval,
                    RepeatWeekOfMonth = repeatWeekOfMonth,
                    RepeatUntil = repeatUntil,
                    RepeatCount = repeatCount
                },
                cancellationToken)).ConfigureAwait(false);

    [McpServerTool(Name = "cancel_meeting", Title = "Cancel a meeting", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = true)]
    [Description(
        "Cancels a meeting the user organizes: the attendees get a cancellation. A meeting without other people is removed. " +
        "For a meeting of another organizer use respond_meeting with 'decline'.")]
    public async Task<MeetingActionResult> CancelMeetingAsync(
        [Description("'id' of the meeting from list_meetings, copied exactly")]
        string? meetingId = null,
        [Description("Start of the meeting as list_meetings returned it, for example 2026-12-03T12:30:00+03:00. Always pass it: the meeting is found by it if the id does not work")]
        string? meetingStart = null,
        [Description("Title of the meeting as list_meetings returned it. Always pass it")]
        string? meetingSubject = null,
        [Description("'occurrence' for this meeting only (default) or 'series' for the whole series")]
        string? scope = null,
        [Description("Optional message to the attendees")]
        string? comment = null,
        CancellationToken cancellationToken = default)
        =>
        await RunAsync(
            () => calendarService.CancelMeetingAsync(
                new(meetingId, scope, comment) { MeetingStart = meetingStart, MeetingSubject = meetingSubject }, cancellationToken)).ConfigureAwait(false);

    [McpServerTool(Name = "respond_meeting", Title = "Answer an invitation", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true)]
    [Description("Answers an invitation of another organizer: accept, decline or tentative. The organizer gets the answer.")]
    public async Task<MeetingActionResult> RespondMeetingAsync(
        [Description("accept, decline or tentative")]
        string response,
        [Description("'id' of the meeting from list_meetings, copied exactly")]
        string? meetingId = null,
        [Description("Start of the meeting as list_meetings returned it, for example 2026-12-03T12:30:00+03:00. Always pass it: the meeting is found by it if the id does not work")]
        string? meetingStart = null,
        [Description("Title of the meeting as list_meetings returned it. Always pass it")]
        string? meetingSubject = null,
        [Description("'occurrence' for this meeting only (default) or 'series' for the whole series")]
        string? scope = null,
        [Description("Optional message to the organizer")]
        string? comment = null,
        CancellationToken cancellationToken = default)
        =>
        await RunAsync(
            () => calendarService.RespondMeetingAsync(
                new(meetingId, scope, comment) { MeetingStart = meetingStart, MeetingSubject = meetingSubject }, response, cancellationToken)).ConfigureAwait(false);

    // A request the model can fix is returned to it as a tool error with the reason
    private static async Task<T> RunAsync<T>(Func<ValueTask<T>> call)
    {
        try
        {
            return await call.Invoke().ConfigureAwait(false);
        }
        catch (CalendarRequestException exception)
        {
            throw new McpException(exception.Message, exception);
        }
    }

    [McpServerTool(Name = "list_meetings", Title = "List meetings", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description(
        "Returns the meetings and other events of the user's Outlook calendar that overlap the period, ordered by start. " +
        "Times are returned in the time zone of the user's Outlook with the offset; 'timeZone' names it. " +
        "'description' is the beginning of the meeting text. 'project' is the project, opportunity, lead or incident " +
        "saved in the meeting by this bot (its id and type are those of the Timesheet tool); it is absent for other meetings. " +
        "'timesheetComment' is the comment the user wants the time of the meeting booked with; it is absent when not set. " +
        "'isRecurring' is true for a meeting of a series. " +
        "Cancelled meetings are left out unless 'includeCancelled' is true. " +
        "'isCompact' is true when the period has many meetings: then they have no attendees, place, text and links; " +
        "ask for a shorter period to see them. " +
        "'hasMore' is true when not all meetings fit into the answer: " +
        "ask for a shorter period then.")]
    public async Task<MeetingList> ListMeetingsAsync(
        [Description("Start of the period in ISO 8601, for example 2026-12-01T00:00:00+03:00. Without an offset it is the time of the user's Outlook time zone")]
        string from,
        [Description("End of the period in ISO 8601, for example 2026-12-02T00:00:00+03:00. Must be later than 'from'")]
        string to,
        [Description("True only when the user asks about cancelled meetings: then they are returned too, with 'isCancelled' true")]
        bool includeCancelled = false,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await calendarService.ListMeetingsAsync(from, to, includeCancelled, cancellationToken).ConfigureAwait(false);
        }
        catch (CalendarRequestException exception)
        {
            throw new McpException(exception.Message, exception);
        }
    }

    [McpServerTool(Name = "create_meeting", Title = "Create a meeting", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = true)]
    [Description(
        "Creates a meeting or a series of meetings in the user's Outlook calendar and sends invitations to the attendees. " +
        "By default the meeting gets a Microsoft Teams link. Returns the created meeting.")]
    public async Task<Meeting> CreateMeetingAsync(
        [Description("Meeting title")]
        string subject,
        [Description("Start in ISO 8601, for example 2026-12-01T10:00:00+03:00. Without an offset it is the time of the user's Outlook time zone")]
        string start,
        [Description("End in ISO 8601. Must be later than 'start'")]
        string end,
        [Description("Email addresses of the attendees from find_people, or 'me' for the user. Leave empty for a meeting without invitations")]
        string[]? attendees = null,
        [Description("Optional meeting text: the agenda or any details the user asked to add")]
        string? description = null,
        [Description("Optional place of the meeting, for example a room")]
        string? location = null,
        [Description("True to add a Microsoft Teams link. True by default")]
        bool isOnlineMeeting = true,
        [Description(
            "Optional identifier of the project, opportunity, lead or incident the meeting relates to. " +
            "Take it from the search-projects or get-projects results of the Timesheet tool, never make it up")]
        string? projectId = null,
        [Description("Type of the project from the same results: Project, Opportunity, Lead or Incident. Required with 'projectId'")]
        string? projectType = null,
        [Description("Name of the project from the same results. Required with 'projectId'")]
        string? projectName = null,
        [Description(
            "Optional comment the time of the meeting is booked with in the Timesheet service, for example #Sync. " +
            "It is kept hidden in the meeting. Without it the meeting title is the comment")]
        string? timesheetComment = null,
        [Description("Optional time zone the user named, for example Europe/Moscow or Asia/Jerusalem. The meeting is saved in it and keeps its time there over the year; 'start' and 'end' without an offset are the time in it. Leave empty for the time zone of the user's Outlook")]
        string? timeZone = null,
        [Description(
            "Optional repetition for a series of meetings: daily, weekdays (Monday to Friday), weekly or monthly (on the day of 'start'). " +
            "'start' and 'end' are the first meeting of the series. Leave empty for a single meeting")]
        string? repeat = null,
        [Description(
            "Days of a weekly series: monday, tuesday, wednesday, thursday, friday, saturday, sunday. " +
            "By default the day of 'start'. The day of 'start' must be one of them")]
        string[]? repeatDays = null,
        [Description("Repeat every N days, weeks or months. 1 by default")]
        int? repeatInterval = null,
        [Description("Week of the month of a monthly series on a day of the week: first, second, third, fourth or last, with one day in 'repeatDays'. For example the first Thursday of every month ('start' is the first such date). Without it a monthly series is on the day of 'start'")]
        string? repeatWeekOfMonth = null,
        [Description("Last date of the series in the format YYYY-MM-DD, for example the end of the year. A series needs it or 'repeatCount'")]
        string? repeatUntil = null,
        [Description("Number of meetings in the series, instead of 'repeatUntil'")]
        int? repeatCount = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await calendarService.CreateMeetingAsync(
                new(subject, start, end, attendees, description, location, isOnlineMeeting)
                {
                    ProjectId = projectId,
                    ProjectType = projectType,
                    ProjectName = projectName,
                    TimesheetComment = timesheetComment,
                    TimeZone = timeZone,
                    Repeat = repeat,
                    RepeatDays = repeatDays,
                    RepeatInterval = repeatInterval,
                    RepeatWeekOfMonth = repeatWeekOfMonth,
                    RepeatUntil = repeatUntil,
                    RepeatCount = repeatCount
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (CalendarRequestException exception)
        {
            throw new McpException(exception.Message, exception);
        }
    }
}
