using System;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class CalendarTimeTest
{
    private static readonly TimeZoneInfo Moscow = TimeZoneInfo.FindSystemTimeZoneById("Europe/Moscow");

    [Theory]
    [InlineData("2026-12-01T10:00:00+03:00", "2026-12-01T07:00:00")]
    [InlineData("2026-12-01T07:00:00Z", "2026-12-01T07:00:00")]
    [InlineData("2026-12-01T10:00:00", "2026-12-01T07:00:00")]
    [InlineData("2026-12-01T10:00", "2026-12-01T07:00:00")]
    [InlineData("2026-12-01T12:00:00+05:00", "2026-12-01T07:00:00")]
    public static void TryParseToUtc_ValidValue_ExpectUtc(string value, string expectedUtc)
    {
        Assert.True(CalendarTime.TryParseToUtc(value, Moscow, out var actual));

        Assert.Equal(DateTimeKind.Utc, actual.Kind);
        Assert.Equal(DateTime.Parse(expectedUtc, System.Globalization.CultureInfo.InvariantCulture), DateTime.SpecifyKind(actual, DateTimeKind.Unspecified));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("tomorrow")]
    [InlineData("2026-13-01T10:00:00")]
    public static void TryParseToUtc_InvalidValue_ExpectFalse(string? value)
        =>
        Assert.False(CalendarTime.TryParseToUtc(value, Moscow, out _));

    [Fact]
    public static void ParseGraphUtc_GraphValue_ExpectUtc()
    {
        var actual = CalendarTime.ParseGraphUtc(new("2026-12-01T07:00:00.0000000", "UTC"));

        Assert.Equal(new DateTime(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), actual);
        Assert.Equal(DateTimeKind.Utc, actual!.Value.Kind);
        Assert.Null(CalendarTime.ParseGraphUtc(null));
    }

    [Fact]
    public static void Format_Utc_ExpectTimeInZoneWithOffset()
        =>
        Assert.Equal("2026-12-01T10:00:00+03:00", CalendarTime.Format(new(2026, 12, 1, 7, 0, 0, DateTimeKind.Utc), Moscow));
}
