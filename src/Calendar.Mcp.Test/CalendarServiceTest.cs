using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class CalendarServiceTest
{
    [Fact]
    public static async Task ListMeetingsAsync_ExpectUtcPeriodAndMeetingsInCalendarTimeZone()
    {
        var context = new ServiceContext();
        context.Graph.Page = new()
        {
            Value =
            [
                new()
                {
                    Id = "event-id",
                    Subject = "Planning",
                    Start = new("2026-12-01T07:00:00.0000000", "UTC"),
                    End = new("2026-12-01T08:00:00.0000000", "UTC"),
                    Organizer = new(new("ivan@example.com", "Ivan")),
                    Attendees = [new(new("anna@example.com", "anna@example.com"), "required", new("accepted"))],
                    IsOnlineMeeting = true,
                    OnlineMeeting = new("https://teams.example/join"),
                    BodyPreview = "  Project: Alpha  "
                }
            ],
            NextLink = "https://graph.example/next"
        };

        var actual = await context.Service.ListMeetingsAsync(
            "2026-12-01T00:00:00", "2026-12-02T00:00:00+03:00", TestContext.Current.CancellationToken);

        var call = Assert.Single(context.Graph.ListCalls);
        Assert.Equal(new DateTime(2026, 11, 30, 21, 0, 0, DateTimeKind.Utc), call.FromUtc);
        Assert.Equal(new DateTime(2026, 12, 1, 21, 0, 0, DateTimeKind.Utc), call.ToUtc);
        Assert.Equal(300, call.Top);
        Assert.Equal("user-token", Assert.Single(context.Obo.UserTokens));

        Assert.Equal("Europe/Moscow", actual.TimeZone);
        Assert.True(actual.HasMore);

        var meeting = Assert.Single(actual.Meetings);
        Assert.Equal("2026-12-01T10:00:00+03:00", meeting.Start);
        Assert.Equal("2026-12-01T11:00:00+03:00", meeting.End);
        Assert.Equal("Planning (2026-12-01 10:00)", meeting.Name);
        Assert.Equal("Ivan", meeting.Organizer);
        Assert.Equal(new MeetingAttendee("anna@example.com", "accepted"), Assert.Single(meeting.Attendees!));
        Assert.Equal("https://teams.example/join", meeting.JoinUrl);
        Assert.Equal("Project: Alpha", meeting.Description);
    }

    [Theory]
    [InlineData("yesterday", "2026-12-02T00:00:00")]
    [InlineData("2026-12-02T00:00:00", "2026-12-01T00:00:00")]
    [InlineData("2026-12-01T00:00:00", "2027-03-01T00:00:00")]
    public static async Task ListMeetingsAsync_InvalidPeriod_ExpectCalendarRequestExceptionWithoutGraphCall(string from, string to)
    {
        var context = new ServiceContext();

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.ListMeetingsAsync(from, to, TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.ListCalls);
    }

    [Fact]
    public static async Task ListMeetingsAsync_OrganizerByAnotherAliasOfUser_ExpectOrganizerByOutlook()
    {
        var context = new ServiceContext();
        context.Graph.Page = new()
        {
            Value =
            [
                new()
                {
                    Id = "event-id",
                    Start = new("2026-12-04T13:30:00.0000000", "UTC"),
                    End = new("2026-12-04T14:30:00.0000000", "UTC"),
                    Organizer = new(new("p.moskovoy@example.com", "Pavel Moskovoy")),
                    IsOrganizer = true
                }
            ]
        };

        var actual = await context.Service.ListMeetingsAsync("2026-12-04T00:00", "2026-12-05T00:00", TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(actual.Meetings).IsOrganizer);
    }

    [Fact]
    public static async Task ListMeetingsAsync_UserOrganizesTeamsMeeting_ExpectNamesOnlyWithoutUserAndTeamsPlace()
    {
        var context = new ServiceContext();
        context.Graph.Page = new()
        {
            Value =
            [
                new()
                {
                    Id = "event-id",
                    Start = new("2026-12-01T07:00:00.0000000", "UTC"),
                    End = new("2026-12-01T08:00:00.0000000", "UTC"),
                    IsOnlineMeeting = true,
                    Location = new("Собрание Microsoft Teams"),
                    Organizer = new(new("USER@example.com", "Me")),
                    Attendees =
                    [
                        new(new("user@example.com", "Me")),
                        new(new("anna@example.com", "Anna Petrova")),
                        new(new("noname@example.com"))
                    ]
                },
                new()
                {
                    Id = "office",
                    Start = new("2026-12-01T09:00:00.0000000", "UTC"),
                    End = new("2026-12-01T10:00:00.0000000", "UTC"),
                    Location = new("Room 1"),
                    Organizer = new(new("ivan@example.com", "Ivan"))
                }
            ]
        };

        var actual = await context.Service.ListMeetingsAsync("2026-12-01T00:00", "2026-12-02T00:00", TestContext.Current.CancellationToken);

        var online = actual.Meetings[0];
        Assert.True(online.IsOrganizer);
        Assert.Null(online.Organizer);
        Assert.Null(online.Location);
        Assert.Equal(["Anna Petrova", "noname@example.com"], online.Attendees!.Select(static attendee => attendee.Name));

        var office = actual.Meetings[1];
        Assert.False(office.IsOrganizer);
        Assert.Equal("Ivan", office.Organizer);
        Assert.Equal("Room 1", office.Location);
    }

    [Theory]
    [InlineData(50, false)]
    [InlineData(51, true)]
    public static async Task ListMeetingsAsync_ManyMeetings_ExpectCompactMeetingsAboveThreshold(int count, bool expectedCompact)
    {
        var context = new ServiceContext();
        context.Graph.Page = new()
        {
            Value = Enumerable.Range(0, count).Select(static index => new GraphEvent
            {
                Id = "event-" + index,
                Subject = "Meeting " + index,
                Start = new("2026-12-01T07:00:00.0000000", "UTC"),
                End = new("2026-12-01T08:00:00.0000000", "UTC"),
                Location = new("Room"),
                Attendees = [new(new("anna@example.com"))],
                BodyPreview = "Text",
                SingleValueExtendedProperties =
                [
                    new(MeetingProject.IdPropertyId, "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65"),
                    new(MeetingProject.TypePropertyId, "Project"),
                    new(MeetingProject.NamePropertyId, "Alpha")
                ]
            }).ToList()
        };

        var actual = await context.Service.ListMeetingsAsync("2026-12-01T00:00", "2026-12-02T00:00", TestContext.Current.CancellationToken);

        Assert.Equal(expectedCompact, actual.IsCompact);
        Assert.Equal(count, actual.Meetings.Count);

        var meeting = actual.Meetings[0];
        Assert.Equal("Meeting 0", meeting.Subject);
        Assert.Equal("2026-12-01T10:00:00+03:00", meeting.Start);
        Assert.NotNull(meeting.Project);

        Assert.Equal(expectedCompact, meeting.Attendees is null);
        Assert.Equal(expectedCompact, meeting.Location is null);
        Assert.Equal(expectedCompact, meeting.Description is null);
    }

    [Fact]
    public static async Task CreateMeetingAsync_ExpectUtcEventWithTeamsAndUniqueAttendees()
    {
        var context = new ServiceContext();

        var actual = await context.Service.CreateMeetingAsync(
            new(
                Subject: " Planning ",
                Start: "2026-12-01T10:00",
                End: "2026-12-01T11:00:00+03:00",
                Attendees: ["anna@example.com", "ANNA@example.com", "petr@example.com"],
                Description: "Project: Alpha",
                Location: "Room 1",
                IsOnlineMeeting: true),
            TestContext.Current.CancellationToken);

        var created = Assert.Single(context.Graph.Created);
        Assert.Equal("Planning", created.Subject);
        // The meeting is saved in the time zone of the calendar by its Windows name
        Assert.Equal(new("2026-12-01T10:00:00", "Russian Standard Time"), created.Start);
        Assert.Equal(new("2026-12-01T11:00:00", "Russian Standard Time"), created.End);
        Assert.Null(created.Recurrence);
        Assert.False(actual.IsRecurring);
        Assert.Equal(new("text", "Project: Alpha"), created.Body);
        Assert.Equal(new("Room 1"), created.Location);
        Assert.Equal(2, created.Attendees!.Count);
        Assert.Equal("teamsForBusiness", created.OnlineMeetingProvider);

        Assert.Equal("created-id", actual.Id);
        Assert.Equal("2026-12-01T10:00:00+03:00", actual.Start);
        Assert.Equal("https://teams.example/join", actual.JoinUrl);
    }

    [Fact]
    public static async Task CreateMeetingAsync_WithProject_ExpectExtendedPropertiesTextLineAndProjectInResult()
    {
        var context = new ServiceContext();
        const string ProjectId = "839BB7EA-6E1F-4BA0-A5FB-A63769A20E65";

        var actual = await context.Service.CreateMeetingAsync(
            new("Planning", "2026-12-01T10:00", "2026-12-01T11:00", null, "Agenda", null, true)
            {
                ProjectId = ProjectId,
                ProjectType = "opportunity",
                ProjectName = " AMBY. CRM "
            },
            TestContext.Current.CancellationToken);

        var created = Assert.Single(context.Graph.Created);
        Assert.Equal(new("text", "Agenda\n\nСделка: AMBY. CRM"), created.Body);

        Assert.Equal(
            [
                new(MeetingProject.IdPropertyId, "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65"),
                new(MeetingProject.TypePropertyId, "Opportunity"),
                new(MeetingProject.NamePropertyId, "AMBY. CRM")
            ],
            created.SingleValueExtendedProperties!);

        Assert.Equal(new MeetingProject("839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", "Opportunity", "AMBY. CRM"), actual.Project);
    }

    [Fact]
    public static async Task CreateMeetingAsync_WithProjectAndTimesheetComment_ExpectHiddenCommentNotInText()
    {
        var context = new ServiceContext();
        const string ProjectId = "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65";

        var actual = await context.Service.CreateMeetingAsync(
            new("Planning", "2026-12-01T10:00", "2026-12-01T11:00", null, null, null, true)
            {
                ProjectId = ProjectId,
                ProjectType = "Project",
                ProjectName = "Alpha",
                TimesheetComment = " #Sync "
            },
            TestContext.Current.CancellationToken);

        var created = Assert.Single(context.Graph.Created);
        Assert.Equal(new("text", "Проект: Alpha"), created.Body);
        Assert.Contains(new GraphExtendedProperty(MeetingProject.TimesheetCommentPropertyId, "#Sync"), created.SingleValueExtendedProperties!);
        Assert.Equal(4, created.SingleValueExtendedProperties!.Count);
        Assert.Equal("#Sync", actual.TimesheetComment);
    }

    [Fact]
    public static async Task ListMeetingsAsync_MeetingWithTimesheetComment_ExpectComment()
    {
        var context = new ServiceContext();
        context.Graph.Page = new()
        {
            Value =
            [
                new()
                {
                    Id = "event-id",
                    Start = new("2026-12-01T07:00:00.0000000", "UTC"),
                    End = new("2026-12-01T08:00:00.0000000", "UTC"),
                    SingleValueExtendedProperties = [new(MeetingProject.TimesheetCommentPropertyId, "#Sync")]
                }
            ]
        };

        var actual = await context.Service.ListMeetingsAsync("2026-12-01T00:00", "2026-12-02T00:00", TestContext.Current.CancellationToken);

        Assert.Equal("#Sync", Assert.Single(actual.Meetings).TimesheetComment);
        Assert.Null(actual.Meetings[0].Project);
    }

    [Fact]
    public static async Task CreateMeetingAsync_WithProjectWithoutDescription_ExpectTextLineOnly()
    {
        var context = new ServiceContext();

        _ = await context.Service.CreateMeetingAsync(
            new("Planning", "2026-12-01T10:00", "2026-12-01T11:00", null, null, null, true)
            {
                ProjectId = Guid.NewGuid().ToString(),
                ProjectType = "Project",
                ProjectName = "E2E Role test"
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(new("text", "Проект: E2E Role test"), Assert.Single(context.Graph.Created).Body);
    }

    [Theory]
    [InlineData("not-a-guid", "Project", "Name")]
    [InlineData("839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", "Task", "Name")]
    [InlineData("839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", null, "Name")]
    [InlineData("839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", "Project", null)]
    [InlineData(null, "Project", "Name")]
    public static async Task CreateMeetingAsync_IncompleteProject_ExpectCalendarRequestException(string? id, string? type, string? name)
    {
        var context = new ServiceContext();

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.CreateMeetingAsync(
                new("Planning", "2026-12-01T10:00", "2026-12-01T11:00", null, null, null, true)
                {
                    ProjectId = id,
                    ProjectType = type,
                    ProjectName = name
                },
                TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.Created);
    }

    [Fact]
    public static async Task ListMeetingsAsync_MeetingWithProjectProperties_ExpectProject()
    {
        var context = new ServiceContext();
        context.Graph.Page = new()
        {
            Value =
            [
                new()
                {
                    Id = "with-project",
                    Start = new("2026-12-01T07:00:00.0000000", "UTC"),
                    End = new("2026-12-01T08:00:00.0000000", "UTC"),
                    SingleValueExtendedProperties =
                    [
                        new(MeetingProject.IdPropertyId, "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65"),
                        new(MeetingProject.TypePropertyId, "Lead"),
                        new(MeetingProject.NamePropertyId, "Test lead")
                    ]
                },
                new()
                {
                    Id = "without-project",
                    Start = new("2026-12-01T09:00:00.0000000", "UTC"),
                    End = new("2026-12-01T10:00:00.0000000", "UTC")
                }
            ]
        };

        var actual = await context.Service.ListMeetingsAsync("2026-12-01T00:00", "2026-12-02T00:00", TestContext.Current.CancellationToken);

        Assert.Equal(new MeetingProject("839bb7ea-6e1f-4ba0-a5fb-a63769a20e65", "Lead", "Test lead"), actual.Meetings[0].Project);
        Assert.Null(actual.Meetings[1].Project);
    }

    [Fact]
    public static async Task CreateMeetingAsync_EveryFridayUntilEndOfYear_ExpectWeeklySeries()
    {
        var context = new ServiceContext();

        // 2026-12-04 is a Friday
        var actual = await context.Service.CreateMeetingAsync(
            new("Weekly", "2026-12-04T17:30:00+03:00", "2026-12-04T18:00:00+03:00", null, null, null, true)
            {
                Repeat = "weekly",
                RepeatDays = ["Friday"],
                RepeatUntil = "2026-12-31"
            },
            TestContext.Current.CancellationToken);

        var recurrence = Assert.Single(context.Graph.Created).Recurrence!;
        Assert.Equal("weekly", recurrence.Pattern.Type);
        Assert.Equal(1, recurrence.Pattern.Interval);
        Assert.Equal(["friday"], recurrence.Pattern.DaysOfWeek!);
        Assert.Equal(new("endDate", "2026-12-04", "Russian Standard Time") { EndDate = "2026-12-31" }, recurrence.Range);

        Assert.True(actual.IsRecurring);
        Assert.Equal("2026-12-04T17:30:00+03:00", actual.Start);
    }

    [Fact]
    public static async Task CreateMeetingAsync_SeriesInNamedTimeZone_ExpectSeriesSavedInThatZone()
    {
        var context = new ServiceContext();

        // 13:30 in Israel is 14:30 in Moscow in December; the series keeps 13:30 in Israel after the clocks change there
        var actual = await context.Service.CreateMeetingAsync(
            new("Series", "2026-12-04T13:30", "2026-12-04T14:00", null, null, null, true)
            {
                TimeZone = "Asia/Jerusalem",
                Repeat = "weekly",
                RepeatUntil = "2027-12-31"
            },
            TestContext.Current.CancellationToken);

        var created = Assert.Single(context.Graph.Created);
        Assert.Equal(new("2026-12-04T13:30:00", "Israel Standard Time"), created.Start);
        Assert.Equal(new("2026-12-04T14:00:00", "Israel Standard Time"), created.End);
        Assert.Equal("Israel Standard Time", created.Recurrence!.Range.RecurrenceTimeZone);
        Assert.Equal("2026-12-04T14:30:00+03:00", actual.Start);
    }

    [Theory]
    [InlineData("2026-12-04T14:30", "friday", "first")]
    [InlineData("2027-01-07T14:30", "thursday", "first")]
    [InlineData("2026-12-08T14:30", "tuesday", "second")]
    [InlineData("2026-12-25T14:30", "friday", "last")]
    [InlineData("2026-12-25T14:30", "friday", "fourth")]
    public static async Task CreateMeetingAsync_MonthlyOnDayOfWeek_ExpectRelativeMonthlySeries(string start, string day, string week)
    {
        var context = new ServiceContext();

        _ = await context.Service.CreateMeetingAsync(
            new("Series", start, start[..11] + "15:00", null, null, null, true)
            {
                Repeat = "monthly",
                RepeatDays = [day],
                RepeatWeekOfMonth = week,
                RepeatUntil = "2027-12-31"
            },
            TestContext.Current.CancellationToken);

        var pattern = Assert.Single(context.Graph.Created).Recurrence!.Pattern;
        Assert.Equal("relativeMonthly", pattern.Type);
        Assert.Equal([day], pattern.DaysOfWeek!);
        Assert.Equal(week, pattern.Index);
        Assert.Null(pattern.DayOfMonth);
    }

    [Theory]
    [InlineData("2026-12-11T14:30", "friday", "first")]
    [InlineData("2026-12-04T14:30", "thursday", "first")]
    [InlineData("2026-12-18T14:30", "friday", "last")]
    [InlineData("2026-12-04T14:30", "friday", "fifth")]
    public static async Task CreateMeetingAsync_MonthlyOnWrongDayOfWeek_ExpectCalendarRequestException(string start, string day, string week)
    {
        var context = new ServiceContext();

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.CreateMeetingAsync(
                new("Series", start, start[..11] + "15:00", null, null, null, true)
                {
                    Repeat = "monthly",
                    RepeatDays = [day],
                    RepeatWeekOfMonth = week,
                    RepeatUntil = "2027-12-31"
                },
                TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.Created);
    }

    [Fact]
    public static async Task CreateMeetingAsync_UnknownTimeZone_ExpectCalendarRequestException()
    {
        var context = new ServiceContext();

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.CreateMeetingAsync(
                new("Sync", "2026-12-04T13:30", "2026-12-04T14:00", null, null, null, true) { TimeZone = "по мск" },
                TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.Created);
    }

    [Theory]
    [InlineData("daily", "daily", null)]
    [InlineData("weekdays", "weekly", "monday,tuesday,wednesday,thursday,friday")]
    [InlineData("weekly", "weekly", "friday")]
    [InlineData("MONTHLY", "absoluteMonthly", null)]
    public static async Task CreateMeetingAsync_RepeatWithCount_ExpectPatternAndNumberedRange(string repeat, string expectedType, string? expectedDays)
    {
        var context = new ServiceContext();

        _ = await context.Service.CreateMeetingAsync(
            new("Series", "2026-12-04T10:00", "2026-12-04T11:00", null, null, null, true) { Repeat = repeat, RepeatCount = 5 },
            TestContext.Current.CancellationToken);

        var recurrence = Assert.Single(context.Graph.Created).Recurrence!;
        Assert.Equal(expectedType, recurrence.Pattern.Type);
        Assert.Equal(expectedDays, recurrence.Pattern.DaysOfWeek is null ? null : string.Join(',', recurrence.Pattern.DaysOfWeek));
        Assert.Equal(expectedType is "absoluteMonthly" ? 4 : null, recurrence.Pattern.DayOfMonth);
        Assert.Equal("numbered", recurrence.Range.Type);
        Assert.Equal(5, recurrence.Range.NumberOfOccurrences);
    }

    [Theory]
    [InlineData("yearly", null, null, "2026-12-31", null)]
    [InlineData("weekly", "monday", null, "2026-12-31", null)]
    [InlineData("weekly", "someday", null, "2026-12-31", null)]
    [InlineData("weekly", null, null, null, null)]
    [InlineData("weekly", null, null, "2026-12-31", 3)]
    [InlineData("weekly", null, null, "2026-12-01", null)]
    [InlineData("weekly", null, null, "31.12.2026", null)]
    [InlineData("weekly", null, null, "2029-12-31", null)]
    [InlineData("weekly", null, 0, "2026-12-31", null)]
    [InlineData("weekly", null, null, null, 500)]
    [InlineData(null, null, null, "2026-12-31", null)]
    public static async Task CreateMeetingAsync_InvalidSeries_ExpectCalendarRequestException(
        string? repeat, string? day, int? interval, string? until, int? count)
    {
        var context = new ServiceContext();

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.CreateMeetingAsync(
                new("Series", "2026-12-04T10:00", "2026-12-04T11:00", null, null, null, true)
                {
                    Repeat = repeat,
                    RepeatDays = day is null ? null : [day],
                    RepeatInterval = interval,
                    RepeatUntil = until,
                    RepeatCount = count
                },
                TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.Created);
    }

    [Fact]
    public static async Task ListMeetingsAsync_OccurrenceOfSeries_ExpectIsRecurring()
    {
        var context = new ServiceContext();
        context.Graph.Page = new()
        {
            Value =
            [
                new() { Id = "occurrence", Type = "occurrence", Start = new("2026-12-04T14:30:00.0000000", "UTC"), End = new("2026-12-04T15:00:00.0000000", "UTC") },
                new() { Id = "single", Type = "singleInstance", Start = new("2026-12-04T16:00:00.0000000", "UTC"), End = new("2026-12-04T17:00:00.0000000", "UTC") }
            ]
        };

        var actual = await context.Service.ListMeetingsAsync("2026-12-04T00:00", "2026-12-05T00:00", TestContext.Current.CancellationToken);

        Assert.True(actual.Meetings[0].IsRecurring);
        Assert.False(actual.Meetings[1].IsRecurring);
    }

    [Fact]
    public static async Task CreateMeetingAsync_NotOnline_ExpectNoTeamsProvider()
    {
        var context = new ServiceContext();

        _ = await context.Service.CreateMeetingAsync(
            new("Lunch", "2026-12-01T13:00", "2026-12-01T14:00", null, null, null, IsOnlineMeeting: false),
            TestContext.Current.CancellationToken);

        var created = Assert.Single(context.Graph.Created);
        Assert.False(created.IsOnlineMeeting);
        Assert.Null(created.OnlineMeetingProvider);
        Assert.Null(created.Attendees);
        Assert.Null(created.Body);
    }

    [Theory]
    [InlineData("", "2026-12-01T10:00", "2026-12-01T11:00", "anna@example.com")]
    [InlineData("Planning", "2026-12-01T11:00", "2026-12-01T10:00", "anna@example.com")]
    [InlineData("Planning", "soon", "2026-12-01T10:00", "anna@example.com")]
    [InlineData("Planning", "2026-12-01T10:00", "2026-12-01T11:00", "Anna")]
    [InlineData("Planning", "2026-12-01T10:00", "2026-12-01T11:00", "Anna <anna@example.com>")]
    public static async Task CreateMeetingAsync_InvalidRequest_ExpectCalendarRequestExceptionWithoutGraphCall(
        string subject, string start, string end, string attendee)
    {
        var context = new ServiceContext();

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.CreateMeetingAsync(
                new(subject, start, end, [attendee], null, null, true), TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.Created);
    }

    [Fact]
    public static async Task ListMeetingsAsync_OboFails_ExpectCalendarRequestExceptionAboutPermission()
    {
        var context = new ServiceContext();
        context.Obo.Failure = new OboTokenException("invalid_grant. AADSTS65001");

        var exception = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.ListMeetingsAsync("2026-12-01T00:00", "2026-12-02T00:00", TestContext.Current.CancellationToken));

        Assert.Contains("permission", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("AADSTS", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public static async Task ListMeetingsAsync_GraphDenies_ExpectCalendarRequestException(HttpStatusCode statusCode)
    {
        var context = new ServiceContext();
        context.Graph.Failure = new GraphApiException(statusCode, "denied");

        var exception = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.ListMeetingsAsync("2026-12-01T00:00", "2026-12-02T00:00", TestContext.Current.CancellationToken));

        Assert.Contains("denied access", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public static async Task ListMeetingsAsync_GraphThrottlesAfterRetries_ExpectCalendarRequestExceptionThatForbidsRepeating()
    {
        var context = new ServiceContext();
        context.Graph.Failure = new GraphApiException(HttpStatusCode.TooManyRequests, "throttled");

        var exception = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.ListMeetingsAsync("2026-12-01T00:00", "2026-12-02T00:00", TestContext.Current.CancellationToken));

        Assert.Equal(CalendarService.ThrottledMessage, exception.Message);
        Assert.Contains("has NOT been done", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public static async Task ListMeetingsAsync_GraphFailsWithServerError_ExpectGraphApiException()
    {
        var context = new ServiceContext();
        context.Graph.Failure = new GraphApiException(HttpStatusCode.ServiceUnavailable, "unavailable");

        // A server failure is not the model's mistake, so it is not turned into a message for the model
        _ = await Assert.ThrowsAsync<GraphApiException>(
            async () => await context.Service.ListMeetingsAsync("2026-12-01T00:00", "2026-12-02T00:00", TestContext.Current.CancellationToken));
    }

    private sealed class ServiceContext
    {
        public FakeOboTokenClient Obo { get; } = new();

        public FakeGraphCalendarApi Graph { get; } = new();

        public FakeTimeZoneProvider Zone { get; } = new();

        public CalendarService Service { get; }

        public ServiceContext()
            =>
            Service = new(new FakeUserTokenAccessor(), Obo, Graph, Zone, TestOption.Value, NullLogger<CalendarService>.Instance);
    }
}
