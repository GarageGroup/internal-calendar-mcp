using System;
using System.Text.RegularExpressions;

namespace GarageGroup.Internal.Calendar.Mcp;

internal static partial class MeetingText
{
    // Outlook appends the Teams block to the text of an online meeting: a line of underscores, "Microsoft Teams meeting",
    // the join link, the meeting id, the passcode and help links. People need only what was written above it
    internal static string? WithoutTeamsBlock(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var match = TeamsBlockRegex().Match(text);
        var result = (match.Success ? text[..match.Index] : text).Trim();

        return result.Length is 0 ? null : result;
    }

    // Video call services whose links people put into the meeting text. A host that starts with a dot allows its subdomains.
    // The bot shows a link only to these services, so the list is the same there
    private static readonly string[] CallHosts =
    [
        "teams.microsoft.com", "teams.live.com",
        "telemost.yandex.ru", "telemost.360.yandex.ru", "telemost.yandex.com",
        "zoom.us", ".zoom.us",
        "join.skype.com",
        "meet.google.com"
    ];

    // The first link to a video call in the text, or null
    internal static string? FindCallLink(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        foreach (Match match in LinkRegex().Matches(text))
        {
            var value = match.Value.TrimEnd('.', ',', ';', ')', '>', '"', '\'');
            if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
                Array.Exists(CallHosts, host => host.StartsWith('.')
                    ? uri.Host.EndsWith(host, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase)))
            {
                return value;
            }
        }

        return null;
    }

    // The text without the link, which the card shows as a separate button
    internal static string? WithoutLink(string? text, string link)
    {
        var result = text?.Replace(link, string.Empty, StringComparison.Ordinal).Trim();
        return string.IsNullOrEmpty(result) ? null : result;
    }

    [GeneratedRegex(@"https://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkRegex();

    // A run of underscores followed by the Teams heading, in English or in Russian. A newer Teams block has no underscores:
    // then the heading counts only when the link to the Teams meeting follows it, so a text that mentions Teams stays
    [GeneratedRegex(
        @"_{10,}\s*(?:Microsoft Teams|Собрание Microsoft Teams|Совещание Microsoft Teams)" +
        @"|(?:Microsoft Teams(?:\s+meeting)?|(?:Собрание|Совещание)\s+Microsoft Teams)(?=[\s\S]{0,300}https://teams\.microsoft\.com/)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TeamsBlockRegex();
}
