using System;
using System.Linq;
using Microsoft.Extensions.Configuration;

namespace GarageGroup.Internal.Calendar.Mcp;

internal static class CalendarMcpOptionReader
{
    private const string SectionName = "Calendar";

    internal static CalendarMcpOption Read(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);

        var tenantId = OrNull(section["TenantId"]) ?? throw new InvalidOperationException("Calendar:TenantId must be specified.");
        var clientId = OrNull(section["ClientId"]) ?? throw new InvalidOperationException("Calendar:ClientId must be specified.");

        var clientSecret = OrNull(section["ClientSecret"]);
        var managedIdentityClientId = OrNull(section["ManagedIdentityClientId"]);

        if (clientSecret is null && managedIdentityClientId is null)
        {
            throw new InvalidOperationException("Calendar:ManagedIdentityClientId or Calendar:ClientSecret must be specified.");
        }

        var audiences = ReadArray(section, "Audiences");
        var allowedClientIds = ReadArray(section, "AllowedClientIds");

        var option = new CalendarMcpOption
        {
            TenantId = tenantId,
            ClientId = clientId,
            // The bot requests the token for '<Application ID URI>/.default': the audience is either the URI or the client id
            Audiences = audiences.Length > 0 ? audiences : [clientId, "api://" + clientId],
            AllowedClientIds = allowedClientIds.Length > 0 ? allowedClientIds : [clientId],
            ClientSecret = clientSecret,
            ManagedIdentityClientId = managedIdentityClientId,
            TimeZone = TimeZoneInfo.FindSystemTimeZoneById(OrNull(section["TimeZoneId"]) ?? "Europe/Moscow")
        };

        if (Uri.TryCreate(section["GraphBaseAddress"], UriKind.Absolute, out var graphBaseAddress))
        {
            option = option with { GraphBaseAddress = graphBaseAddress };
        }

        return option with
        {
            MaxListDays = section.GetValue("MaxListDays", option.MaxListDays),
            MaxListCount = section.GetValue("MaxListCount", option.MaxListCount),
            CompactListThreshold = section.GetValue("CompactListThreshold", option.CompactListThreshold)
        };
    }

    private static string[] ReadArray(IConfigurationSection section, string key)
        =>
        (section.GetSection(key).Get<string[]>() ?? [])
        .Where(static value => string.IsNullOrWhiteSpace(value) is false)
        .ToArray();

    private static string? OrNull(string? value)
        =>
        string.IsNullOrWhiteSpace(value) ? null : value;
}
