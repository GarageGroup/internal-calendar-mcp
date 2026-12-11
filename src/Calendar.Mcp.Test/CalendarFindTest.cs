using System;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class CalendarFindTest
{
    [Fact]
    public static async Task GetMeetingAsync_BrokenIdButStartAndTitle_ExpectMeetingFoundByStart()
    {
        var context = new FindContext();
        context.Graph.Page = new()
        {
            Value =
            [
                Meeting("sd", "GT: Портал SD", "2026-12-03T09:30:00"),
                Meeting("cancelled", "Canceled: Тестовая встреча", "2026-12-03T09:30:00")
            ]
        };

        var actual = await context.Service.GetMeetingAsync(
            new("AAMk-broken", "2026-12-03T12:30:00+03:00", "GT Портал SD".Replace("GT ", "GT: ", StringComparison.Ordinal)),
            TestContext.Current.CancellationToken);

        Assert.Equal("sd", actual.Id);
        var call = Assert.Single(context.Graph.ListCalls);
        Assert.Equal(new DateTime(2026, 12, 3, 9, 30, 0, DateTimeKind.Utc), call.FromUtc);
        Assert.Equal(call.FromUtc.AddMinutes(1), call.ToUtc);
    }

    [Fact]
    public static async Task GetMeetingAsync_CorruptIdButStart_ExpectMeetingFoundByStart()
    {
        var context = new FindContext();
        context.Graph.Page = new() { Value = [Meeting("test", "Тестовая встреча", "2026-12-14T12:00:00")] };

        // Microsoft Graph answers so to an id that looks like an id but is not one of the mailbox
        context.Graph.GetEventOverride = id => context.Graph.Page.Value.Find(value => value.Id == id)
            ?? throw new GraphApiException(HttpStatusCode.InternalServerError, "Data is corrupt.") { ErrorCode = "ErrorCorruptData" };

        var actual = await context.Service.GetMeetingAsync(
            new("AAMk-changed", "2026-12-14T15:00:00+03:00", "Тестовая встреча"), TestContext.Current.CancellationToken);

        Assert.Equal("test", actual.Id);
        _ = Assert.Single(context.Graph.ListCalls);
    }

    [Fact]
    public static async Task GetMeetingAsync_ServerErrorOfOtherKind_ExpectNoSearchByStart()
    {
        var context = new FindContext();
        context.Graph.Page = new() { Value = [Meeting("test", "Тестовая встреча", "2026-12-14T12:00:00")] };

        context.Graph.GetEventOverride = static _ => throw new GraphApiException(HttpStatusCode.InternalServerError, "The service has failed.");

        _ = await Assert.ThrowsAsync<GraphApiException>(
            async () => await context.Service.GetMeetingAsync(
                new("AAMk-changed", "2026-12-14T15:00:00+03:00", "Тестовая встреча"), TestContext.Current.CancellationToken));

        Assert.Empty(context.Graph.ListCalls);
    }

    [Fact]
    public static async Task GetMeetingAsync_NoIdTitlePart_ExpectMeetingFoundByPartOfTitle()
    {
        var context = new FindContext();
        context.Graph.Page = new() { Value = [Meeting("sd", "GT: Портал SD", "2026-12-03T09:30:00"), Meeting("other", "Sync", "2026-12-03T09:30:00")] };

        var actual = await context.Service.GetMeetingAsync(new(null, "2026-12-03T12:30", "портал sd"), TestContext.Current.CancellationToken);

        Assert.Equal("sd", actual.Id);
    }

    [Fact]
    public static async Task GetMeetingAsync_SeveralMeetingsAtStartWithoutTitle_ExpectTitlesInError()
    {
        var context = new FindContext();
        context.Graph.Page = new() { Value = [Meeting("a", "First", "2026-12-03T09:30:00"), Meeting("b", "Second", "2026-12-03T09:30:00")] };

        var exception = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.GetMeetingAsync(new(null, "2026-12-03T12:30", null), TestContext.Current.CancellationToken));

        Assert.Contains("First; Second", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public static async Task GetMeetingAsync_NothingStartsThen_ExpectNotFoundMessage()
    {
        var context = new FindContext();
        context.Graph.Page = new() { Value = [Meeting("a", "Overlapping", "2026-12-03T09:00:00")] };

        var exception = await Assert.ThrowsAsync<CalendarRequestException>(
            async () => await context.Service.GetMeetingAsync(new(null, "2026-12-03T12:30", "Test"), TestContext.Current.CancellationToken));

        Assert.Contains("No meeting starts at 2026-12-03T12:30:00+03:00", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public static async Task CancelMeetingAsync_BrokenIdWithStart_ExpectFoundMeetingCancelled()
    {
        var context = new FindContext();
        context.Graph.Page = new() { Value = [Meeting("sd", "Портал SD", "2026-12-03T09:30:00")] };

        _ = await context.Service.CancelMeetingAsync(
            new("broken", null, null) { MeetingStart = "2026-12-03T12:30:00+03:00", MeetingSubject = "Портал SD" }, TestContext.Current.CancellationToken);

        Assert.Equal("sd", Assert.Single(context.Graph.Actions).Id);
    }

    [Theory]
    [InlineData("Canceled: Тестовая встреча", "Тестовая встреча")]
    [InlineData("Отменено: Sync", "Sync")]
    [InlineData("  Sync  ", "Sync")]
    [InlineData(null, "")]
    public static void NormalizeSubject_ExpectTitleWithoutCancelledPrefix(string? subject, string expected)
        =>
        Assert.Equal(expected, CalendarService.NormalizeSubject(subject));

    [Fact]
    public static async Task ListMeetingsAsync_CancelledMeeting_ExpectTitleWithoutPrefix()
    {
        var context = new FindContext();
        context.Graph.Page = new() { Value = [Meeting("c", "Canceled: Тестовая встреча", "2026-12-03T09:30:00") with { IsCancelled = true }] };

        var actual = await context.Service.ListMeetingsAsync(
            "2026-12-03T00:00", "2026-12-04T00:00", includeCancelled: true, TestContext.Current.CancellationToken);

        Assert.Equal("Тестовая встреча", Assert.Single(actual.Meetings).Subject);
    }

    [Fact]
    public static async Task ListMeetingsAsync_CancelledMeetingNotAskedFor_ExpectOnlyOtherMeetings()
    {
        var context = new FindContext();
        context.Graph.Page = new()
        {
            Value =
            [
                Meeting("c", "Canceled: Тестовая встреча", "2026-12-03T09:30:00") with { IsCancelled = true },
                Meeting("p", "GT: Портал SD", "2026-12-03T09:30:00")
            ]
        };

        var actual = await context.Service.ListMeetingsAsync("2026-12-03T00:00", "2026-12-04T00:00", TestContext.Current.CancellationToken);

        Assert.Equal("GT: Портал SD", Assert.Single(actual.Meetings).Subject);
    }

    private static GraphEvent Meeting(string id, string subject, string startUtc)
        =>
        new()
        {
            Id = id,
            Subject = subject,
            Start = new(startUtc, "UTC"),
            End = new(DateTime.Parse(startUtc, System.Globalization.CultureInfo.InvariantCulture).AddMinutes(30).ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), "UTC"),
            IsOrganizer = true
        };

    private sealed class FindContext
    {
        public FakeGraphCalendarApi Graph { get; } = new();

        public CalendarService Service { get; }

        public FindContext()
        {
            Service = new(new FakeUserTokenAccessor(), new FakeOboTokenClient(), Graph, new FakeTimeZoneProvider(), TestOption.Value, NullLogger<CalendarService>.Instance);

            // Every meeting of the page can be read by its id, an unknown id is rejected as Graph does
            Graph.GetEventOverride = id => Graph.Page.Value.Find(value => value.Id == id)
                ?? throw new GraphApiException(HttpStatusCode.BadRequest, "ErrorInvalidIdMalformed");
        }
    }
}
