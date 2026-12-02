using System;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class UserTimeZoneTest
{
    [Theory]
    [InlineData("Ekaterinburg Standard Time")]
    [InlineData("Asia/Yekaterinburg")]
    public static async Task GetAsync_MailboxZoneWindowsOrIana_ExpectThatZone(string mailboxZone)
    {
        var graph = new FakeGraphCalendarApi { MailboxTimeZone = mailboxZone };
        var provider = new GraphUserTimeZoneProvider(graph, TestOption.Value, new FakeTimeProvider(), NullLogger<GraphUserTimeZoneProvider>.Instance);

        var actual = await provider.GetAsync("graph-token", "user@example.com", TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromHours(5), actual.GetUtcOffset(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)));
    }

    // Summer time is applied by the zone: a meeting keeps its local time when the offset changes
    [Theory]
    [InlineData("Israel Standard Time", "2026-12-01", 2)]
    [InlineData("Asia/Jerusalem", "2027-06-01", 3)]
    [InlineData("Central Europe Standard Time", "2026-12-01", 1)]
    [InlineData("Europe/Belgrade", "2027-06-01", 2)]
    public static async Task GetAsync_IsraelAndSerbia_ExpectZoneWithSummerTime(string mailboxZone, string date, int expectedOffsetHours)
    {
        var graph = new FakeGraphCalendarApi { MailboxTimeZone = mailboxZone };
        var provider = new GraphUserTimeZoneProvider(graph, TestOption.Value, new FakeTimeProvider(), NullLogger<GraphUserTimeZoneProvider>.Instance);

        var actual = await provider.GetAsync("graph-token", "user@example.com", TestContext.Current.CancellationToken);
        var noon = DateTime.SpecifyKind(DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture).AddHours(12), DateTimeKind.Utc);

        Assert.Equal(TimeSpan.FromHours(expectedOffsetHours), actual.GetUtcOffset(noon));
    }

    [Fact]
    public static async Task Service_UserInBelgradeInSummer_ExpectLocalTimeKeptAndSavedInHisZone()
    {
        var graph = new FakeGraphCalendarApi();
        var zone = new FakeTimeZoneProvider { Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Belgrade") };
        var service = new CalendarService(
            new FakeUserTokenAccessor(), new FakeOboTokenClient(), graph, zone, TestOption.Value, NullLogger<CalendarService>.Instance);

        var created = await service.CreateMeetingAsync(
            new("Planning", "2027-06-01T10:00", "2027-06-01T11:00", null, null, null, true), TestContext.Current.CancellationToken);

        Assert.Equal(new("2027-06-01T10:00:00", "Central Europe Standard Time"), Assert.Single(graph.Created).Start);
        Assert.Equal("2027-06-01T10:00:00+02:00", created.Start);
    }

    [Fact]
    public static async Task GetAsync_SecondCall_ExpectCachedPerUser()
    {
        var graph = new FakeGraphCalendarApi { MailboxTimeZone = "Asia/Yekaterinburg" };
        var provider = new GraphUserTimeZoneProvider(graph, TestOption.Value, new FakeTimeProvider(), NullLogger<GraphUserTimeZoneProvider>.Instance);

        _ = await provider.GetAsync("graph-token", "user@example.com", TestContext.Current.CancellationToken);
        _ = await provider.GetAsync("graph-token", "USER@example.com", TestContext.Current.CancellationToken);
        _ = await provider.GetAsync("graph-token", "another@example.com", TestContext.Current.CancellationToken);

        Assert.Equal(2, graph.MailboxTimeZoneCalls);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("Unknown/Zone", false)]
    [InlineData("", false)]
    public static async Task GetAsync_NoPermissionOrUnknownZone_ExpectConfiguredZone(string? mailboxZone, bool isDenied)
    {
        var graph = new FakeGraphCalendarApi
        {
            MailboxTimeZone = mailboxZone,
            MailboxTimeZoneFailure = isDenied ? new GraphApiException(HttpStatusCode.Forbidden, "denied") : null
        };

        var provider = new GraphUserTimeZoneProvider(graph, TestOption.Value, new FakeTimeProvider(), NullLogger<GraphUserTimeZoneProvider>.Instance);
        var actual = await provider.GetAsync("graph-token", "user@example.com", TestContext.Current.CancellationToken);

        Assert.Equal(TestOption.Value.TimeZone, actual);
    }

    [Fact]
    public static async Task Service_UserInYekaterinburg_ExpectMeetingsCreatedAndShownInHisZone()
    {
        var graph = new FakeGraphCalendarApi();
        var zone = new FakeTimeZoneProvider { Zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Yekaterinburg") };
        var service = new CalendarService(
            new FakeUserTokenAccessor(), new FakeOboTokenClient(), graph, zone, TestOption.Value, NullLogger<CalendarService>.Instance);

        var created = await service.CreateMeetingAsync(
            new("Planning", "2026-12-01T10:00", "2026-12-01T11:00", null, null, null, true), TestContext.Current.CancellationToken);

        var request = Assert.Single(graph.Created);
        Assert.Equal(new("2026-12-01T10:00:00", "Ekaterinburg Standard Time"), request.Start);
        Assert.Equal("2026-12-01T10:00:00+05:00", created.Start);

        graph.Page = new() { Value = [new() { Id = "e", Start = new("2026-12-01T05:00:00", "UTC"), End = new("2026-12-01T06:00:00", "UTC") }] };
        var list = await service.ListMeetingsAsync("2026-12-01T00:00", "2026-12-02T00:00", TestContext.Current.CancellationToken);

        Assert.Equal("Asia/Yekaterinburg", list.TimeZone);
        Assert.Equal("2026-12-01T10:00:00+05:00", list.Meetings[0].Start);
        Assert.Equal(new DateTime(2026, 11, 30, 19, 0, 0, DateTimeKind.Utc), Assert.Single(graph.ListCalls).FromUtc);
    }
}
