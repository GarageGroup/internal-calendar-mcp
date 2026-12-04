using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class MeetingTextTest
{
    private const string TeamsBlock =
        "________________________________________________________________________________ Microsoft Teams meeting Join: " +
        "https://teams.microsoft.com/meet/1234?p=abc Meeting ID: 394 226 941 126 845 1 Passcode: vn7ki7Xm " +
        "________________________________ Need help? <https://aka.ms/JoinTeamsMeeting?omkt=en-001> | System reference<https://teams.microsoft.com/l/meetup-join/x>";

    [Theory]
    [InlineData("Созвон тут: https://telemost.yandex.ru/j/12345678901234.", "https://telemost.yandex.ru/j/12345678901234")]
    [InlineData("Zoom https://us02web.zoom.us/j/8765?pwd=AbC, пароль 1", "https://us02web.zoom.us/j/8765?pwd=AbC")]
    [InlineData("https://meet.google.com/abc-defg-hij", "https://meet.google.com/abc-defg-hij")]
    [InlineData("Skype (https://join.skype.com/AbCdEf)", "https://join.skype.com/AbCdEf")]
    [InlineData("Документ https://docs.example.com/x и звонок https://telemost.360.yandex.ru/j/1", "https://telemost.360.yandex.ru/j/1")]
    [InlineData("Ссылка https://zoom.us.evil.example/j/1", null)]
    [InlineData("Просто текст без ссылок", null)]
    [InlineData(null, null)]
    public static void FindCallLink_ExpectFirstLinkToKnownVideoService(string? text, string? expected)
        =>
        Assert.Equal(expected, MeetingText.FindCallLink(text));

    [Fact]
    public static void WithoutLink_LinkOnly_ExpectNull()
        =>
        Assert.Null(MeetingText.WithoutLink("  https://telemost.yandex.ru/j/1  ", "https://telemost.yandex.ru/j/1"));

    // The newer block of Teams: no line of underscores before the heading
    private const string NewTeamsBlock =
        "Microsoft Teams meeting Join: https://teams.microsoft.com/meet/3182378951756407?p=kiBAwlz2wKzLFYpn6g " +
        "Meeting ID: 318 237 895 175 640 7 Passcode: W8UF9mB9 Help: https://aka.ms/JoinTeamsMeeting?omkt=en-US " +
        "System reference: https://teams.microsoft.com/l/meetup-join/x";

    [Theory]
    [InlineData("Проект: Internal IT (TimeSheet, KTU) " + NewTeamsBlock, "Проект: Internal IT (TimeSheet, KTU)")]
    [InlineData("Plan. " + NewTeamsBlock, "Plan.")]
    [InlineData("Созвон в Microsoft Teams, ссылку пришлю позже", "Созвон в Microsoft Teams, ссылку пришлю позже")]
    [InlineData("Agenda: plan\r\n\r\nПроект: Alpha\r\n\r\n" + TeamsBlock, "Agenda: plan\r\n\r\nПроект: Alpha")]
    [InlineData(TeamsBlock, null)]
    [InlineData("Обсудить план\n________________ Собрание Microsoft Teams Присоединиться", "Обсудить план")]
    [InlineData("Просто текст", "Просто текст")]
    [InlineData("Подпись ____________ без Teams", "Подпись ____________ без Teams")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public static void WithoutTeamsBlock_ExpectOnlyTextOfPeople(string? text, string? expected)
        =>
        Assert.Equal(expected, MeetingText.WithoutTeamsBlock(text));
}
