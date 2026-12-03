using System;
using System.Collections.Generic;
using System.Linq;

namespace GarageGroup.Internal.Calendar.Mcp;

// The project, opportunity, lead or incident of the Timesheet service a meeting relates to.
// It is kept in the meeting as hidden extended properties, so the agent reads the exact identifier later,
// and as a visible line of the meeting text for people in Outlook
internal sealed record class MeetingProject(string Id, string Type, string Name)
{
    // The namespace of the extended properties of this application. It must never change: existing meetings use it
    private const string PropertySet = "{56d53a0c-d30a-4b1c-b411-5c0171b6b967}";

    internal static readonly string IdPropertyId = $"String {PropertySet} Name GarageProjectId";

    internal static readonly string TypePropertyId = $"String {PropertySet} Name GarageProjectType";

    internal static readonly string NamePropertyId = $"String {PropertySet} Name GarageProjectName";

    internal const int MaxNameLength = 200;

    // The comment the time of the meeting is booked with. It is kept hidden: the invitation text stays as the user wrote it
    internal static readonly string TimesheetCommentPropertyId = $"String {PropertySet} Name GarageTimesheetComment";

    internal const int MaxTimesheetCommentLength = 500;

    internal static string? ReadTimesheetComment(IEnumerable<GraphExtendedProperty>? properties)
        =>
        properties?.FirstOrDefault(property => string.Equals(property.Id, TimesheetCommentPropertyId, StringComparison.OrdinalIgnoreCase))?.Value is { Length: > 0 } value
            ? value
            : null;

    // The types of the Timesheet service and their names in the meeting text
    private static readonly Dictionary<string, string> TypeLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Project"] = "Проект",
        ["Opportunity"] = "Сделка",
        ["Lead"] = "Лид",
        ["Incident"] = "Инцидент"
    };

    internal static IReadOnlyCollection<string> Types
        =>
        TypeLabels.Keys;

    // The type in the spelling of the Timesheet service or null if it is unknown
    internal static string? NormalizeType(string? type)
        =>
        string.IsNullOrWhiteSpace(type) ? null : TypeLabels.Keys.FirstOrDefault(key => string.Equals(key, type.Trim(), StringComparison.OrdinalIgnoreCase));

    internal string TextLine
        =>
        $"{TypeLabels[Type]}: {Name}";

    internal List<GraphExtendedProperty> ToExtendedProperties()
        =>
        [new(IdPropertyId, Id), new(TypePropertyId, Type), new(NamePropertyId, Name)];

    internal static MeetingProject? FromExtendedProperties(IEnumerable<GraphExtendedProperty>? properties)
    {
        if (properties is null)
        {
            return null;
        }

        string? Find(string id)
            =>
            properties.FirstOrDefault(property => string.Equals(property.Id, id, StringComparison.OrdinalIgnoreCase))?.Value;

        var projectId = Find(IdPropertyId);
        var type = NormalizeType(Find(TypePropertyId));

        return string.IsNullOrWhiteSpace(projectId) || type is null ? null : new(projectId, type, Find(NamePropertyId) ?? string.Empty);
    }
}
