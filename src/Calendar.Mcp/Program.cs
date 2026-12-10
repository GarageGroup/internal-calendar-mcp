using System;
using System.Net.Http;
using Azure.Core;
using Azure.Identity;
using GarageGroup.Internal.Calendar.Mcp;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

var builder = WebApplication.CreateBuilder(args);

// A record takes one line with the time in UTC: App Service sends every line of the console to the log as a separate record
builder.Logging.AddSimpleConsole(static console =>
{
    console.SingleLine = true;
    console.ColorBehavior = LoggerColorBehavior.Disabled;
    console.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z' ";
    console.UseUtcTimestamp = true;
});

var option = CalendarMcpOptionReader.Read(builder.Configuration);

builder.Services
    .AddSingleton(option)
    .AddSingleton(TimeProvider.System)
    .AddHttpContextAccessor()
    .AddSingleton<IUserTokenAccessor, HttpUserTokenAccessor>()
    .AddSingleton<IOboTokenClient>(static serviceProvider => CreateOboTokenClient(serviceProvider.GetRequiredService<CalendarMcpOption>()))
    .AddSingleton<IGraphCalendarApi>(static serviceProvider => new GraphCalendarApi(
        CreateGraphHttpClient(serviceProvider.GetRequiredService<ILogger<GraphThrottlingHandler>>()),
        serviceProvider.GetRequiredService<CalendarMcpOption>().GraphBaseAddress))
    .AddSingleton<IUserTimeZoneProvider, GraphUserTimeZoneProvider>()
    .AddScoped<CalendarService>();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(jwt => CalendarTokenValidation.Configure(jwt, option));

builder.Services.AddAuthorization();

builder.Services
    .AddMcpServer()
    .WithHttpTransport(static transport => transport.Stateless = true)
    .WithTools<CalendarTools>();

var app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

// The release workflow writes the version into Info:Version, and the deployment checks it here
app.MapGet("/health", static (IConfiguration configuration) => Results.Ok(new { status = "Healthy", version = configuration["Info:Version"] }));
app.MapMcp("/mcp").RequireAuthorization();

app.Run();

static HttpClient CreateHttpClient()
    =>
    new(CreateHttpHandler())
    {
        Timeout = TimeSpan.FromSeconds(30)
    };

// The timeout covers a request with its retries: three waits of up to ten seconds and the requests themselves
static HttpClient CreateGraphHttpClient(ILogger logger)
    =>
    new(new GraphThrottlingHandler(CreateHttpHandler(), logger))
    {
        Timeout = TimeSpan.FromSeconds(60)
    };

static SocketsHttpHandler CreateHttpHandler()
    =>
    new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

static OboTokenClient CreateOboTokenClient(CalendarMcpOption option)
{
    if (string.IsNullOrEmpty(option.ClientSecret) is false)
    {
        return new(CreateHttpClient(), option, clientAssertionProvider: null, TimeProvider.System);
    }

    // In Azure the application proves itself with a Managed Identity token registered as its federated credential
    var credential = new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(option.ManagedIdentityClientId));

    return new(
        CreateHttpClient(),
        option,
        async cancellationToken =>
        {
            var token = await credential.GetTokenAsync(new TokenRequestContext([OboTokenClient.ClientAssertionScope]), cancellationToken);
            return token.Token;
        },
        TimeProvider.System);
}

public partial class Program;
