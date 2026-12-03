using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Web;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public static class OboTokenClientTest
{
    [Fact]
    public static async Task GetGraphTokenAsync_ClientSecret_ExpectOnBehalfOfFormAndCachedToken()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => FakeHttpMessageHandler.Json("""{"access_token":"graph-token","expires_in":3600}"""));

        var client = new OboTokenClient(new(handler), TestOption.Value, clientAssertionProvider: null, new FakeTimeProvider());

        Assert.Equal("graph-token", await client.GetGraphTokenAsync("user-token", TestContext.Current.CancellationToken));
        Assert.Equal("graph-token", await client.GetGraphTokenAsync("user-token", TestContext.Current.CancellationToken));

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://login.microsoftonline.com/tenant-id/oauth2/v2.0/token", request.Uri.AbsoluteUri);

        var form = HttpUtility.ParseQueryString(request.Body);
        Assert.Equal("urn:ietf:params:oauth:grant-type:jwt-bearer", form["grant_type"]);
        Assert.Equal("on_behalf_of", form["requested_token_use"]);
        Assert.Equal("user-token", form["assertion"]);
        Assert.Equal("https://graph.microsoft.com/.default", form["scope"]);
        Assert.Equal("client-id", form["client_id"]);
        Assert.Equal(TestOption.ClientSecret, form["client_secret"]);
        Assert.Null(form["client_assertion"]);
    }

    [Fact]
    public static async Task GetGraphTokenAsync_ManagedIdentity_ExpectClientAssertion()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => FakeHttpMessageHandler.Json("""{"access_token":"graph-token","expires_in":3600}"""));

        var option = TestOption.Value with { ClientSecret = null, ManagedIdentityClientId = "identity" };
        var client = new OboTokenClient(new(handler), option, static _ => ValueTask.FromResult("assertion"), new FakeTimeProvider());

        _ = await client.GetGraphTokenAsync("user-token", TestContext.Current.CancellationToken);

        var form = HttpUtility.ParseQueryString(Assert.Single(handler.Requests).Body);
        Assert.Equal("assertion", form["client_assertion"]);
        Assert.Equal("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", form["client_assertion_type"]);
        Assert.Null(form["client_secret"]);
    }

    [Fact]
    public static async Task GetGraphTokenAsync_TokenExpired_ExpectNewExchange()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => FakeHttpMessageHandler.Json("""{"access_token":"graph-token","expires_in":3600}"""));

        var time = new FakeTimeProvider();
        var client = new OboTokenClient(new(handler), TestOption.Value, clientAssertionProvider: null, time);

        _ = await client.GetGraphTokenAsync("user-token", TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromMinutes(56));
        _ = await client.GetGraphTokenAsync("user-token", TestContext.Current.CancellationToken);

        // Another user token is never served from the cache of the first one
        _ = await client.GetGraphTokenAsync("another-user-token", TestContext.Current.CancellationToken);

        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public static async Task GetGraphTokenAsync_EndpointReturnsError_ExpectOboTokenException()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => FakeHttpMessageHandler.Json(
                """{"error":"invalid_grant","error_description":"AADSTS65001: consent required"}""", HttpStatusCode.BadRequest));

        var client = new OboTokenClient(new(handler), TestOption.Value, clientAssertionProvider: null, new FakeTimeProvider());

        var exception = await Assert.ThrowsAsync<OboTokenException>(
            async () => await client.GetGraphTokenAsync("user-token", TestContext.Current.CancellationToken));

        Assert.Contains("invalid_grant", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("user-token", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public static async Task GetGraphTokenAsync_EndpointReturnsHtml_ExpectOboTokenException()
    {
        var handler = new FakeHttpMessageHandler(
            static _ => new HttpResponseMessage(HttpStatusCode.BadGateway) { Content = new StringContent("<html></html>") });

        var client = new OboTokenClient(new(handler), TestOption.Value, clientAssertionProvider: null, new FakeTimeProvider());

        _ = await Assert.ThrowsAsync<OboTokenException>(
            async () => await client.GetGraphTokenAsync("user-token", TestContext.Current.CancellationToken));
    }
}
