using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Calendar.Mcp;

internal interface IGraphCalendarApi
{
    ValueTask<GraphEventPage> GetEventsAsync(string graphToken, DateTime fromUtc, DateTime toUtc, int maxCount, CancellationToken cancellationToken);

    ValueTask<GraphEvent> CreateEventAsync(string graphToken, GraphEventCreate request, CancellationToken cancellationToken);

    ValueTask<GraphEvent> GetEventAsync(string graphToken, string eventId, CancellationToken cancellationToken);

    ValueTask<GraphEvent> UpdateEventAsync(string graphToken, string eventId, GraphEventUpdate update, CancellationToken cancellationToken);

    ValueTask PostEventActionAsync(string graphToken, string eventId, string action, GraphEventActionBody? body, CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<GraphUser>> SearchUsersAsync(string graphToken, string text, int top, CancellationToken cancellationToken);

    ValueTask<string?> GetMailboxTimeZoneAsync(string graphToken, CancellationToken cancellationToken);

    ValueTask<GraphProfile> GetMyProfileAsync(string graphToken, CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<GraphSchedule>> GetScheduleAsync(
        string graphToken, IReadOnlyList<string> addresses, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken);
}

// Calls Microsoft Graph on behalf of the signed-in user. All times are requested and sent in UTC
internal sealed class GraphCalendarApi(HttpClient httpClient, Uri baseAddress) : IGraphCalendarApi
{
    private const int PageSize = 100;

    private const string EventFields =
        "id,subject,start,end,isAllDay,isCancelled,location,organizer,attendees,isOnlineMeeting,onlineMeeting,bodyPreview,webLink,type,isOrganizer";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    // Microsoft Graph returns the events by pages. The pages are read until maxCount events are collected;
    // NextLink of the result is set when the period has more events
    public async ValueTask<GraphEventPage> GetEventsAsync(
        string graphToken, DateTime fromUtc, DateTime toUtc, int maxCount, CancellationToken cancellationToken)
    {
        var query = string.Join(
            '&',
            "startDateTime=" + Uri.EscapeDataString(FormatUtc(fromUtc)),
            "endDateTime=" + Uri.EscapeDataString(FormatUtc(toUtc)),
            "$select=" + EventFields,
            "$orderby=start/dateTime",
            "$top=" + Math.Min(maxCount, PageSize).ToString(CultureInfo.InvariantCulture),
            "$expand=" + Uri.EscapeDataString(ProjectPropertiesExpand));

        var events = new List<GraphEvent>();
        var uri = new Uri(baseAddress, "me/calendarView?" + query);

        while (true)
        {
            var page = await GetPageAsync(uri, graphToken, cancellationToken).ConfigureAwait(false);
            events.AddRange(page.Value);

            if (events.Count > maxCount)
            {
                return new() { Value = events[..maxCount], NextLink = page.NextLink ?? uri.AbsoluteUri };
            }

            // An empty page with a next link would never end the reading
            if (string.IsNullOrEmpty(page.NextLink) || events.Count == maxCount || page.Value.Count is 0)
            {
                return new() { Value = events, NextLink = page.NextLink };
            }

            // The user token is sent only to Microsoft Graph, never to a host taken from a response
            if (Uri.TryCreate(page.NextLink, UriKind.Absolute, out var next) is false ||
                string.Equals(next.Host, baseAddress.Host, StringComparison.OrdinalIgnoreCase) is false ||
                next.Scheme != Uri.UriSchemeHttps)
            {
                throw new GraphApiException(HttpStatusCode.BadGateway, "Microsoft Graph has returned an unexpected next page link.");
            }

            uri = next;
        }
    }

    private async ValueTask<GraphEventPage> GetPageAsync(Uri uri, string graphToken, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, uri, graphToken);
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var page = await response.Content.ReadFromJsonAsync<GraphEventPage>(SerializerOptions, cancellationToken).ConfigureAwait(false);
        return page ?? new();
    }

    public async ValueTask<GraphEvent> CreateEventAsync(string graphToken, GraphEventCreate request, CancellationToken cancellationToken)
    {
        using var message = CreateRequest(HttpMethod.Post, "me/events", graphToken);
        message.Content = JsonContent.Create(request, options: SerializerOptions);

        using var response = await httpClient.SendAsync(message, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var created = await response.Content.ReadFromJsonAsync<GraphEvent>(SerializerOptions, cancellationToken).ConfigureAwait(false);
        return created ?? throw new GraphApiException(response.StatusCode, "Microsoft Graph has returned an empty event.");
    }

    // One event with what is needed to change it: the organizer flag, the series, the attendees and the text as plain text
    public async ValueTask<GraphEvent> GetEventAsync(string graphToken, string eventId, CancellationToken cancellationToken)
    {
        var query = string.Join(
            '&',
            "$select=" + EventFields + ",seriesMasterId,recurrence,body,responseStatus,originalStartTimeZone",
            "$expand=" + Uri.EscapeDataString(ProjectPropertiesExpand));

        using var request = CreateRequest(HttpMethod.Get, $"me/events/{Uri.EscapeDataString(eventId)}?{query}", graphToken);
        request.Headers.Add("Prefer", "outlook.body-content-type=\"text\"");

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var value = await response.Content.ReadFromJsonAsync<GraphEvent>(SerializerOptions, cancellationToken).ConfigureAwait(false);
        return value ?? throw new GraphApiException(response.StatusCode, "Microsoft Graph has returned an empty event.");
    }

    public async ValueTask<GraphEvent> UpdateEventAsync(
        string graphToken, string eventId, GraphEventUpdate update, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Patch, $"me/events/{Uri.EscapeDataString(eventId)}", graphToken);
        request.Content = JsonContent.Create(update, options: SerializerOptions);

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var value = await response.Content.ReadFromJsonAsync<GraphEvent>(SerializerOptions, cancellationToken).ConfigureAwait(false);
        return value ?? throw new GraphApiException(response.StatusCode, "Microsoft Graph has returned an empty event.");
    }

    // An event of the organizer: 'cancel' sends the attendees a cancellation, 'delete' removes a meeting without attendees.
    // An invitation of another organizer: 'accept', 'decline' or 'tentativelyAccept'
    public async ValueTask PostEventActionAsync(
        string graphToken, string eventId, string action, GraphEventActionBody? body, CancellationToken cancellationToken)
    {
        using var request = action is "delete"
            ? CreateRequest(HttpMethod.Delete, $"me/events/{Uri.EscapeDataString(eventId)}", graphToken)
            : CreateRequest(HttpMethod.Post, $"me/events/{Uri.EscapeDataString(eventId)}/{action}", graphToken);

        if (action is not "delete")
        {
            request.Content = JsonContent.Create(body ?? new(), options: SerializerOptions);
        }

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
    }

    // People of the organization by the beginning of the name or of the address
    public async ValueTask<IReadOnlyList<GraphUser>> SearchUsersAsync(string graphToken, string text, int top, CancellationToken cancellationToken)
    {
        // A quote would end the search phrase: it is removed, the rest is the text of the user
        var phrase = text.Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
        var search = $"\"displayName:{phrase}\" OR \"mail:{phrase}\"";

        // The job title, the department and the account state need User.Read.All: User.ReadBasic.All gives only the name and the address
        var query = string.Join(
            '&',
            "$search=" + Uri.EscapeDataString(search),
            "$select=displayName,mail,jobTitle,department",
            "$filter=" + Uri.EscapeDataString("accountEnabled eq true"),
            "$count=true",
            "$top=" + top.ToString(CultureInfo.InvariantCulture));

        using var request = CreateRequest(HttpMethod.Get, "users?" + query, graphToken);

        // Searching users is an advanced query of the directory
        request.Headers.Add("ConsistencyLevel", "eventual");

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var page = await response.Content.ReadFromJsonAsync<GraphUserPage>(SerializerOptions, cancellationToken).ConfigureAwait(false);
        return page?.Value ?? [];
    }

    private sealed record class GraphUserPage(List<GraphUser>? Value);

    // Needs MailboxSettings.Read
    public async ValueTask<string?> GetMailboxTimeZoneAsync(string graphToken, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, "me/mailboxSettings/timeZone", graphToken);
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var value = await response.Content.ReadFromJsonAsync<GraphStringValue>(SerializerOptions, cancellationToken).ConfigureAwait(false);
        return value?.Value;
    }

    private sealed record class GraphStringValue(string? Value);

    private const string ProfileFields = "displayName,mail,userPrincipalName,jobTitle,department";

    // The user, the manager and the direct reports: the roles in the company rules of booking time depend on them
    public async ValueTask<GraphProfile> GetMyProfileAsync(string graphToken, CancellationToken cancellationToken)
    {
        var me = await GetJsonAsync<GraphUser>("me?$select=" + ProfileFields, graphToken, cancellationToken).ConfigureAwait(false);

        // A user without a manager gets 404
        GraphUser? manager;
        try
        {
            manager = await GetJsonAsync<GraphUser>("me/manager?$select=" + ProfileFields, graphToken, cancellationToken).ConfigureAwait(false);
        }
        catch (GraphApiException exception) when (exception.StatusCode is HttpStatusCode.NotFound)
        {
            manager = null;
        }

        var reports = await GetJsonAsync<GraphUserPage>(
            "me/directReports?$select=" + ProfileFields + "&$top=100", graphToken, cancellationToken).ConfigureAwait(false);

        return new(me ?? new(null, null, null, null), manager, reports?.Value ?? []);
    }

    // The free and busy time of people of the organization. Calendars.ReadWrite of the user is enough:
    // the details of a meeting are returned only as far as its owner shares them
    public async ValueTask<IReadOnlyList<GraphSchedule>> GetScheduleAsync(
        string graphToken, IReadOnlyList<string> addresses, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Post, "me/calendar/getSchedule", graphToken);
        request.Content = JsonContent.Create(
            new GraphScheduleRequest(addresses, new(FormatUtc(fromUtc), "UTC"), new(FormatUtc(toUtc), "UTC"), ScheduleViewInterval),
            options: SerializerOptions);

        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);

        var page = await response.Content.ReadFromJsonAsync<GraphSchedulePage>(SerializerOptions, cancellationToken).ConfigureAwait(false);
        return page?.Value ?? [];
    }

    // The availability view is not used, but Microsoft Graph requires a valid interval in minutes
    private const int ScheduleViewInterval = 30;

    private sealed record class GraphScheduleRequest(
        IReadOnlyList<string> Schedules, GraphDateTime StartTime, GraphDateTime EndTime, int AvailabilityViewInterval);

    private sealed record class GraphSchedulePage(List<GraphSchedule>? Value);

    private async ValueTask<T?> GetJsonAsync<T>(string relativeUri, string graphToken, CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, relativeUri, graphToken);
        using var response = await httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        return await response.Content.ReadFromJsonAsync<T>(SerializerOptions, cancellationToken).ConfigureAwait(false);
    }

    // Extended properties are returned only when they are requested by their identifiers
    private static readonly string ProjectPropertiesExpand =
        $"singleValueExtendedProperties($filter=id eq '{MeetingProject.IdPropertyId}' or id eq '{MeetingProject.TypePropertyId}' or id eq '{MeetingProject.NamePropertyId}' or id eq '{MeetingProject.TimesheetCommentPropertyId}')";

    internal static string FormatUtc(DateTime value)
        =>
        value.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    private HttpRequestMessage CreateRequest(HttpMethod method, string relativeUri, string graphToken)
        =>
        CreateRequest(method, new Uri(baseAddress, relativeUri), graphToken);

    private static HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, string graphToken)
    {
        var request = new HttpRequestMessage(method, uri);

        request.Headers.Authorization = new("Bearer", graphToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Add("Prefer", "outlook.timezone=\"UTC\"");

        return request;
    }

    private static async ValueTask EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        string? code = null;
        string? message = null;

        try
        {
            var error = await response.Content.ReadFromJsonAsync<GraphErrorResponse>(SerializerOptions, cancellationToken).ConfigureAwait(false);
            code = error?.Error?.Code;
            message = error?.Error?.Message;
        }
        catch (JsonException)
        {
        }
        catch (NotSupportedException)
        {
        }

        throw new GraphApiException(response.StatusCode, $"Microsoft Graph has returned {(int)response.StatusCode} {code}: {message}")
        {
            ErrorCode = code
        };
    }

    private sealed record class GraphErrorResponse(GraphError? Error);

    private sealed record class GraphError(string? Code, string? Message);
}

internal sealed class GraphApiException(HttpStatusCode statusCode, string message) : Exception(message)
{
    public HttpStatusCode StatusCode { get; } = statusCode;

    // The 'code' of the error in the answer of Microsoft Graph, for example ErrorCorruptData; null when the answer has none
    public string? ErrorCode { get; init; }
}

internal sealed record class GraphEventPage
{
    public List<GraphEvent> Value { get; init; } = [];

    [System.Text.Json.Serialization.JsonPropertyName("@odata.nextLink")]
    public string? NextLink { get; init; }
}

internal sealed record class GraphEvent
{
    public string? Id { get; init; }

    public string? Subject { get; init; }

    public GraphDateTime? Start { get; init; }

    public GraphDateTime? End { get; init; }

    public bool IsAllDay { get; init; }

    public bool IsCancelled { get; init; }

    public GraphLocation? Location { get; init; }

    public GraphRecipient? Organizer { get; init; }

    public List<GraphAttendee>? Attendees { get; init; }

    public bool IsOnlineMeeting { get; init; }

    public GraphOnlineMeeting? OnlineMeeting { get; init; }

    public string? BodyPreview { get; init; }

    public string? WebLink { get; init; }

    public List<GraphExtendedProperty>? SingleValueExtendedProperties { get; init; }

    // singleInstance, occurrence, exception or seriesMaster
    public string? Type { get; init; }

    public bool? IsOrganizer { get; init; }

    public string? SeriesMasterId { get; init; }

    public GraphRecurrence? Recurrence { get; init; }

    // The time zone the meeting was set in by its organizer, by its Windows name
    public string? OriginalStartTimeZone { get; init; }

    public GraphItemBody? Body { get; init; }

    // The answer of the user to the invitation: none, organizer, accepted, declined, tentativelyAccepted, notResponded
    public GraphResponseStatus? ResponseStatus { get; init; }
}

// Only the set properties are sent: Microsoft Graph changes only what a PATCH request contains
internal sealed record class GraphEventUpdate
{
    public string? Subject { get; init; }

    public GraphDateTime? Start { get; init; }

    public GraphDateTime? End { get; init; }

    public GraphItemBody? Body { get; init; }

    public GraphLocation? Location { get; init; }

    public List<GraphAttendee>? Attendees { get; init; }

    public bool? IsOnlineMeeting { get; init; }

    public string? OnlineMeetingProvider { get; init; }

    public GraphRecurrence? Recurrence { get; init; }

    public List<GraphExtendedProperty>? SingleValueExtendedProperties { get; init; }
}

internal sealed record class GraphEventActionBody
{
    public string? Comment { get; init; }

    public bool? SendResponse { get; init; }
}

internal sealed record class GraphUser(string? DisplayName, string? Mail, string? JobTitle, string? Department)
{
    public string? UserPrincipalName { get; init; }
}

internal sealed record class GraphProfile(GraphUser Me, GraphUser? Manager, IReadOnlyList<GraphUser> DirectReports);

// The schedule of one mailbox: the address it was asked by, the time that is not free and the working hours
internal sealed record class GraphSchedule
{
    public string? ScheduleId { get; init; }

    public List<GraphScheduleItem>? ScheduleItems { get; init; }

    public GraphWorkingHours? WorkingHours { get; init; }

    // Set when the schedule of the mailbox could not be read, for example for an address outside the organization
    public GraphScheduleError? Error { get; init; }
}

// Status: free, tentative, busy, oof, workingElsewhere or unknown
internal sealed record class GraphScheduleItem(string? Status, GraphDateTime? Start, GraphDateTime? End)
{
    public string? Subject { get; init; }

    public bool IsPrivate { get; init; }
}

// The time of day is '09:00:00.0000000' in the time zone of the mailbox
internal sealed record class GraphWorkingHours(List<string>? DaysOfWeek, string? StartTime, string? EndTime, GraphTimeZoneName? TimeZone);

internal sealed record class GraphTimeZoneName(string? Name);

internal sealed record class GraphScheduleError(string? Message, string? ResponseCode);

internal sealed record class GraphExtendedProperty(string Id, string? Value);

internal sealed record class GraphRecurrence(GraphRecurrencePattern Pattern, GraphRecurrenceRange Range);

internal sealed record class GraphRecurrencePattern(string Type, int Interval)
{
    public List<string>? DaysOfWeek { get; init; }

    public int? DayOfMonth { get; init; }

    // The week of the month of a relative monthly series: first, second, third, fourth or last
    public string? Index { get; init; }

    public string? FirstDayOfWeek { get; init; }
}

internal sealed record class GraphRecurrenceRange(string Type, string StartDate, string RecurrenceTimeZone)
{
    public string? EndDate { get; init; }

    public int? NumberOfOccurrences { get; init; }
}

internal sealed record class GraphDateTime(string DateTime, string TimeZone);

internal sealed record class GraphLocation(string? DisplayName);

internal sealed record class GraphRecipient(GraphEmailAddress? EmailAddress);

internal sealed record class GraphEmailAddress(string? Address, string? Name = null);

internal sealed record class GraphAttendee(GraphEmailAddress? EmailAddress, string? Type = null, GraphResponseStatus? Status = null);

internal sealed record class GraphResponseStatus(string? Response);

internal sealed record class GraphOnlineMeeting(string? JoinUrl);

internal sealed record class GraphItemBody(string ContentType, string Content);

internal sealed record class GraphEventCreate
{
    public required string Subject { get; init; }

    public required GraphDateTime Start { get; init; }

    public required GraphDateTime End { get; init; }

    public GraphItemBody? Body { get; init; }

    public GraphLocation? Location { get; init; }

    public List<GraphAttendee>? Attendees { get; init; }

    public bool IsOnlineMeeting { get; init; }

    public string? OnlineMeetingProvider { get; init; }

    public List<GraphExtendedProperty>? SingleValueExtendedProperties { get; init; }

    public GraphRecurrence? Recurrence { get; init; }
}
