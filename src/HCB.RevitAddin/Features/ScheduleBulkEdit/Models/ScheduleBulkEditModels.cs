using System;
using Autodesk.Revit.DB;

namespace HCB.RevitAddin.Features.ScheduleBulkEdit.Models;

/// <summary>What a filter rule does on each selected schedule.</summary>
public enum ScheduleFilterAction
{
    /// <summary>Replaces the first filter with the same field and condition; adds a filter when there is none.</summary>
    Set,

    /// <summary>Always appends a new filter.</summary>
    Add,

    /// <summary>Removes filters on the field: all of them, or only those with the given condition and value.</summary>
    Remove
}

/// <summary>
/// A schedule field identified the same way in every schedule: field type + parameter id
/// (or the field name for formulas and other fields without a parameter).
/// Cached by the window, so the value lookup survives a change of the selected schedules.
/// </summary>
public sealed class ScheduleFieldOption
{
    public ScheduleFieldOption(string key, string name, ScheduleFieldType fieldType, ElementId parameterId)
    {
        Key = key;
        Name = name;
        FieldType = fieldType;
        ParameterId = parameterId;
    }

    public string Key { get; }

    public string Name { get; }

    public ScheduleFieldType FieldType { get; }

    public ElementId ParameterId { get; }

    /// <summary>Selected schedules that contain the field.</summary>
    public int PresentCount { get; set; }

    /// <summary>Selected schedules that do not contain the field but can add it.</summary>
    public int AvailableCount { get; set; }

    public int SelectedCount { get; set; }

    /// <summary>Storage of the parameter, read from a sample element; null until sampled or when unknown.</summary>
    public StorageType? Storage { get; set; }

    public bool IsSampled { get; set; }

    /// <summary>Values seen in the schedules, shown as suggestions.</summary>
    public List<string> Suggestions { get; } = [];

    /// <summary>Display text to element id, for fields that store an element (level, type, system...).</summary>
    public Dictionary<string, ElementId> ElementIdsByText { get; } = new(StringComparer.CurrentCultureIgnoreCase);

    public string DisplayName
    {
        get
        {
            string kind = FieldType == ScheduleFieldType.ElementType ? " (typ)" : string.Empty;
            string where = PresentCount == SelectedCount
                ? string.Empty
                : PresentCount > 0
                    ? $"  [w {PresentCount}/{SelectedCount}]"
                    : $"  [poza zestawieniem, dostępne w {AvailableCount}/{SelectedCount}]";
            return Name + kind + where;
        }
    }

    public override string ToString() => DisplayName;
}

public sealed class ScheduleFilterTypeOption
{
    public ScheduleFilterTypeOption(ScheduleFilterType type, string label)
    {
        Type = type;
        Label = label;
    }

    public ScheduleFilterType Type { get; }

    public string Label { get; }

    public bool NeedsValue => Type is not (ScheduleFilterType.HasValue or ScheduleFilterType.HasNoValue or ScheduleFilterType.HasParameter);

    public bool IsSubstring => Type is ScheduleFilterType.Contains or ScheduleFilterType.NotContains
        or ScheduleFilterType.BeginsWith or ScheduleFilterType.NotBeginsWith
        or ScheduleFilterType.EndsWith or ScheduleFilterType.NotEndsWith;

    public override string ToString() => Label;

    public static IReadOnlyList<ScheduleFilterTypeOption> All { get; } =
    [
        new(ScheduleFilterType.Equal, "równa się"),
        new(ScheduleFilterType.NotEqual, "nie równa się"),
        new(ScheduleFilterType.GreaterThan, "większe niż"),
        new(ScheduleFilterType.GreaterThanOrEqual, "większe lub równe"),
        new(ScheduleFilterType.LessThan, "mniejsze niż"),
        new(ScheduleFilterType.LessThanOrEqual, "mniejsze lub równe"),
        new(ScheduleFilterType.Contains, "zawiera"),
        new(ScheduleFilterType.NotContains, "nie zawiera"),
        new(ScheduleFilterType.BeginsWith, "zaczyna się od"),
        new(ScheduleFilterType.NotBeginsWith, "nie zaczyna się od"),
        new(ScheduleFilterType.EndsWith, "kończy się na"),
        new(ScheduleFilterType.NotEndsWith, "nie kończy się na"),
        new(ScheduleFilterType.HasValue, "ma wartość"),
        new(ScheduleFilterType.HasNoValue, "nie ma wartości"),
        new(ScheduleFilterType.HasParameter, "ma parametr")
    ];

    public static ScheduleFilterTypeOption Get(ScheduleFilterType type) =>
        All.FirstOrDefault(option => option.Type == type) ?? All[0];
}

public sealed class ScheduleFilterRule
{
    public ScheduleFilterRule(ScheduleFilterAction action, ScheduleFieldOption field, ScheduleFilterTypeOption filterType, string valueText)
    {
        Action = action;
        Field = field;
        FilterType = filterType;
        ValueText = valueText;
    }

    public ScheduleFilterAction Action { get; }

    public ScheduleFieldOption Field { get; }

    public ScheduleFilterTypeOption FilterType { get; }

    public string ValueText { get; }

    public string Summary
    {
        get
        {
            string action = Action switch
            {
                ScheduleFilterAction.Set => "Ustaw",
                ScheduleFilterAction.Add => "Dodaj",
                _ => "Usuń"
            };
            if (Action == ScheduleFilterAction.Remove && (!FilterType.NeedsValue || ValueText.Trim().Length == 0))
            {
                return $"{action}:  wszystkie filtry pola \"{Field.Name}\"";
            }

            string value = FilterType.NeedsValue ? $" \"{ValueText}\"" : string.Empty;
            return $"{action}:  {Field.Name} {FilterType.Label}{value}";
        }
    }

    public override string ToString() => Summary;
}

/// <summary>Appearance changes; null means "leave as is".</summary>
public sealed class ScheduleAppearanceOptions
{
    public bool? ShowTitle { get; set; }

    public bool? ShowHeaders { get; set; }

    public bool? ShowGridLines { get; set; }

    public bool? StripedRows { get; set; }

    public bool? StripedRowsOnSheets { get; set; }

    public ElementId? TitleTextTypeId { get; set; }

    public ElementId? HeaderTextTypeId { get; set; }

    public ElementId? BodyTextTypeId { get; set; }

    public bool HasChanges =>
        ShowTitle.HasValue || ShowHeaders.HasValue || ShowGridLines.HasValue
        || StripedRows.HasValue || StripedRowsOnSheets.HasValue
        || TitleTextTypeId != null || HeaderTextTypeId != null || BodyTextTypeId != null;
}

public sealed class ScheduleBulkEditRequest
{
    public IReadOnlyList<ViewSchedule> Schedules { get; init; } = [];

    public IReadOnlyList<ScheduleFilterRule> Rules { get; init; } = [];

    /// <summary>Remove all existing filters before applying the rules.</summary>
    public bool ClearExistingFilters { get; init; }

    /// <summary>A rule field missing from a schedule is added to it as a hidden field.</summary>
    public bool AddMissingFieldsHidden { get; init; } = true;

    public ScheduleAppearanceOptions Appearance { get; init; } = new();
}

public sealed class ScheduleBulkEditResult
{
    public int ChangedSchedules { get; set; }

    public int FilterOperations { get; set; }

    public int AddedHiddenFields { get; set; }

    public List<string> Messages { get; } = [];
}

public sealed class ScheduleListItem
{
    public ScheduleListItem(ViewSchedule schedule, string info)
    {
        Schedule = schedule;
        Name = schedule.IsTemplate ? $"{schedule.Name}  (szablon)" : schedule.Name;
        Info = info;
    }

    public ViewSchedule Schedule { get; }

    public string Name { get; }

    public string Info { get; }

    public bool IsChecked { get; set; }
}

public sealed class TextTypeOption
{
    public TextTypeOption(ElementId? id, string name)
    {
        Id = id;
        Name = name;
    }

    /// <summary>Null = no change.</summary>
    public ElementId? Id { get; }

    public string Name { get; }

    public override string ToString() => Name;
}
