using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class CalendarDetailsTest
{
    [Fact]
    public static async Task GetMyProfileAsync_ExpectUserManagerAndReportsWithDepartments()
    {
        var context = new DetailsContext();
        context.Graph.Profile = new(
            new("Pavel Moskovoy", "pm@example.com", "CTO", "HQ"),
            new("Michael Golovastikov", "mg@example.com", "CEO", "HQ"),
            [
                new("Marat Mangushev", "mm@example.com", "BizApps Developer", "Microsoft Business Solutions"),
                new("No Mail", null, null, "X5") { UserPrincipalName = "nomail@example.com" }
            ]);

        var actual = await context.Service.GetMyProfileAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Pavel Moskovoy", actual.Name);
        Assert.Equal("HQ", actual.Department);
        Assert.Equal(new Person("Michael Golovastikov", "mg@example.com", "CEO", "HQ"), actual.Manager);
        Assert.Equal(
            [
                new Person("Marat Mangushev", "mm@example.com", "BizApps Developer", "Microsoft Business Solutions"),
                new Person("No Mail", "nomail@example.com", null, "X5")
            ],
            actual.DirectReports);
    }

    [Fact]
    public static async Task GetMyProfileAsync_NoManagerAndNoMail_ExpectNullManagerAndAddressFromToken()
    {
        var context = new DetailsContext();
        context.Graph.Profile = new(new("User", null, null, null), null, []);

        var actual = await context.Service.GetMyProfileAsync(TestContext.Current.CancellationToken);

        Assert.Null(actual.Manager);
        Assert.Empty(actual.DirectReports);
        Assert.Equal("user@example.com", actual.Email);
    }

    [Fact]
    public static async Task GetMeetingAsync_InvitationOfAnotherOrganizer_ExpectFullCardWithoutOrganizerAmongAttendees()
    {
        var context = new DetailsContext();
        context.Graph.Events["one"] = new()
        {
            Id = "one",
            Type = "occurrence",
            Subject = "Sync",
            Start = new("2026-12-03T13:00:00", "UTC"),
            End = new("2026-12-03T13:30:00", "UTC"),
            IsOrganizer = false,
            IsOnlineMeeting = true,
            OnlineMeeting = new("https://teams.example/join"),
            WebLink = "https://outlook.example/event",
            Organizer = new(new("pm@example.com", "Pavel Moskovoy")),
            Attendees =
            [
                new(new("PM@example.com", "Pavel Moskovoy"), "required", new("none")),
                new(new("user@example.com", "Me"), "required", new("none")),
                new(new("anna@example.com", "Anna Petrova"), "required", new("accepted"))
            ],
            ResponseStatus = new("tentativelyAccepted"),
            Body = new("text", "  Agenda: plan  "),
            SingleValueExtendedProperties = [new(MeetingProject.TimesheetCommentPropertyId, "#Sync")]
        };

        var actual = await context.Service.GetMeetingAsync(new("one", null, null), TestContext.Current.CancellationToken);

        Assert.Equal("Sync", actual.Subject);
        Assert.Equal("Sync (2026-12-03 16:00)", actual.Name);
        Assert.Equal("2026-12-03T16:00:00+03:00", actual.Start);
        Assert.Equal("Europe/Moscow", actual.TimeZone);
        Assert.Equal("UTC+3", actual.UtcOffset);
        Assert.True(actual.IsRecurring);
        Assert.False(actual.IsOrganizer);
        Assert.Equal(new MeetingPerson("Pavel Moskovoy", "pm@example.com"), actual.Organizer);
        Assert.Equal(
            [new MeetingDetailsAttendee("Me", "user@example.com", "none", true), new MeetingDetailsAttendee("Anna Petrova", "anna@example.com", "accepted", false)],
            actual.Attendees);
        Assert.Equal("tentativelyAccepted", actual.MyResponse);
        Assert.Equal("https://teams.example/join", actual.JoinUrl);
        Assert.Equal("https://outlook.example/event", actual.WebLink);
        Assert.Equal("Agenda: plan", actual.Description);
        Assert.Equal("#Sync", actual.TimesheetComment);
    }

    [Fact]
    public static async Task GetMeetingAsync_ProjectLineInText_ExpectDescriptionWithoutIt()
    {
        var context = new DetailsContext();
        context.Graph.Events["one"] = new()
        {
            Id = "one",
            Type = "singleInstance",
            Subject = "X5. Meeting with Marketing",
            Start = new("2026-12-04T12:30:00", "UTC"),
            End = new("2026-12-04T13:00:00", "UTC"),
            Body = new("text", "https://x5group.ktalk.ru/1\r\n\r\nПроект: X5\r\n\r\nПроект: X5"),
            SingleValueExtendedProperties =
            [
                new(MeetingProject.IdPropertyId, "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65"),
                new(MeetingProject.TypePropertyId, "Project"),
                new(MeetingProject.NamePropertyId, "X5")
            ]
        };

        var actual = await context.Service.GetMeetingAsync(new("one", null, null), TestContext.Current.CancellationToken);

        Assert.Equal("X5", actual.Project?.Name);
        Assert.Equal("https://x5group.ktalk.ru/1", actual.Description);
    }

    [Fact]
    public static async Task GetMeetingAsync_MeetingSetInAnotherTimeZone_ExpectOriginalTime()
    {
        var context = new DetailsContext();
        context.Graph.Events["one"] = new()
        {
            Id = "one",
            Type = "occurrence",
            Subject = "Sync",
            Start = new("2026-12-03T13:00:00", "UTC"),
            End = new("2026-12-03T13:30:00", "UTC"),
            OriginalStartTimeZone = "Israel Standard Time"
        };

        var actual = await context.Service.GetMeetingAsync(new("one", null, null), TestContext.Current.CancellationToken);

        Assert.Equal("2026-12-03T16:00:00+03:00", actual.Start);
        Assert.Equal(new OriginalMeetingTime("Asia/Jerusalem", "UTC+2", "2026-12-03T15:00:00+02:00", "2026-12-03T15:30:00+02:00"), actual.Original);
    }

    [Theory]
    [InlineData("Russian Standard Time")]
    [InlineData("Europe/Moscow")]
    [InlineData("tzone://Microsoft/Custom")]
    [InlineData(null)]
    public static async Task GetMeetingAsync_MeetingSetInUserTimeZoneOrUnknownZone_ExpectNoOriginalTime(string? timeZone)
    {
        var context = new DetailsContext();
        context.Graph.Events["one"] = new()
        {
            Id = "one",
            Type = "occurrence",
            Subject = "Sync",
            Start = new("2026-12-03T13:00:00", "UTC"),
            End = new("2026-12-03T13:30:00", "UTC"),
            OriginalStartTimeZone = timeZone
        };

        var actual = await context.Service.GetMeetingAsync(new("one", null, null), TestContext.Current.CancellationToken);

        Assert.Null(actual.Original);
    }

    [Fact]
    public static async Task GetMeetingAsync_OwnMeetingWithLongText_ExpectNoMyResponseAndTextCut()
    {
        var context = new DetailsContext();
        context.Graph.Events["one"] = new()
        {
            Id = "one",
            Start = new("2026-12-03T13:00:00", "UTC"),
            End = new("2026-12-03T13:30:00", "UTC"),
            IsOrganizer = true,
            Organizer = new(new("user@example.com", "Me")),
            ResponseStatus = new("organizer"),
            Body = new("text", new string('a', 5000))
        };

        var actual = await context.Service.GetMeetingAsync(new("one", null, null), TestContext.Current.CancellationToken);

        Assert.Null(actual.MyResponse);
        Assert.Equal(4001, actual.Description!.Length);
    }

    [Fact]
    public static async Task GetMeetingAsync_TelemostLinkInText_ExpectJoinUrlAndTextWithoutLink()
    {
        var context = new DetailsContext();
        context.Graph.Events["one"] = new()
        {
            Id = "one",
            Start = new("2026-12-03T13:00:00", "UTC"),
            End = new("2026-12-03T13:30:00", "UTC"),
            IsOrganizer = true,
            Body = new("text", "Обсудить план\nhttps://telemost.yandex.ru/j/12345678901234")
        };

        var actual = await context.Service.GetMeetingAsync(new("one", null, null), TestContext.Current.CancellationToken);

        Assert.Equal("https://telemost.yandex.ru/j/12345678901234", actual.JoinUrl);
        Assert.Equal("Обсудить план", actual.Description);
    }

    [Fact]
    public static async Task GetMeetingAsync_OccurrenceOfSeries_ExpectRuleAndDatesOfSeries()
    {
        var context = new DetailsContext();
        context.Graph.Events["one"] = new()
        {
            Id = "one",
            Type = "occurrence",
            SeriesMasterId = "master",
            Start = new("2026-12-03T12:00:00", "UTC"),
            End = new("2026-12-03T12:30:00", "UTC"),
            IsOrganizer = true
        };
        context.Graph.Events["master"] = new()
        {
            Id = "master",
            Type = "seriesMaster",
            Start = new("2026-09-03T12:00:00", "UTC"),
            End = new("2026-09-03T12:30:00", "UTC"),
            Recurrence = new(
                new("weekly", 1) { DaysOfWeek = ["thursday"] },
                new("endDate", "2026-09-03", "Russian Standard Time") { EndDate = "2026-12-31" })
        };

        var actual = await context.Service.GetMeetingAsync(new("one", null, null), TestContext.Current.CancellationToken);

        var series = Assert.IsType<MeetingSeries>(actual.Series);
        Assert.Equal(("weekly", 1, "2026-09-03", "2026-12-31", (int?)null), (series.Repeat, series.Interval, series.StartDate, series.EndDate, series.Count));
        Assert.Equal(["thursday"], series.DaysOfWeek);
    }

    [Fact]
    public static async Task GetMeetingAsync_SingleMeeting_ExpectNoSeries()
    {
        var context = new DetailsContext();
        context.Graph.Events["one"] = new()
        {
            Id = "one",
            Start = new("2026-12-03T12:00:00", "UTC"),
            End = new("2026-12-03T12:30:00", "UTC"),
            IsOrganizer = true
        };

        var actual = await context.Service.GetMeetingAsync(new("one", null, null), TestContext.Current.CancellationToken);

        Assert.Null(actual.Series);
    }

    [Theory]
    [InlineData("")]
    [InlineData("missing")]
    public static async Task GetMeetingAsync_NoOrUnknownId_ExpectCalendarRequestException(string id)
    {
        var context = new DetailsContext();
        _ = await Assert.ThrowsAsync<CalendarRequestException>(async () => await context.Service.GetMeetingAsync(new(id, null, null), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(3, 0, "UTC+3")]
    [InlineData(5, 30, "UTC+5:30")]
    [InlineData(-4, 0, "UTC-4")]
    [InlineData(0, 0, "UTC+0")]
    public static void FormatOffset_ExpectShortOffset(int hours, int minutes, string expected)
        =>
        Assert.Equal(expected, CalendarService.FormatOffset(new TimeSpan(hours, hours < 0 ? -minutes : minutes, 0)));

    [Fact]
    public static async Task GraphGetMyProfileAsync_UserWithoutManager_ExpectProfileAndNullManager()
    {
        var handler = new FakeHttpMessageHandler(
            static request => request.RequestUri!.AbsolutePath switch
            {
                "/v1.0/me" => FakeHttpMessageHandler.Json("""{"displayName":"Marat","mail":"mm@example.com","department":"Microsoft Business Solutions"}"""),
                "/v1.0/me/manager" => FakeHttpMessageHandler.Json("""{"error":{"code":"Request_ResourceNotFound"}}""", HttpStatusCode.NotFound),
                "/v1.0/me/directReports" => FakeHttpMessageHandler.Json("""{"value":[{"displayName":"Anna","mail":"anna@example.com","department":"X5"}]}"""),
                _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
            });

        var api = new GraphCalendarApi(new(handler), new("https://graph.example/v1.0/"));
        var actual = await api.GetMyProfileAsync("graph-token", TestContext.Current.CancellationToken);

        Assert.Equal("Microsoft Business Solutions", actual.Me.Department);
        Assert.Null(actual.Manager);
        Assert.Equal("X5", Assert.Single(actual.DirectReports).Department);
        Assert.All(handler.Requests, static request => Assert.Equal("Bearer graph-token", request.Authorization));
    }

    private sealed class DetailsContext
    {
        public FakeGraphCalendarApi Graph { get; } = new();

        public CalendarService Service { get; }

        public DetailsContext()
            =>
            Service = new(new FakeUserTokenAccessor(), new FakeOboTokenClient(), Graph, new FakeTimeZoneProvider(), TestOption.Value, NullLogger<CalendarService>.Instance);
    }
}
