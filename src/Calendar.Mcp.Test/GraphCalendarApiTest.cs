using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class GraphCalendarApiTest
{
    private const string EventJson =
        """
        {
          "id": "event-id",
          "subject": "Planning",
          "start": { "dateTime": "2026-12-01T07:00:00.0000000", "timeZone": "UTC" },
          "end": { "dateTime": "2026-12-01T08:00:00.0000000", "timeZone": "UTC" },
          "isAllDay": false,
          "isCancelled": false,
          "location": { "displayName": "Room 1" },
          "organizer": { "emailAddress": { "name": "Ivan", "address": "ivan@example.com" } },
          "attendees": [ { "type": "required", "status": { "response": "accepted" }, "emailAddress": { "name": "Anna", "address": "anna@example.com" } } ],
          "isOnlineMeeting": true,
          "onlineMeeting": { "joinUrl": "https://teams.example/join" },
          "bodyPreview": "Project: Alpha",
          "webLink": "https://outlook.example/event"
        }
        """;

    [Fact]
    public static async Task GetEventsAsync_ExpectCalendarViewRequestInUtcAndParsedEvents()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => FakeHttpMessageHandler.Json($$"""{"value":[{{EventJson}}],"@odata.nextLink":"https://graph.example/next"}"""));

        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));

        var page = await api.GetEventsAsync(
            "graph-token",
            new(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            new(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
            1,
            TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("Bearer graph-token", request.Authorization);
        Assert.Equal("https://graph.example/v1.0/me/calendarView", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Contains("startDateTime=2026-12-01T00%3A00%3A00", request.Uri.Query, StringComparison.Ordinal);
        Assert.Contains("endDateTime=2026-12-02T00%3A00%3A00", request.Uri.Query, StringComparison.Ordinal);
        Assert.Contains("$top=1", Uri.UnescapeDataString(request.Uri.Query), StringComparison.Ordinal);
        Assert.Contains(
            $"$expand=singleValueExtendedProperties($filter=id eq '{MeetingProject.IdPropertyId}'",
            Uri.UnescapeDataString(request.Uri.Query),
            StringComparison.Ordinal);
        Assert.Contains("outlook.timezone=\"UTC\"", request.Headers, StringComparison.Ordinal);

        Assert.Equal("https://graph.example/next", page.NextLink);

        var actual = Assert.Single(page.Value);
        Assert.Equal("event-id", actual.Id);
        Assert.Equal("2026-12-01T07:00:00.0000000", actual.Start?.DateTime);
        Assert.Equal("Room 1", actual.Location?.DisplayName);
        Assert.Equal("anna@example.com", Assert.Single(actual.Attendees!).EmailAddress?.Address);
        Assert.Equal("accepted", actual.Attendees![0].Status?.Response);
        Assert.Equal("https://teams.example/join", actual.OnlineMeeting?.JoinUrl);
        Assert.Equal("Project: Alpha", actual.BodyPreview);
    }

    [Fact]
    public static async Task GetEventsAsync_SeveralPages_ExpectPagesAreReadUntilMaxCount()
    {
        var handler = new FakeHttpMessageHandler(
            request => request.RequestUri!.AbsoluteUri.Contains("page=2", StringComparison.Ordinal)
                ? FakeHttpMessageHandler.Json(Page(3, "page2", null))
                : FakeHttpMessageHandler.Json(Page(3, "page1", "https://graph.example/v1.0/me/calendarView?page=2")));

        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));

        var all = await api.GetEventsAsync("graph-token", DateTime.UtcNow, DateTime.UtcNow.AddDays(1), 10, TestContext.Current.CancellationToken);
        Assert.Equal(6, all.Value.Count);
        Assert.Null(all.NextLink);
        Assert.All(handler.Requests, static request => Assert.Equal("Bearer graph-token", request.Authorization));

        var limited = await api.GetEventsAsync("graph-token", DateTime.UtcNow, DateTime.UtcNow.AddDays(1), 4, TestContext.Current.CancellationToken);
        Assert.Equal(["page1-0", "page1-1", "page1-2", "page2-0"], limited.Value.Select(static item => item.Id!));
        Assert.NotNull(limited.NextLink);
    }

    [Fact]
    public static async Task GetEventsAsync_NextLinkToAnotherHost_ExpectTokenIsNotSentThere()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => FakeHttpMessageHandler.Json(Page(2, "page1", "https://evil.example/collect")));

        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));

        _ = await Assert.ThrowsAsync<GraphApiException>(
            async () => await api.GetEventsAsync("graph-token", DateTime.UtcNow, DateTime.UtcNow.AddDays(1), 10, TestContext.Current.CancellationToken));

        Assert.All(handler.Requests, static request => Assert.Equal("graph.example", request.Uri.Host));
    }

    [Fact]
    public static async Task SearchUsersAsync_ExpectAdvancedQueryWithoutQuotesOfUser()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => FakeHttpMessageHandler.Json("""{"value":[{"displayName":"Anna Petrova","mail":"anna@example.com","jobTitle":"Analyst"}]}"""));

        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));
        var actual = await api.SearchUsersAsync("graph-token", "An\"na", 10, TestContext.Current.CancellationToken);

        Assert.Equal("anna@example.com", Assert.Single(actual).Mail);

        var request = Assert.Single(handler.Requests);
        var query = Uri.UnescapeDataString(request.Uri.Query);

        Assert.Equal("https://graph.example/v1.0/users", request.Uri.GetLeftPart(UriPartial.Path));
        Assert.Contains("$search=\"displayName:Anna\" OR \"mail:Anna\"", query, StringComparison.Ordinal);
        Assert.Contains("$count=true", query, StringComparison.Ordinal);
        Assert.Contains("ConsistencyLevel: eventual", request.Headers, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("cancel", "POST", "https://graph.example/v1.0/me/events/a%2Fb%3D/cancel")]
    [InlineData("tentativelyAccept", "POST", "https://graph.example/v1.0/me/events/a%2Fb%3D/tentativelyAccept")]
    [InlineData("delete", "DELETE", "https://graph.example/v1.0/me/events/a%2Fb%3D")]
    public static async Task PostEventActionAsync_ExpectActionUrlWithEscapedId(string action, string expectedMethod, string expectedUrl)
    {
        var handler = new FakeHttpMessageHandler(static _ => new HttpResponseMessage(HttpStatusCode.Accepted));
        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));

        await api.PostEventActionAsync("graph-token", "a/b=", action, new() { Comment = "Sorry" }, TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(expectedMethod, request.Method.Method);
        Assert.Equal(expectedUrl, request.Uri.AbsoluteUri);
    }

    [Fact]
    public static async Task GetEventAsync_ExpectTextBodyAndChangeFields()
    {
        var handler = new FakeHttpMessageHandler(static _ => FakeHttpMessageHandler.Json(EventJson));
        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));

        _ = await api.GetEventAsync("graph-token", "event-id", TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Contains("isOrganizer,seriesMasterId,recurrence,body", Uri.UnescapeDataString(request.Uri.Query), StringComparison.Ordinal);
        Assert.Contains("outlook.body-content-type=\"text\"", request.Headers, StringComparison.Ordinal);
    }

    private static string Page(int count, string prefix, string? nextLink)
    {
        var items = string.Join(
            ',',
            Enumerable.Range(0, count).Select(index =>
                "{\"id\":\"" + prefix + "-" + index +
                "\",\"start\":{\"dateTime\":\"2026-12-01T07:00:00\",\"timeZone\":\"UTC\"},\"end\":{\"dateTime\":\"2026-12-01T08:00:00\",\"timeZone\":\"UTC\"}}"));

        return nextLink is null
            ? $$"""{"value":[{{items}}]}"""
            : $$"""{"value":[{{items}}],"@odata.nextLink":"{{nextLink}}"}""";
    }

    [Fact]
    public static async Task CreateEventAsync_ExpectPostWithEventBodyWithoutNulls()
    {
        var handler = new FakeHttpMessageHandler(static _ => FakeHttpMessageHandler.Json(EventJson, HttpStatusCode.Created));
        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));

        var created = await api.CreateEventAsync(
            "graph-token",
            new()
            {
                Subject = "Planning",
                Start = new("2026-12-01T07:00:00", "UTC"),
                End = new("2026-12-01T08:00:00", "UTC"),
                Attendees = [new(new("anna@example.com"), "required")],
                IsOnlineMeeting = true,
                OnlineMeetingProvider = "teamsForBusiness"
            },
            TestContext.Current.CancellationToken);

        Assert.Equal("event-id", created.Id);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://graph.example/v1.0/me/events", request.Uri.AbsoluteUri);

        using var body = JsonDocument.Parse(request.Body);
        var root = body.RootElement;

        Assert.Equal("Planning", root.GetProperty("subject").GetString());
        Assert.Equal("2026-12-01T07:00:00", root.GetProperty("start").GetProperty("dateTime").GetString());
        Assert.Equal("UTC", root.GetProperty("start").GetProperty("timeZone").GetString());
        Assert.Equal("anna@example.com", root.GetProperty("attendees")[0].GetProperty("emailAddress").GetProperty("address").GetString());
        Assert.Equal("required", root.GetProperty("attendees")[0].GetProperty("type").GetString());
        Assert.True(root.GetProperty("isOnlineMeeting").GetBoolean());
        Assert.Equal("teamsForBusiness", root.GetProperty("onlineMeetingProvider").GetString());
        Assert.False(root.TryGetProperty("body", out _));
        Assert.False(root.TryGetProperty("location", out _));
    }

    [Fact]
    public static async Task GetEventsAsync_GraphReturnsError_ExpectGraphApiExceptionWithCode()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => FakeHttpMessageHandler.Json(
                """{"error":{"code":"ErrorAccessDenied","message":"Access is denied."}}""", HttpStatusCode.Forbidden));

        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));

        var exception = await Assert.ThrowsAsync<GraphApiException>(
            async () => await api.GetEventsAsync("graph-token", DateTime.UtcNow, DateTime.UtcNow.AddDays(1), 10, TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Contains("ErrorAccessDenied", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public static async Task GetScheduleAsync_ExpectScheduleRequestInUtcAndParsedSchedules()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => FakeHttpMessageHandler.Json(
                """
                {
                  "value": [
                    {
                      "scheduleId": "anna@example.com",
                      "availabilityView": "0020",
                      "scheduleItems": [
                        {
                          "isPrivate": false,
                          "status": "busy",
                          "subject": "Planning",
                          "start": { "dateTime": "2026-12-10T07:00:00.0000000", "timeZone": "UTC" },
                          "end": { "dateTime": "2026-12-10T08:00:00.0000000", "timeZone": "UTC" }
                        }
                      ],
                      "workingHours": {
                        "daysOfWeek": [ "monday", "friday" ],
                        "startTime": "09:00:00.0000000",
                        "endTime": "18:00:00.0000000",
                        "timeZone": { "name": "Russian Standard Time" }
                      }
                    },
                    { "scheduleId": "guest@other.example", "error": { "message": "Not found", "responseCode": "ErrorMailRecipientNotFound" } }
                  ]
                }
                """));

        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));

        var actual = await api.GetScheduleAsync(
            "graph-token",
            ["anna@example.com", "guest@other.example"],
            new(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc),
            new(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc),
            TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("Bearer graph-token", request.Authorization);
        Assert.Equal("https://graph.example/v1.0/me/calendar/getSchedule", request.Uri.AbsoluteUri);
        Assert.Contains("outlook.timezone=\"UTC\"", request.Headers, StringComparison.Ordinal);

        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(
            ["anna@example.com", "guest@other.example"],
            body.RootElement.GetProperty("schedules").EnumerateArray().Select(static item => item.GetString()));
        Assert.Equal("2026-12-10T00:00:00", body.RootElement.GetProperty("startTime").GetProperty("dateTime").GetString());
        Assert.Equal("UTC", body.RootElement.GetProperty("startTime").GetProperty("timeZone").GetString());
        Assert.Equal("2026-12-11T00:00:00", body.RootElement.GetProperty("endTime").GetProperty("dateTime").GetString());
        Assert.True(body.RootElement.GetProperty("availabilityViewInterval").GetInt32() > 0);

        Assert.Equal(2, actual.Count);
        Assert.Equal("anna@example.com", actual[0].ScheduleId);

        var item = Assert.Single(actual[0].ScheduleItems!);
        Assert.Equal("busy", item.Status);
        Assert.Equal("Planning", item.Subject);
        Assert.Equal("2026-12-10T07:00:00.0000000", item.Start?.DateTime);

        Assert.Equal(["monday", "friday"], actual[0].WorkingHours?.DaysOfWeek);
        Assert.Equal("Russian Standard Time", actual[0].WorkingHours?.TimeZone?.Name);
        Assert.Equal("ErrorMailRecipientNotFound", actual[1].Error?.ResponseCode);
    }
}
