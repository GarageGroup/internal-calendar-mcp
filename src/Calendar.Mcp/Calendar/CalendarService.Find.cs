using System;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace GarageGroup.Internal.Calendar.Mcp;

// How the model points to a meeting: by the id from list_meetings and, as a fallback, by the start and the title.
// An Outlook id is about 150 characters long and a model sometimes copies it with a mistake
internal sealed record class MeetingLocator(string? Id, string? Start, string? Subject);

partial class CalendarService
{
    private const int MaxMeetingsAtOneStart = 50;

    private const string CorruptDataErrorCode = "ErrorCorruptData";

    private static readonly string[] CancelledPrefixes = ["Canceled:", "Cancelled:", "Отменено:", "Отменена:"];

    // Microsoft Graph rejects an id the model has changed with 400 or 404, and with 500 ErrorCorruptData
    // when the changed id still looks like an id
    private static bool IsUnknownId(GraphApiException exception)
        =>
        exception.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound ||
        exception is { StatusCode: HttpStatusCode.InternalServerError, ErrorCode: CorruptDataErrorCode };

    private async ValueTask<GraphEvent> FindEventAsync(string graphToken, MeetingLocator locator, CancellationToken cancellationToken)
    {
        var id = locator.Id?.Trim();
        var hasStart = string.IsNullOrWhiteSpace(locator.Start) is false;

        if (string.IsNullOrEmpty(id) is false)
        {
            try
            {
                return await graphApi.GetEventAsync(graphToken, id, cancellationToken).ConfigureAwait(false);
            }
            catch (GraphApiException exception) when (hasStart && IsUnknownId(exception))
            {
                logger.LogDebugUnknownId(exception);
            }
        }
        else if (hasStart is false)
        {
            throw new CalendarRequestException("Pass 'meetingId' from list_meetings, or 'meetingStart' and 'meetingSubject' of the meeting.");
        }

        var startUtc = ParseTime(locator.Start, "meetingStart");
        var page = await CallGraphAsync(
            () => graphApi.GetEventsAsync(graphToken, startUtc, startUtc.AddMinutes(1), MaxMeetingsAtOneStart, cancellationToken)).ConfigureAwait(false);

        var subject = NormalizeSubject(locator.Subject);
        var candidates = page.Value.Where(value => CalendarTime.ParseGraphUtc(value.Start) == startUtc).ToList();

        if (candidates.Count > 1 && subject.Length > 0)
        {
            var exact = candidates.Where(value => string.Equals(NormalizeSubject(value.Subject), subject, StringComparison.OrdinalIgnoreCase)).ToList();
            candidates = exact.Count > 0
                ? exact
                : [.. candidates.Where(value => NormalizeSubject(value.Subject).Contains(subject, StringComparison.OrdinalIgnoreCase))];
        }

        return candidates switch
        {
            [var single] => await CallGraphAsync(() => graphApi.GetEventAsync(graphToken, single.Id.OrEmpty(), cancellationToken)).ConfigureAwait(false),
            [] => throw new CalendarRequestException(
                $"No meeting starts at {CalendarTime.Format(startUtc, zone)}" + (subject.Length > 0 ? $" with the title '{locator.Subject}'." : ".")),
            _ => throw new CalendarRequestException(
                $"Several meetings start at {CalendarTime.Format(startUtc, zone)}: " +
                string.Join("; ", candidates.Select(static value => value.Subject)) + ". Ask the user which one and pass its 'meetingSubject'.")
        };
    }

    // Outlook adds "Canceled:" to the title of a cancelled meeting, and the cancellation is shown separately
    internal static string NormalizeSubject(string? subject)
    {
        var value = subject?.Trim() ?? string.Empty;
        var prefix = Array.Find(CancelledPrefixes, prefix => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

        return prefix is null ? value : value[prefix.Length..].Trim();
    }
}

internal static partial class CalendarServiceLog
{
    [Microsoft.Extensions.Logging.LoggerMessage(
        Level = Microsoft.Extensions.Logging.LogLevel.Information,
        Message = "The meeting id is not accepted by Microsoft Graph; the meeting is looked up by its start")]
    internal static partial void LogDebugUnknownId(this Microsoft.Extensions.Logging.ILogger logger, Exception exception);
}
