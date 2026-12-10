using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GarageGroup.Internal.Calendar.Mcp;

// Microsoft Graph answers 429 when the requests to a mailbox come too often or too many of them run at once,
// for example when the bot cancels several meetings at a time. Such a request has not been processed, so it is safe
// to send it again after the time Microsoft Graph names
internal sealed class GraphThrottlingHandler : DelegatingHandler
{
    internal const int MaxRetryCount = 3;

    // A longer wait does not fit into the time of one tool call: such an answer is returned without a retry
    internal static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(10);

    // The requests refused together would come back together without a random addition to the wait
    internal static readonly TimeSpan MaxJitter = TimeSpan.FromMilliseconds(500);

    private readonly ILogger logger;

    private readonly Func<TimeSpan, CancellationToken, Task> delayAsync;

    internal GraphThrottlingHandler(
        HttpMessageHandler innerHandler, ILogger logger, Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
        : base(innerHandler)
    {
        this.logger = logger;
        this.delayAsync = delayAsync ?? Task.Delay;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        for (var retryCount = 0; ; retryCount++)
        {
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode is not HttpStatusCode.TooManyRequests)
            {
                return response;
            }

            var delay = GetDelay(response, retryCount);
            if (retryCount >= MaxRetryCount || delay > MaxDelay)
            {
                logger.LogWarning(
                    "Microsoft Graph has throttled {method} {path} and it is not retried: retries {retryCount}, the wait asked {delay}",
                    request.Method, request.RequestUri?.AbsolutePath, retryCount, delay);

                return response;
            }

            delay += TimeSpan.FromMilliseconds(Random.Shared.Next((int)MaxJitter.TotalMilliseconds + 1));

            logger.LogWarning(
                "Microsoft Graph has throttled {method} {path}: retry {retryNumber} of {maxRetryCount} in {delay}",
                request.Method, request.RequestUri?.AbsolutePath, retryCount + 1, MaxRetryCount, delay);

            response.Dispose();
            await delayAsync.Invoke(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    // The wait Microsoft Graph asks for in Retry-After; without the header the wait doubles with every retry
    private static TimeSpan GetDelay(HttpResponseMessage response, int retryCount)
    {
        var retryAfter = response.Headers.RetryAfter;

        var delay = retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow ?? TimeSpan.FromSeconds(1 << retryCount);
        return delay > TimeSpan.Zero ? delay : TimeSpan.Zero;
    }
}
