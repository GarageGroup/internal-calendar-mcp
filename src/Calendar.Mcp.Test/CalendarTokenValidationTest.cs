using System.Security.Claims;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class CalendarTokenValidationTest
{
    [Theory]
    [InlineData("azp")]
    [InlineData("appid")]
    public static void Validate_UserTokenOfAllowedClient_ExpectNull(string clientClaim)
        =>
        Assert.Null(CalendarTokenValidation.Validate(Principal(("scp", "access_as_user"), (clientClaim, "client-id")), TestOption.Value));

    [Fact]
    public static void Validate_ApplicationToken_ExpectFailure()
        =>
        Assert.NotNull(CalendarTokenValidation.Validate(Principal(("roles", "Calendar.Read"), ("azp", "client-id")), TestOption.Value));

    [Fact]
    public static void Validate_UnknownClient_ExpectFailure()
        =>
        Assert.NotNull(CalendarTokenValidation.Validate(Principal(("scp", "access_as_user"), ("azp", "another-client")), TestOption.Value));

    [Fact]
    public static void Validate_NoClient_ExpectFailure()
        =>
        Assert.NotNull(CalendarTokenValidation.Validate(Principal(("scp", "access_as_user")), TestOption.Value));

    private static ClaimsPrincipal Principal(params (string Type, string Value)[] claims)
    {
        var identity = new ClaimsIdentity("Bearer");
        foreach (var (type, value) in claims)
        {
            identity.AddClaim(new(type, value));
        }

        return new(identity);
    }
}
