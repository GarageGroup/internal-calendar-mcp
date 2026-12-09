using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace GarageGroup.Internal.Calendar.Mcp.Test;

public sealed class McpServerTest : IClassFixture<McpServerTest.Factory>
{
    private const string UserToken = "valid-user-token";

    private readonly Factory factory;

    public McpServerTest(Factory factory)
        =>
        this.factory = factory;

    [Fact]
    public async Task Health_ExpectOkWithVersion()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync(new Uri("/health", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"version\":\"local\"", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mcp_WithoutToken_ExpectUnauthorized()
    {
        using var client = factory.CreateClient();
        using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, new Uri("/mcp", UriKind.Relative))
        {
            Content = new System.Net.Http.StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json")
        };

        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Mcp_ListTools_ExpectCalendarToolsWithAnnotations()
    {
        await using var client = await CreateMcpClientAsync();
        var tools = await client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["cancel_meeting", "create_meeting", "find_people", "get_meeting", "get_my_profile", "get_schedule", "list_meetings", "respond_meeting", "update_meeting"], tools.Select(static tool => tool.Name).Order(StringComparer.Ordinal));

        var list = tools.Single(static tool => tool.Name == "list_meetings");
        Assert.True(list.ProtocolTool.Annotations?.ReadOnlyHint);

        var create = tools.Single(static tool => tool.Name == "create_meeting");
        Assert.False(create.ProtocolTool.Annotations?.ReadOnlyHint);

        var required = create.ProtocolTool.InputSchema.GetProperty("required").EnumerateArray().Select(static item => item.GetString());
        Assert.Equal(["end", "start", "subject"], required.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Mcp_CallListMeetings_ExpectMeetingsFromGraphOnBehalfOfUser()
    {
        factory.Graph.Page = new()
        {
            Value =
            [
                new()
                {
                    Id = "event-id",
                    Subject = "Planning",
                    Start = new("2026-12-01T07:00:00.0000000", "UTC"),
                    End = new("2026-12-01T08:00:00.0000000", "UTC")
                }
            ]
        };

        await using var client = await CreateMcpClientAsync();
        var result = await client.CallToolAsync(
            "list_meetings",
            new Dictionary<string, object?> { ["from"] = "2026-12-01T00:00", ["to"] = "2026-12-02T00:00" },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotEqual(true, result.IsError);
        Assert.Contains(UserToken, factory.Obo.UserTokens);

        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        using var json = JsonDocument.Parse(text);

        var meeting = json.RootElement.GetProperty("meetings")[0];
        Assert.Equal("Planning", meeting.GetProperty("subject").GetString());
        Assert.Equal("2026-12-01T10:00:00+03:00", meeting.GetProperty("start").GetString());
    }

    [Fact]
    public async Task Mcp_CallListMeetingsWithManyMeetings_ExpectCompactAnswerWithoutEmptyFields()
    {
        factory.Graph.Page = new()
        {
            Value = Enumerable.Range(0, 60).Select(static index => new GraphEvent
            {
                Id = "event-" + index,
                Subject = "Meeting " + index,
                Start = new("2026-12-01T07:00:00.0000000", "UTC"),
                End = new("2026-12-01T08:00:00.0000000", "UTC"),
                Attendees = [new(new("anna@example.com"))],
                BodyPreview = "Text"
            }).ToList()
        };

        await using var client = await CreateMcpClientAsync();
        var result = await client.CallToolAsync(
            "list_meetings",
            new Dictionary<string, object?> { ["from"] = "2026-12-01T00:00", ["to"] = "2026-12-02T00:00" },
            cancellationToken: TestContext.Current.CancellationToken);

        var text = Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;
        using var json = JsonDocument.Parse(text);

        Assert.True(json.RootElement.GetProperty("isCompact").GetBoolean());
        Assert.Equal(60, json.RootElement.GetProperty("meetings").GetArrayLength());

        // Removed fields are not sent at all, so the compact answer is really shorter
        var meeting = json.RootElement.GetProperty("meetings")[0];
        Assert.False(meeting.TryGetProperty("attendees", out _));
        Assert.False(meeting.TryGetProperty("description", out _));
        Assert.Equal("Meeting 0", meeting.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task Mcp_CallCreateMeetingWithInvalidTime_ExpectToolErrorWithReason()
    {
        await using var client = await CreateMcpClientAsync();
        var result = await client.CallToolAsync(
            "create_meeting",
            new Dictionary<string, object?> { ["subject"] = "Planning", ["start"] = "soon", ["end"] = "2026-12-01T11:00" },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsError);
        Assert.Contains("ISO 8601", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text, StringComparison.Ordinal);
    }

    private async Task<McpClient> CreateMcpClientAsync()
    {
        var httpClient = factory.CreateClient();

        var transport = new HttpClientTransport(
            new()
            {
                Endpoint = new(httpClient.BaseAddress!, "/mcp"),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = "Bearer " + UserToken }
            },
            httpClient,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);

        return await McpClient.CreateAsync(transport, cancellationToken: TestContext.Current.CancellationToken);
    }

    public sealed class Factory : WebApplicationFactory<Program>
    {
        internal FakeOboTokenClient Obo { get; } = new();

        internal FakeGraphCalendarApi Graph { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("Calendar:TenantId", "tenant-id");
            builder.UseSetting("Calendar:ClientId", "client-id");
            builder.UseSetting("Calendar:ClientSecret", TestOption.ClientSecret);

            builder.ConfigureTestServices(services =>
            {
                _ = services.AddSingleton<IOboTokenClient>(Obo);
                _ = services.AddSingleton<IGraphCalendarApi>(Graph);

                // The token is checked by a test scheme instead of Microsoft Entra ID
                _ = services.AddAuthentication(TestAuthenticationHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, null);

                _ = services.PostConfigure<AuthenticationOptions>(static options =>
                {
                    options.DefaultScheme = TestAuthenticationHandler.SchemeName;
                    options.DefaultAuthenticateScheme = TestAuthenticationHandler.SchemeName;
                    options.DefaultChallengeScheme = TestAuthenticationHandler.SchemeName;
                });
            });
        }
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        internal const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers.Authorization.ToString() != "Bearer " + UserToken)
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim("scp", "access_as_user"), new Claim("azp", "client-id")], SchemeName);
            return Task.FromResult(AuthenticateResult.Success(new(new(identity), SchemeName)));
        }
    }
}
