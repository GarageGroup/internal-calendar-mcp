using System;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class CalendarScheduleTest
{
    private static readonly GraphWorkingHours MoscowHours =
        new(["monday", "tuesday", "wednesday", "thursday", "friday"], "09:00:00.0000000", "18:00:00.0000000", new("Russian Standard Time"));

    [Fact]
    public static async Task GetScheduleAsync_TwoPeopleWithMeetings_ExpectItemsStatusesAndCommonFreeSlots()
    {
        var context = new ScheduleContext();
        context.Graph.Schedules =
        [
            Schedule("user@example.com", MoscowHours, Item("busy", "2026-12-10T07:00:00", "2026-12-10T08:00:00", "Planning")),
            Schedule(
                "anna@example.com",
                MoscowHours,
                Item("tentative", "2026-12-10T09:00:00", "2026-12-10T09:30:00"),
                Item("free", "2026-12-10T11:00:00", "2026-12-10T12:00:00"))
        ];

        var actual = await context.Service.GetScheduleAsync(
            new(["me", "anna@example.com"], "2026-12-10T00:00", "2026-12-11T00:00", null, null), TestContext.Current.CancellationToken);

        var call = Assert.Single(context.Graph.ScheduleCalls);
        Assert.Equal(["user@example.com", "anna@example.com"], call.Addresses);
        Assert.Equal(new DateTime(2026, 12, 9, 21, 0, 0, DateTimeKind.Utc), call.FromUtc);
        Assert.Equal(new DateTime(2026, 12, 10, 21, 0, 0, DateTimeKind.Utc), call.ToUtc);

        Assert.Equal("Europe/Moscow", actual.TimeZone);

        var user = actual.People[0];
        Assert.True(user.IsUser);
        Assert.Equal("busy", user.Status);
        Assert.Equal(new ScheduleItem("2026-12-10T10:00:00+03:00", "2026-12-10T11:00:00+03:00", "busy", "Planning"), Assert.Single(user.Items));
        Assert.Equal("09:00", user.WorkingHours?.Start);
        Assert.Equal("18:00", user.WorkingHours?.End);

        var anna = actual.People[1];
        Assert.False(anna.IsUser);
        Assert.Equal("tentative", anna.Status);
        Assert.Equal("tentative", Assert.Single(anna.Items).Status);

        Assert.Equal(
            [
                new ScheduleSlot("2026-12-10T09:00:00+03:00", "2026-12-10T10:00:00+03:00"),
                new ScheduleSlot("2026-12-10T11:00:00+03:00", "2026-12-10T12:00:00+03:00"),
                new ScheduleSlot("2026-12-10T12:30:00+03:00", "2026-12-10T18:00:00+03:00")
            ],
            actual.FreeSlots);
    }

    [Fact]
    public static async Task GetScheduleAsync_NoItemsWithinMeetingTime_ExpectFreeStatus()
    {
        var context = new ScheduleContext();
        context.Graph.Schedules = [Schedule("anna@example.com", MoscowHours)];

        var actual = await context.Service.GetScheduleAsync(
            new(["anna@example.com"], "2026-12-10T15:00", "2026-12-10T15:30", null, null), TestContext.Current.CancellationToken);

        var anna = Assert.Single(actual.People);
        Assert.Equal("free", anna.Status);
        Assert.Empty(anna.Items);
        Assert.Equal(new ScheduleSlot("2026-12-10T15:00:00+03:00", "2026-12-10T15:30:00+03:00"), Assert.Single(actual.FreeSlots));
    }

    [Fact]
    public static async Task GetScheduleAsync_SeveralStatuses_ExpectStrongestStatusOfPerson()
    {
        var context = new ScheduleContext();
        context.Graph.Schedules =
        [
            Schedule(
                "anna@example.com",
                MoscowHours,
                Item("tentative", "2026-12-10T07:00:00", "2026-12-10T08:00:00"),
                Item("oof", "2026-12-10T08:00:00", "2026-12-10T09:00:00"),
                Item("busy", "2026-12-10T09:00:00", "2026-12-10T10:00:00"))
        ];

        var actual = await context.Service.GetScheduleAsync(
            new(["anna@example.com"], "2026-12-10T00:00", "2026-12-11T00:00", null, null), TestContext.Current.CancellationToken);

        Assert.Equal("oof", Assert.Single(actual.People).Status);
    }

    [Fact]
    public static async Task GetScheduleAsync_PrivateItem_ExpectNoSubject()
    {
        var context = new ScheduleContext();
        context.Graph.Schedules =
        [
            Schedule("anna@example.com", MoscowHours, Item("busy", "2026-12-10T07:00:00", "2026-12-10T08:00:00", "Doctor") with { IsPrivate = true })
        ];

        var actual = await context.Service.GetScheduleAsync(
            new(["anna@example.com"], "2026-12-10T00:00", "2026-12-11T00:00", null, null), TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(Assert.Single(actual.People).Items).Subject);
    }

    [Fact]
    public static async Task GetScheduleAsync_ScheduleWithError_ExpectUnknownPersonAndSlotsOfOthers()
    {
        var context = new ScheduleContext();
        context.Graph.Schedules =
        [
            new() { ScheduleId = "guest@other.example", Error = new("Mailbox not found", "ErrorMailRecipientNotFound") },
            Schedule("anna@example.com", MoscowHours)
        ];

        var actual = await context.Service.GetScheduleAsync(
            new(["guest@other.example", "anna@example.com"], "2026-12-10T00:00", "2026-12-11T00:00", null, null),
            TestContext.Current.CancellationToken);

        var guest = actual.People[0];
        Assert.Equal("unknown", guest.Status);
        Assert.NotNull(guest.Error);
        Assert.DoesNotContain("ErrorMailRecipientNotFound", guest.Error, StringComparison.Ordinal);

        Assert.Equal(new ScheduleSlot("2026-12-10T09:00:00+03:00", "2026-12-10T18:00:00+03:00"), Assert.Single(actual.FreeSlots));
    }

    [Fact]
    public static async Task GetScheduleAsync_NoKnownSchedule_ExpectNoFreeSlots()
    {
        var context = new ScheduleContext();

        var actual = await context.Service.GetScheduleAsync(
            new(["guest@other.example"], "2026-12-10T00:00", "2026-12-11T00:00", null, null), TestContext.Current.CancellationToken);

        Assert.Equal("unknown", Assert.Single(actual.People).Status);
        Assert.Empty(actual.FreeSlots);
    }

    [Fact]
    public static async Task GetScheduleAsync_PersonInAnotherTimeZone_ExpectWorkingHoursInUserTime()
    {
        var context = new ScheduleContext();
        var berlinHours = MoscowHours with { TimeZone = new("W. Europe Standard Time") };
        context.Graph.Schedules = [Schedule("user@example.com", MoscowHours), Schedule("kurt@example.com", berlinHours)];

        var actual = await context.Service.GetScheduleAsync(
            new(["me", "kurt@example.com"], "2026-12-10T00:00", "2026-12-11T00:00", null, null), TestContext.Current.CancellationToken);

        Assert.Equal("11:00", actual.People[1].WorkingHours?.Start);
        Assert.Equal("20:00", actual.People[1].WorkingHours?.End);
        Assert.Equal(new ScheduleSlot("2026-12-10T11:00:00+03:00", "2026-12-10T18:00:00+03:00"), Assert.Single(actual.FreeSlots));
    }

    [Fact]
    public static async Task GetScheduleAsync_Weekend_ExpectNoFreeSlots()
    {
        var context = new ScheduleContext();
        context.Graph.Schedules = [Schedule("anna@example.com", MoscowHours)];

        var actual = await context.Service.GetScheduleAsync(
            new(["anna@example.com"], "2026-12-12T00:00", "2026-12-13T00:00", null, null), TestContext.Current.CancellationToken);

        Assert.Equal("free", Assert.Single(actual.People).Status);
        Assert.Empty(actual.FreeSlots);
    }

    [Fact]
    public static async Task GetScheduleAsync_Duration_ExpectShorterSlotsLeftOut()
    {
        var context = new ScheduleContext();
        context.Graph.Schedules =
        [
            Schedule(
                "anna@example.com",
                MoscowHours,
                Item("busy", "2026-12-10T06:45:00", "2026-12-10T14:00:00"))
        ];

        var actual = await context.Service.GetScheduleAsync(
            new(["anna@example.com"], "2026-12-10T00:00", "2026-12-11T00:00", 60, null), TestContext.Current.CancellationToken);

        Assert.Equal(new ScheduleSlot("2026-12-10T17:00:00+03:00", "2026-12-10T18:00:00+03:00"), Assert.Single(actual.FreeSlots));
    }

    [Fact]
    public static async Task GetScheduleAsync_NamedTimeZone_ExpectPeriodInThatZone()
    {
        var context = new ScheduleContext();
        context.Graph.Schedules = [Schedule("anna@example.com", MoscowHours)];

        _ = await context.Service.GetScheduleAsync(
            new(["anna@example.com"], "2026-12-10T10:00", "2026-12-10T11:00", null, "UTC"), TestContext.Current.CancellationToken);

        Assert.Equal(new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc), Assert.Single(context.Graph.ScheduleCalls).FromUtc);
    }

    [Theory]
    [InlineData("2026-12-11T00:00", "2026-12-10T00:00", "'to' must be later")]
    [InlineData("2026-12-01T00:00", "2027-01-15T00:00", "31 days")]
    public static async Task GetScheduleAsync_WrongPeriod_ExpectRequestException(string from, string to, string expected)
    {
        var context = new ScheduleContext();

        var exception = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.GetScheduleAsync(new(["me"], from, to, null, null), TestContext.Current.CancellationToken));

        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
        Assert.Empty(context.Graph.ScheduleCalls);
    }

    [Fact]
    public static async Task GetScheduleAsync_NoPeople_ExpectRequestException()
    {
        var context = new ScheduleContext();

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.GetScheduleAsync(
                new([], "2026-12-10T00:00", "2026-12-11T00:00", null, null), TestContext.Current.CancellationToken));
    }

    [Fact]
    public static async Task GetScheduleAsync_NotAnAddress_ExpectRequestException()
    {
        var context = new ScheduleContext();

        var exception = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.GetScheduleAsync(
                new(["Anna"], "2026-12-10T00:00", "2026-12-11T00:00", null, null), TestContext.Current.CancellationToken));

        Assert.Contains("find_people", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public static async Task GetScheduleAsync_GraphDeniesAccess_ExpectRequestException()
    {
        var context = new ScheduleContext();
        context.Graph.Failure = new GraphApiException(HttpStatusCode.Forbidden, "denied");

        _ = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.GetScheduleAsync(
                new(["me"], "2026-12-10T00:00", "2026-12-11T00:00", null, null), TestContext.Current.CancellationToken));
    }

    [Fact]
    public static void Subtract_TakenRangeInside_ExpectTwoParts()
    {
        var actual = CalendarService.Subtract([Range(9, 18)], [Range(10, 11), Range(17, 19)]);

        Assert.Equal([Range(9, 10), Range(11, 17)], actual);
    }

    private static TimeRange Range(int fromHour, int toHour)
        =>
        new(new(2026, 12, 10, fromHour, 0, 0, DateTimeKind.Utc), new(2026, 12, 10, toHour, 0, 0, DateTimeKind.Utc));

    private static GraphSchedule Schedule(string address, GraphWorkingHours workingHours, params GraphScheduleItem[] items)
        =>
        new() { ScheduleId = address, WorkingHours = workingHours, ScheduleItems = [.. items] };

    private static GraphScheduleItem Item(string status, string startUtc, string endUtc, string? subject = null)
        =>
        new(status, new(startUtc, "UTC"), new(endUtc, "UTC")) { Subject = subject };

    private sealed class ScheduleContext
    {
        public FakeGraphCalendarApi Graph { get; } = new();

        public CalendarService Service { get; }

        public ScheduleContext()
            =>
            Service = new(
                new FakeUserTokenAccessor(), new FakeOboTokenClient(), Graph, new FakeTimeZoneProvider(), TestOption.Value, NullLogger<CalendarService>.Instance);
    }
}
