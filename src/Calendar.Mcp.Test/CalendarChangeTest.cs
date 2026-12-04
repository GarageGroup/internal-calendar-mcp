using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class CalendarChangeTest
{
    private const string ProjectId = "839bb7ea-6e1f-4ba0-a5fb-a63769a20e65";

    [Fact]
    public static async Task FindPeopleAsync_ExpectPeopleWithAddressesOnly()
    {
        var context = new ChangeContext();
        context.Graph.Users =
        [
            new("Anna Petrova", "anna@example.com", "Analyst", "Delivery"),
            new("Shared room", null, null, null)
        ];

        var actual = await context.Service.FindPeopleAsync(" Anna ", TestContext.Current.CancellationToken);

        Assert.Equal([new Person("Anna Petrova", "anna@example.com", "Analyst", "Delivery")], actual);
        Assert.Equal("Anna", Assert.Single(context.Graph.Searches));
    }

    [Theory]
    [InlineData("Кристина Яковлева", "Kristina Yakovleva")]
    [InlineData("Кристина Яковлева", "Kristina Iakovleva")]
    [InlineData("Юлия Хабибуллина", "Iuliia Khabibullina")]
    [InlineData("Юлия Хабибуллина", "Yuliya Habibullina")]
    [InlineData("Юлия Хабибуллина", "Yuliya Khabibullina")]
    [InlineData("Мария Щукина", "Mariya Shchukina")]
    [InlineData("Артём Ильин", "Artem Ilin")]
    public static void NameTransliteration_CyrillicName_ExpectCommonLatinSpelling(string name, string expected)
        =>
        Assert.Contains(expected, NameTransliteration.GetVariants(name));

    [Fact]
    public static async Task FindPeopleAsync_CyrillicName_ExpectLatinSpellingIsFound()
    {
        var context = new ChangeContext();
        context.Graph.UsersBySearch = static text => text is "Kristina Yakovleva"
            ? [new("Kristina Yakovleva", "kyakovleva@example.com", null, null)]
            : [];

        var actual = await context.Service.FindPeopleAsync("Кристина Яковлева", TestContext.Current.CancellationToken);

        Assert.Equal("kyakovleva@example.com", Assert.Single(actual).Email);
        Assert.Equal("Кристина Яковлева", context.Graph.Searches[0]);
    }

    [Fact]
    public static async Task FindPeopleAsync_FullNameNotFound_ExpectSearchByLastName()
    {
        var context = new ChangeContext();
        context.Graph.UsersBySearch = static text => text is "Yakovleva"
            ? [new("Christina Yakovleva", "kyakovleva@example.com", null, null)]
            : [];

        var actual = await context.Service.FindPeopleAsync("Кристина Яковлева", TestContext.Current.CancellationToken);

        Assert.Equal("Christina Yakovleva", Assert.Single(actual).Name);
        Assert.Contains("Яковлева", context.Graph.Searches);
    }

    [Fact]
    public static async Task FindPeopleAsync_NameInAccusative_ExpectFoundByStemOfLastName()
    {
        var context = new ChangeContext();
        context.Graph.UsersBySearch = static text => text is "Iakovlev" or "Yakovlev"
            ? [new("Kristina Yakovleva", "kyakovleva@example.com", "Analyst", null)]
            : [];

        var actual = await context.Service.FindPeopleAsync("Кристину Яковлеву", TestContext.Current.CancellationToken);

        Assert.Equal("Kristina Yakovleva", Assert.Single(actual).Name);
        Assert.Contains("Яковлев", context.Graph.Searches);
    }

    [Theory]
    [InlineData("Яковлеву", "Яковлев")]
    [InlineData("Петровым", "Петров")]
    [InlineData("Ивановой", "Иванов")]
    [InlineData("Анна", null)]
    [InlineData("Smith", null)]
    public static void GetStem_ExpectWordWithoutCaseEnding(string word, string? expected)
        =>
        Assert.Equal(expected, CalendarService.GetStem(word));

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    public static async Task FindPeopleAsync_TooShortText_ExpectCalendarRequestException(string text)
    {
        var context = new ChangeContext();
        _ = await Assert.ThrowsAsync<CalendarRequestException>(async () => await context.Service.FindPeopleAsync(text, TestContext.Current.CancellationToken));
        Assert.Empty(context.Graph.Searches);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_OccurrenceNewStartOnly_ExpectDurationKeptInCalendarTimeZone()
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00");

        var actual = await context.Service.UpdateMeetingAsync(
            new("one", null) { Start = "2026-12-02T15:00:00+03:00" }, TestContext.Current.CancellationToken);

        var update = Assert.Single(context.Graph.Updates);
        Assert.Equal("one", update.Id);
        Assert.Equal(new("2026-12-02T15:00:00", "Russian Standard Time"), update.Update.Start);
        Assert.Equal(new("2026-12-02T16:00:00", "Russian Standard Time"), update.Update.End);
        Assert.Null(update.Update.Body);

        Assert.Equal("2026-12-02T15:00:00+03:00", actual.Start);
        Assert.Equal("2026-12-02T16:00:00+03:00", actual.End);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_SeriesNewTime_ExpectMasterIsChangedWithSameDuration()
    {
        var context = new ChangeContext();
        context.Graph.Events["occurrence"] = Meeting("occurrence", "occurrence", "2026-12-04T09:00:00", "2026-12-04T09:30:00") with { SeriesMasterId = "master" };
        context.Graph.Events["master"] = Meeting("master", "seriesMaster", "2026-11-30T09:00:00", "2026-11-30T09:30:00");

        _ = await context.Service.UpdateMeetingAsync(
            new("occurrence", "series") { StartTime = "15:00" }, TestContext.Current.CancellationToken);

        var update = Assert.Single(context.Graph.Updates);
        Assert.Equal("master", update.Id);
        Assert.Equal(new("2026-11-30T15:00:00", "Russian Standard Time"), update.Update.Start);
        Assert.Equal(new("2026-11-30T15:30:00", "Russian Standard Time"), update.Update.End);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_SeriesNewEndAndDays_ExpectRecurrenceIsChanged()
    {
        var context = new ChangeContext();
        context.Graph.Events["master"] = Meeting("master", "seriesMaster", "2026-11-30T09:00:00", "2026-11-30T09:30:00") with
        {
            Recurrence = new(
                new("weekly", 1) { DaysOfWeek = ["monday"], FirstDayOfWeek = "monday" },
                new("endDate", "2026-11-30", "Russian Standard Time") { EndDate = "2026-12-31" })
        };

        _ = await context.Service.UpdateMeetingAsync(
            new("master", "series") { RepeatDays = ["monday", "wednesday"], RepeatUntil = "2027-01-31" }, TestContext.Current.CancellationToken);

        var recurrence = Assert.Single(context.Graph.Updates).Update.Recurrence!;
        Assert.Equal(["monday", "wednesday"], recurrence.Pattern.DaysOfWeek!);
        Assert.Equal("2027-01-31", recurrence.Range.EndDate);
        Assert.Equal("2026-11-30", recurrence.Range.StartDate);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_SeriesNewInterval_ExpectIntervalChangedAndDaysKept()
    {
        var context = new ChangeContext();
        context.Graph.Events["master"] = Meeting("master", "seriesMaster", "2026-11-30T09:00:00", "2026-11-30T09:30:00") with
        {
            Recurrence = new(
                new("weekly", 1) { DaysOfWeek = ["friday"], FirstDayOfWeek = "monday" },
                new("endDate", "2026-11-30", "Russian Standard Time") { EndDate = "2027-12-31" })
        };

        _ = await context.Service.UpdateMeetingAsync(new("master", "series") { RepeatInterval = 2 }, TestContext.Current.CancellationToken);

        var recurrence = Assert.Single(context.Graph.Updates).Update.Recurrence!;
        Assert.Equal(2, recurrence.Pattern.Interval);
        Assert.Equal(["friday"], recurrence.Pattern.DaysOfWeek!);
        Assert.Equal("2027-12-31", recurrence.Range.EndDate);
    }

    [Theory]
    [InlineData("daily", null, 1, "daily", null)]
    [InlineData("monthly", null, 1, "absoluteMonthly", null)]
    [InlineData("weekdays", null, 1, "weekly", "monday,tuesday,wednesday,thursday,friday")]
    [InlineData("weekly", 2, 2, "weekly", "friday")]
    public static async Task UpdateMeetingAsync_SeriesNewRepeat_ExpectNewRuleAndSameEnd(
        string repeat, int? interval, int expectedInterval, string expectedType, string? expectedDays)
    {
        var context = new ChangeContext();
        context.Graph.Events["master"] = Meeting("master", "seriesMaster", "2026-12-04T09:00:00", "2026-12-04T09:30:00") with
        {
            Recurrence = new(
                new("weekly", 1) { DaysOfWeek = ["friday"], FirstDayOfWeek = "monday" },
                new("endDate", "2026-12-04", "Russian Standard Time") { EndDate = "2027-12-31" })
        };

        _ = await context.Service.UpdateMeetingAsync(
            new("master", "series") { Repeat = repeat, RepeatInterval = interval }, TestContext.Current.CancellationToken);

        var recurrence = Assert.Single(context.Graph.Updates).Update.Recurrence!;
        Assert.Equal(expectedType, recurrence.Pattern.Type);
        Assert.Equal(expectedInterval, recurrence.Pattern.Interval);
        Assert.Equal(expectedDays, recurrence.Pattern.DaysOfWeek is null ? null : string.Join(",", recurrence.Pattern.DaysOfWeek));
        Assert.Equal("2027-12-31", recurrence.Range.EndDate);
        Assert.Equal("2026-12-04", recurrence.Range.StartDate);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_SeriesTimeInNamedTimeZone_ExpectSeriesMovedToThatZone()
    {
        var context = new ChangeContext();
        context.Graph.Events["master"] = Meeting("master", "seriesMaster", "2026-11-30T09:00:00", "2026-11-30T09:30:00") with
        {
            Recurrence = new(
                new("weekly", 1) { DaysOfWeek = ["monday"], FirstDayOfWeek = "monday" },
                new("endDate", "2026-11-30", "Russian Standard Time") { EndDate = "2027-12-31" })
        };

        _ = await context.Service.UpdateMeetingAsync(
            new("master", "series") { StartTime = "13:30", TimeZone = "Asia/Jerusalem" }, TestContext.Current.CancellationToken);

        var update = Assert.Single(context.Graph.Updates).Update;
        Assert.Equal(new("2026-11-30T13:30:00", "Israel Standard Time"), update.Start);
        Assert.Equal(new("2026-11-30T14:00:00", "Israel Standard Time"), update.End);
        Assert.Equal("Israel Standard Time", update.Recurrence!.Range.RecurrenceTimeZone);
        Assert.Equal(["monday"], update.Recurrence.Pattern.DaysOfWeek!);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_SeriesToFirstThursdayOfMonth_ExpectRelativeMonthlyAndSameEnd()
    {
        var context = new ChangeContext();
        context.Graph.Events["master"] = Meeting("master", "seriesMaster", "2026-12-04T09:00:00", "2026-12-04T09:30:00") with
        {
            Recurrence = new(
                new("weekly", 2) { DaysOfWeek = ["friday"], FirstDayOfWeek = "monday" },
                new("endDate", "2026-12-04", "Russian Standard Time") { EndDate = "2027-12-31" })
        };

        _ = await context.Service.UpdateMeetingAsync(
            new("master", "series") { RepeatWeekOfMonth = "first", RepeatDays = ["thursday"] }, TestContext.Current.CancellationToken);

        var recurrence = Assert.Single(context.Graph.Updates).Update.Recurrence!;
        Assert.Equal("relativeMonthly", recurrence.Pattern.Type);
        Assert.Equal(1, recurrence.Pattern.Interval);
        Assert.Equal(["thursday"], recurrence.Pattern.DaysOfWeek!);
        Assert.Equal("first", recurrence.Pattern.Index);
        Assert.Equal("2027-12-31", recurrence.Range.EndDate);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_OccurrenceInNamedTimeZone_ExpectMeetingSavedInThatZone()
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00");

        _ = await context.Service.UpdateMeetingAsync(
            new("one", "occurrence") { Start = "2026-12-02T15:00", TimeZone = "Asia/Jerusalem" }, TestContext.Current.CancellationToken);

        var update = Assert.Single(context.Graph.Updates).Update;
        Assert.Equal(new("2026-12-02T15:00:00", "Israel Standard Time"), update.Start);
        Assert.Equal(new("2026-12-02T16:00:00", "Israel Standard Time"), update.End);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public static async Task UpdateMeetingAsync_SeriesWrongInterval_ExpectCalendarRequestException(int interval)
    {
        var context = new ChangeContext();
        context.Graph.Events["master"] = Meeting("master", "seriesMaster", "2026-11-30T09:00:00", "2026-11-30T09:30:00") with
        {
            Recurrence = new(
                new("weekly", 1) { DaysOfWeek = ["friday"], FirstDayOfWeek = "monday" },
                new("endDate", "2026-11-30", "Russian Standard Time") { EndDate = "2027-12-31" })
        };

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.UpdateMeetingAsync(
                new("master", "series") { RepeatInterval = interval }, TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.Updates);
    }

    [Theory]
    [InlineData("one", "occurrence", null, "15:00")]
    [InlineData("master", "series", "2026-12-02T15:00:00+03:00", null)]
    public static async Task UpdateMeetingAsync_TimeOfWrongScope_ExpectCalendarRequestException(string id, string scope, string? start, string? startTime)
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00");
        context.Graph.Events["master"] = Meeting("master", "seriesMaster", "2026-11-30T09:00:00", "2026-11-30T09:30:00");

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.UpdateMeetingAsync(
                new(id, scope) { Start = start, StartTime = startTime }, TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.Updates);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_AddAndRemoveAttendees_ExpectMergedListWithUser()
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00") with
        {
            Attendees = [new(new("anna@example.com"), "required", new("accepted")), new(new("petr@example.com"), "required")]
        };

        _ = await context.Service.UpdateMeetingAsync(
            new("one", null) { AddAttendees = ["me", "ANNA@example.com"], RemoveAttendees = ["petr@example.com"] },
            TestContext.Current.CancellationToken);

        var attendees = Assert.Single(context.Graph.Updates).Update.Attendees!;
        Assert.Equal(["anna@example.com", "user@example.com"], attendees.Select(static attendee => attendee.EmailAddress!.Address!));
        Assert.All(attendees, static attendee => Assert.Null(attendee.Status));
    }

    [Fact]
    public static async Task UpdateMeetingAsync_NewProject_ExpectPropertiesAndProjectLineReplacedInText()
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00") with
        {
            Body = new("text", "Agenda\r\n\r\nПроект: Old\r\nJoin Teams"),
            SingleValueExtendedProperties =
            [
                new(MeetingProject.IdPropertyId, Guid.NewGuid().ToString()),
                new(MeetingProject.TypePropertyId, "Project"),
                new(MeetingProject.NamePropertyId, "Old")
            ]
        };

        var actual = await context.Service.UpdateMeetingAsync(
            new("one", null) { ProjectId = ProjectId, ProjectType = "Lead", ProjectName = "New lead" }, TestContext.Current.CancellationToken);

        var update = Assert.Single(context.Graph.Updates).Update;
        Assert.Equal(new("text", "Agenda\n\nJoin Teams\n\nЛид: New lead"), update.Body);
        Assert.Equal(ProjectId, update.SingleValueExtendedProperties!.Single(property => property.Id == MeetingProject.IdPropertyId).Value);
        Assert.Equal(new MeetingProject(ProjectId, "Lead", "New lead"), actual.Project);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_DescriptionWithProjectLine_ExpectProjectLineOnce()
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00") with
        {
            Body = new("text", "Agenda\r\n\r\nПроект: X5"),
            SingleValueExtendedProperties =
            [
                new(MeetingProject.IdPropertyId, Guid.NewGuid().ToString()),
                new(MeetingProject.TypePropertyId, "Project"),
                new(MeetingProject.NamePropertyId, "X5")
            ]
        };

        _ = await context.Service.UpdateMeetingAsync(
            new("one", null) { Description = "https://x5group.ktalk.ru/1\n\nПроект: X5\n\nПроект: X5" }, TestContext.Current.CancellationToken);

        var update = Assert.Single(context.Graph.Updates).Update;
        Assert.Equal(new("text", "https://x5group.ktalk.ru/1\n\nПроект: X5"), update.Body);
    }

    [Theory]
    [InlineData("  #Sync  ", "#Sync", "#Sync")]
    [InlineData("", "", null)]
    public static async Task UpdateMeetingAsync_TimesheetComment_ExpectHiddenPropertySetOrCleared(
        string comment, string expectedProperty, string? expectedComment)
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00") with
        {
            SingleValueExtendedProperties = [new(MeetingProject.TimesheetCommentPropertyId, "#Old")]
        };

        var actual = await context.Service.UpdateMeetingAsync(new("one", null) { TimesheetComment = comment }, TestContext.Current.CancellationToken);

        var update = Assert.Single(context.Graph.Updates).Update;
        Assert.Equal([new(MeetingProject.TimesheetCommentPropertyId, expectedProperty)], update.SingleValueExtendedProperties!);
        Assert.Null(update.Body);
        Assert.Equal(expectedComment, actual.TimesheetComment);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_OtherChange_ExpectTimesheetCommentKept()
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00") with
        {
            SingleValueExtendedProperties = [new(MeetingProject.TimesheetCommentPropertyId, "#Sync")]
        };

        var actual = await context.Service.UpdateMeetingAsync(new("one", null) { Subject = "New" }, TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(context.Graph.Updates).Update.SingleValueExtendedProperties);
        Assert.Equal("#Sync", actual.TimesheetComment);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_NotOrganizer_ExpectCalendarRequestException()
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00") with { IsOrganizer = false };

        var exception = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.UpdateMeetingAsync(new("one", null) { Subject = "New" }, TestContext.Current.CancellationToken));

        Assert.Contains("respond_meeting", exception.Message, StringComparison.Ordinal);
        Assert.Empty(context.Graph.Updates);
    }

    [Fact]
    public static async Task UpdateMeetingAsync_NothingToChange_ExpectCalendarRequestException()
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00");

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.UpdateMeetingAsync(new("one", null), TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task UpdateMeetingAsync_UnknownMeeting_ExpectCalendarRequestException()
    {
        var context = new ChangeContext();

        var exception = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.UpdateMeetingAsync(new("missing", null) { Subject = "New" }, TestContext.Current.CancellationToken));

        Assert.Contains("list_meetings", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, "cancel", "cancelled")]
    [InlineData(false, "delete", "deleted")]
    public static async Task CancelMeetingAsync_ExpectCancelWithOthersAndDeleteWhenAlone(bool hasOthers, string expectedAction, string expectedResult)
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00") with
        {
            Attendees = hasOthers ? [new(new("anna@example.com")), new(new("user@example.com"))] : [new(new("user@example.com"))]
        };

        var actual = await context.Service.CancelMeetingAsync(new("one", null, "Sorry"), TestContext.Current.CancellationToken);

        var action = Assert.Single(context.Graph.Actions);
        Assert.Equal(("one", expectedAction), (action.Id, action.Action));
        Assert.Equal("Sorry", action.Body?.Comment);
        Assert.Equal(expectedResult, actual.Result);
    }

    [Fact]
    public static async Task CancelMeetingAsync_Series_ExpectMasterIsCancelled()
    {
        var context = new ChangeContext();
        context.Graph.Events["occurrence"] = Meeting("occurrence", "occurrence", "2026-12-04T09:00:00", "2026-12-04T09:30:00") with { SeriesMasterId = "master" };
        context.Graph.Events["master"] = Meeting("master", "seriesMaster", "2026-11-30T09:00:00", "2026-11-30T09:30:00");

        var actual = await context.Service.CancelMeetingAsync(new("occurrence", "series", null), TestContext.Current.CancellationToken);

        Assert.Equal("master", Assert.Single(context.Graph.Actions).Id);
        Assert.True(actual.IsSeries);
    }

    [Theory]
    [InlineData("accept", "accept")]
    [InlineData("Decline", "decline")]
    [InlineData("tentative", "tentativelyAccept")]
    public static async Task RespondMeetingAsync_InvitationOfAnotherOrganizer_ExpectGraphAnswerWithResponse(string response, string expectedAction)
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00") with { IsOrganizer = false };

        _ = await context.Service.RespondMeetingAsync(new("one", null, null), response, TestContext.Current.CancellationToken);

        var action = Assert.Single(context.Graph.Actions);
        Assert.Equal(expectedAction, action.Action);
        Assert.True(action.Body?.SendResponse);
    }

    [Fact]
    public static async Task RespondMeetingAsync_OwnMeeting_ExpectCalendarRequestException()
    {
        var context = new ChangeContext();
        context.Graph.Events["one"] = Meeting("one", "singleInstance", "2026-12-01T07:00:00", "2026-12-01T08:00:00");

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.RespondMeetingAsync(new("one", null, null), "accept", TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.Actions);
    }

    private static GraphEvent Meeting(string id, string type, string startUtc, string endUtc)
        =>
        new()
        {
            Id = id,
            Type = type,
            Subject = "Planning",
            Start = new(startUtc, "UTC"),
            End = new(endUtc, "UTC"),
            IsOrganizer = true
        };

    private sealed class ChangeContext
    {
        public FakeGraphCalendarApi Graph { get; } = new();

        public CalendarService Service { get; }

        public ChangeContext()
            =>
            Service = new(new FakeUserTokenAccessor(), new FakeOboTokenClient(), Graph, new FakeTimeZoneProvider(), TestOption.Value, NullLogger<CalendarService>.Instance);
    }
}
