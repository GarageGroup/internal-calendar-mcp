using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GarageGroup.Internal.Calendar.Mcp;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

internal sealed class FakeHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<RecordedRequest> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Requests.Add(new(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(), request.Headers.ToString(), body));

        return respond.Invoke(request);
    }

    internal static HttpResponseMessage Json(string json, HttpStatusCode statusCode = HttpStatusCode.OK)
        =>
        new(statusCode)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
}

internal sealed record class RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization, string Headers, string Body);

internal sealed class FakeUserTokenAccessor(string token = "user-token", string? email = "user@example.com") : IUserTokenAccessor
{
    public string GetUserToken()
        =>
        token;

    public string? GetUserEmail()
        =>
        email;
}

internal sealed class FakeOboTokenClient : IOboTokenClient
{
    public Exception? Failure { get; set; }

    public List<string> UserTokens { get; } = [];

    public ValueTask<string> GetGraphTokenAsync(string userToken, CancellationToken cancellationToken)
    {
        UserTokens.Add(userToken);
        return Failure is null ? ValueTask.FromResult("graph-token") : ValueTask.FromException<string>(Failure);
    }
}

internal sealed class FakeGraphCalendarApi : IGraphCalendarApi
{
    public GraphEventPage Page { get; set; } = new();

    public Exception? Failure { get; set; }

    public List<(DateTime FromUtc, DateTime ToUtc, int Top)> ListCalls { get; } = [];

    public List<GraphEventCreate> Created { get; } = [];

    public ValueTask<GraphEventPage> GetEventsAsync(string graphToken, DateTime fromUtc, DateTime toUtc, int top, CancellationToken cancellationToken)
    {
        ListCalls.Add((fromUtc, toUtc, top));
        return Failure is null ? ValueTask.FromResult(Page) : ValueTask.FromException<GraphEventPage>(Failure);
    }

    public Dictionary<string, GraphEvent> Events { get; } = [];

    public List<(string Id, GraphEventUpdate Update)> Updates { get; } = [];

    public List<(string Id, string Action, GraphEventActionBody? Body)> Actions { get; } = [];

    public List<GraphUser> Users { get; set; } = [];

    public List<string> Searches { get; } = [];

    // The users found by a search text; Users for every text when it is not set
    public Func<string, List<GraphUser>>? UsersBySearch { get; set; }

    // Reads an event instead of Events when it is set
    public Func<string, GraphEvent>? GetEventOverride { get; set; }

    public ValueTask<GraphEvent> GetEventAsync(string graphToken, string eventId, CancellationToken cancellationToken)
        =>
        GetEventOverride is not null
            ? GetEventSafe(eventId)
            :
        Events.TryGetValue(eventId, out var value)
            ? ValueTask.FromResult(value)
            : ValueTask.FromException<GraphEvent>(new GraphApiException(System.Net.HttpStatusCode.NotFound, "not found"));

    private ValueTask<GraphEvent> GetEventSafe(string eventId)
    {
        try
        {
            return ValueTask.FromResult(GetEventOverride!.Invoke(eventId));
        }
        catch (GraphApiException exception)
        {
            return ValueTask.FromException<GraphEvent>(exception);
        }
    }

    public ValueTask<GraphEvent> UpdateEventAsync(string graphToken, string eventId, GraphEventUpdate update, CancellationToken cancellationToken)
    {
        Updates.Add((eventId, update));
        var current = Events[eventId];

        return ValueTask.FromResult(current with
        {
            Subject = update.Subject ?? current.Subject,
            Start = update.Start ?? current.Start,
            End = update.End ?? current.End
        });
    }

    public ValueTask PostEventActionAsync(string graphToken, string eventId, string action, GraphEventActionBody? body, CancellationToken cancellationToken)
    {
        Actions.Add((eventId, action, body));
        return ValueTask.CompletedTask;
    }

    public GraphProfile Profile { get; set; } = new(new("User", "user@example.com", null, null), null, []);

    public ValueTask<GraphProfile> GetMyProfileAsync(string graphToken, CancellationToken cancellationToken)
        =>
        ValueTask.FromResult(Profile);

    public List<GraphSchedule> Schedules { get; set; } = [];

    public List<(IReadOnlyList<string> Addresses, DateTime FromUtc, DateTime ToUtc)> ScheduleCalls { get; } = [];

    public ValueTask<IReadOnlyList<GraphSchedule>> GetScheduleAsync(
        string graphToken, IReadOnlyList<string> addresses, DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken)
    {
        ScheduleCalls.Add((addresses, fromUtc, toUtc));
        return Failure is null
            ? ValueTask.FromResult<IReadOnlyList<GraphSchedule>>(Schedules)
            : ValueTask.FromException<IReadOnlyList<GraphSchedule>>(Failure);
    }

    public string? MailboxTimeZone { get; set; }

    public Exception? MailboxTimeZoneFailure { get; set; }

    public int MailboxTimeZoneCalls { get; private set; }

    public ValueTask<string?> GetMailboxTimeZoneAsync(string graphToken, CancellationToken cancellationToken)
    {
        MailboxTimeZoneCalls++;
        return MailboxTimeZoneFailure is null ? ValueTask.FromResult(MailboxTimeZone) : ValueTask.FromException<string?>(MailboxTimeZoneFailure);
    }

    public ValueTask<IReadOnlyList<GraphUser>> SearchUsersAsync(string graphToken, string text, int top, CancellationToken cancellationToken)
    {
        Searches.Add(text);
        return ValueTask.FromResult<IReadOnlyList<GraphUser>>(UsersBySearch?.Invoke(text) ?? Users);
    }

    public ValueTask<GraphEvent> CreateEventAsync(string graphToken, GraphEventCreate request, CancellationToken cancellationToken)
    {
        Created.Add(request);

        if (Failure is not null)
        {
            return ValueTask.FromException<GraphEvent>(Failure);
        }

        return ValueTask.FromResult(new GraphEvent
        {
            Id = "created-id",
            Subject = request.Subject,
            Start = request.Start,
            End = request.End,
            IsOnlineMeeting = request.IsOnlineMeeting,
            OnlineMeeting = request.IsOnlineMeeting ? new("https://teams.example/join") : null
        });
    }
}

internal sealed class FakeTimeZoneProvider : IUserTimeZoneProvider
{
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");

    public ValueTask<TimeZoneInfo> GetAsync(string graphToken, string? userKey, CancellationToken cancellationToken)
        =>
        ValueTask.FromResult(Zone);
}

internal static class TestOption
{
    // Generated for every run: no secret, even a fake one, is kept in the repository
    internal static readonly string ClientSecret = Guid.NewGuid().ToString("N");

    internal static readonly CalendarMcpOption Value = new()
    {
        TenantId = "tenant-id",
        ClientId = "client-id",
        Audiences = ["client-id", "api://client-id"],
        AllowedClientIds = ["client-id"],
        ClientSecret = ClientSecret,
        TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow"),
        GraphBaseAddress = new("https://graph.example/v1.0/")
    };
}
