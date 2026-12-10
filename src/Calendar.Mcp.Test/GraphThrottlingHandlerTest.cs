using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class GraphThrottlingHandlerTest
{
    [Fact]
    public static async Task PostEventActionAsync_ThrottledOnce_ExpectRequestIsRepeatedAfterTheWaitOfRetryAfter()
    {
        var context = new HandlerContext(static number => number is 1 ? Throttled(retryAfterSeconds: 2) : new(HttpStatusCode.Accepted));
        var api = new GraphCalendarApi(context.HttpClient, new("https://graph.example/v1.0/"));

        await api.PostEventActionAsync("graph-token", "event-id", "cancel", new() { Comment = "Moved" }, TestContext.Current.CancellationToken);

        Assert.Equal(2, context.Inner.Requests.Count);
        Assert.All(
            context.Inner.Requests,
            static request =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("https://graph.example/v1.0/me/events/event-id/cancel", request.Uri.AbsoluteUri);
                Assert.Equal("Bearer graph-token", request.Authorization);
                Assert.Equal("""{"comment":"Moved"}""", request.Body);
            });

        var delay = Assert.Single(context.Delays);
        Assert.InRange(delay, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2) + GraphThrottlingHandler.MaxJitter);
    }

    [Fact]
    public static async Task SendAsync_ThrottledWithoutRetryAfter_ExpectTheWaitDoublesWithEveryRetry()
    {
        var context = new HandlerContext(static number => number <= 3 ? Throttled(retryAfterSeconds: null) : new(HttpStatusCode.OK));

        using var response = await context.HttpClient.GetAsync(new Uri("https://graph.example/v1.0/me"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(4, context.Inner.Requests.Count);

        Assert.Equal(3, context.Delays.Count);
        Assert.InRange(context.Delays[0], TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1) + GraphThrottlingHandler.MaxJitter);
        Assert.InRange(context.Delays[1], TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2) + GraphThrottlingHandler.MaxJitter);
        Assert.InRange(context.Delays[2], TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4) + GraphThrottlingHandler.MaxJitter);
    }

    [Fact]
    public static async Task PostEventActionAsync_ThrottledEveryTime_ExpectGraphApiExceptionAfterTheLastRetry()
    {
        var context = new HandlerContext(static _ => Throttled(retryAfterSeconds: 1));
        var api = new GraphCalendarApi(context.HttpClient, new("https://graph.example/v1.0/"));

        var exception = await Assert.ThrowsAsync<GraphApiException>(
            async () => await api.PostEventActionAsync("graph-token", "event-id", "cancel", null, TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.TooManyRequests, exception.StatusCode);
        Assert.Contains("ApplicationThrottled", exception.Message, StringComparison.Ordinal);

        Assert.Equal(GraphThrottlingHandler.MaxRetryCount + 1, context.Inner.Requests.Count);
        Assert.Equal(GraphThrottlingHandler.MaxRetryCount, context.Delays.Count);
    }

    [Fact]
    public static async Task SendAsync_RetryAfterIsLongerThanTheLimit_ExpectThrottledResponseWithoutRetry()
    {
        var context = new HandlerContext(static _ => Throttled(retryAfterSeconds: 60));

        using var response = await context.HttpClient.GetAsync(new Uri("https://graph.example/v1.0/me"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        _ = Assert.Single(context.Inner.Requests);
        Assert.Empty(context.Delays);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.NotFound)]
    public static async Task SendAsync_AnotherFailure_ExpectNoRetry(HttpStatusCode statusCode)
    {
        // Only a throttled request is known not to have been processed: another failed one is not sent again
        var context = new HandlerContext(_ => new(statusCode));

        using var response = await context.HttpClient.PostAsync(
            new Uri("https://graph.example/v1.0/me/events"), new StringContent("{}"), TestContext.Current.CancellationToken);

        Assert.Equal(statusCode, response.StatusCode);
        _ = Assert.Single(context.Inner.Requests);
        Assert.Empty(context.Delays);
    }

    private static HttpResponseMessage Throttled(int? retryAfterSeconds)
    {
        var response = FakeHttpMessageHandler.Json(
            """{"error":{"code":"ApplicationThrottled","message":"Application is over its MailboxConcurrency limit."}}""",
            HttpStatusCode.TooManyRequests);

        if (retryAfterSeconds is not null)
        {
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(retryAfterSeconds.Value));
        }

        return response;
    }

    private sealed class HandlerContext
    {
        // The answer is chosen by the number of the request, starting with one
        internal HandlerContext(Func<int, HttpResponseMessage> respond)
        {
            Inner = new(_ => respond.Invoke(Inner!.Requests.Count));

            HttpClient = new(
                new GraphThrottlingHandler(
                    Inner,
                    NullLogger.Instance,
                    (delay, _) =>
                    {
                        Delays.Add(delay);
                        return Task.CompletedTask;
                    }));
        }

        internal FakeHttpMessageHandler Inner { get; }

        internal HttpClient HttpClient { get; }

        internal List<TimeSpan> Delays { get; } = [];
    }
}
