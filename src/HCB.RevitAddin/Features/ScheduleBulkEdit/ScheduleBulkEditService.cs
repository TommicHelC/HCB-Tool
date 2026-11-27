using System;
using Autodesk.Revit.DB;
using HCB.RevitAddin.Features.ScheduleBulkEdit.Models;

namespace HCB.RevitAddin.Features.ScheduleBulkEdit;

public sealed class ScheduleBulkEditService
{
    private const int SampleElementLimit = 3000;
    private const int SuggestionLimit = 300;

    private readonly Document _document;

    public ScheduleBulkEditService(Document document)
    {
        _document = document;
    }

    /// <summary>Schedules and schedule templates whose filters and appearance can be edited.</summary>
    public IReadOnlyList<ViewSchedule> GetEditableSchedules()
    {
        return new FilteredElementCollector(_document)
            .OfClass(typeof(ViewSchedule))
            .Cast<ViewSchedule>()
            .Where(schedule => !schedule.IsTitleblockRevisionSchedule && !schedule.IsInternalKeynoteSchedule)
            .Where(schedule => schedule.Definition != null)
            .OrderBy(schedule => schedule.IsTemplate)
            .ThenBy(schedule => schedule.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<TextTypeOption> GetTextTypes()
    {
        return new FilteredElementCollector(_document)
            .OfClass(typeof(TextNoteType))
            .Cast<TextNoteType>()
            .OrderBy(type => type.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(type => new TextTypeOption(type.Id, type.Name))
            .ToList();
    }

    public static string GetFieldKey(ScheduleFieldType fieldType, ElementId parameterId, string name)
    {
        return parameterId != ElementId.InvalidElementId
            ? $"{(int)fieldType}|{parameterId.Value}"
            : $"{(int)fieldType}|name:{name}";
    }

    public static string GetFieldKey(ScheduleField field) => GetFieldKey(field.FieldType, field.ParameterId, field.GetName());

    public string GetFieldKey(SchedulableField field) => GetFieldKey(field.FieldType, field.ParameterId, field.GetName(_document));

    /// <summary>
    /// Fields of the selected schedules, merged by key into <paramref name="cache"/>.
    /// With <paramref name="includeSchedulable"/> also fields the schedules could add.
    /// </summary>
    public IReadOnlyList<ScheduleFieldOption> GetFieldOptions(
        IReadOnlyList<ViewSchedule> schedules,
        bool includeSchedulable,
        IDictionary<string, ScheduleFieldOption> cache)
    {
        foreach (ScheduleFieldOption option in cache.Values)
        {
            option.PresentCount = 0;
            option.AvailableCount = 0;
            option.SelectedCount = schedules.Count;
        }

        var seen = new HashSet<string>();
        foreach (ViewSchedule schedule in schedules)
        {
            ScheduleDefinition definition = schedule.Definition;
            var inSchedule = new HashSet<string>();
            for (int index = 0; index < definition.GetFieldCount(); index++)
            {
                ScheduleField field = definition.GetField(index);
                string key = GetFieldKey(field);
                if (!inSchedule.Add(key))
                {
                    continue;
                }

                ScheduleFieldOption option = GetOrAdd(cache, key, field.GetName(), field.FieldType, field.ParameterId, schedules.Count);
                option.PresentCount++;
                seen.Add(key);
            }

            if (!includeSchedulable)
            {
                continue;
            }

            foreach (SchedulableField schedulable in definition.GetSchedulableFields())
            {
                string key = GetFieldKey(schedulable);
                if (!inSchedule.Add(key))
                {
                    continue;
                }

                ScheduleFieldOption option = GetOrAdd(cache, key, schedulable.GetName(_document), schedulable.FieldType, schedulable.ParameterId, schedules.Count);
                option.AvailableCount++;
                seen.Add(key);
            }
        }

        return seen
            .Select(key => cache[key])
            .OrderByDescending(option => option.PresentCount > 0)
            .ThenBy(option => option.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(option => option.FieldType)
            .ToList();
    }

    private static ScheduleFieldOption GetOrAdd(
        IDictionary<string, ScheduleFieldOption> cache,
        string key,
        string name,
        ScheduleFieldType fieldType,
        ElementId parameterId,
        int selectedCount)
    {
        if (!cache.TryGetValue(key, out ScheduleFieldOption? option))
        {
            option = new ScheduleFieldOption(key, name, fieldType, parameterId);
            cache[key] = option;
        }

        option.SelectedCount = selectedCount;
        return option;
    }

    /// <summary>
    /// Reads the parameter storage and the values the field has in the schedules (suggestions,
    /// element-id lookup). Looks the parameter up directly; never iterates element.Parameters.
    /// </summary>
    public void SampleValues(ScheduleFieldOption option, IReadOnlyList<ViewSchedule> schedules)
    {
        if (option.IsSampled)
        {
            return;
        }

        option.IsSampled = true;
        if (option.ParameterId == ElementId.InvalidElementId)
        {
            return;
        }

        var values = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        int visited = 0;
        var visitedTypes = new HashSet<ElementId>();
        foreach (ViewSchedule schedule in schedules.Where(schedule => !schedule.IsTemplate))
        {
            IEnumerable<Element> elements;
            try
            {
                elements = new FilteredElementCollector(_document, schedule.Id).WhereElementIsNotElementType().ToElements();
            }
            catch (Exception)
            {
                continue; // Schedule kinds the collector does not support (e.g. some key schedules).
            }

            foreach (Element element in elements)
            {
                if (++visited > SampleElementLimit || values.Count >= SuggestionLimit)
                {
                    break;
                }

                Element? owner = option.FieldType == ScheduleFieldType.ElementType
                    ? _document.GetElement(element.GetTypeId())
                    : element;
                if (owner == null || (option.FieldType == ScheduleFieldType.ElementType && !visitedTypes.Add(owner.Id)))
                {
                    continue;
                }

                Parameter? parameter = FindParameter(owner, option.ParameterId);
                if (parameter == null)
                {
                    continue;
                }

                option.Storage ??= parameter.StorageType;
                if (!parameter.HasValue)
                {
                    continue;
                }

                string? text = parameter.StorageType switch
                {
                    StorageType.String => parameter.AsString(),
                    StorageType.ElementId => ElementIdText(parameter),
                    _ => parameter.AsValueString()
                };
                if (string.IsNullOrWhiteSpace(text))
                {
                    continue;
                }

                values.Add(text!);
                if (parameter.StorageType == StorageType.ElementId && !option.ElementIdsByText.ContainsKey(text!))
                {
                    option.ElementIdsByText[text!] = parameter.AsElementId();
                }
            }
        }

        option.Suggestions.Clear();
        option.Suggestions.AddRange(values.OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase));
    }

    private Parameter? FindParameter(Element element, ElementId parameterId)
    {
        if (parameterId.Value < 0)
        {
            return Enum.IsDefined(typeof(BuiltInParameter), (int)parameterId.Value)
                ? element.get_Parameter((BuiltInParameter)(int)parameterId.Value)
                : null;
        }

        return _document.GetElement(parameterId) switch
        {
            SharedParameterElement shared => element.get_Parameter(shared.GuidValue),
            ParameterElement project => element.get_Parameter(project.GetDefinition()),
            _ => null
        };
    }

    private string? ElementIdText(Parameter parameter)
    {
        string? text = parameter.AsValueString();
        if (!string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        return _document.GetElement(parameter.AsElementId())?.Name;
    }

    /// <summary>Current filters of a schedule as rules (action Set), e.g. to copy them to other schedules.</summary>
    public IReadOnlyList<ScheduleFilterRule> ReadFilters(ViewSchedule schedule, IDictionary<string, ScheduleFieldOption> cache)
    {
        ScheduleDefinition definition = schedule.Definition;
        var rules = new List<ScheduleFilterRule>();
        foreach (ScheduleFilter filter in definition.GetFilters())
        {
            ScheduleField field = definition.GetField(filter.FieldId);
            string key = GetFieldKey(field);
            ScheduleFieldOption option = GetOrAdd(cache, key, field.GetName(), field.FieldType, field.ParameterId, 0);
            string value = FormatFilterValue(filter, field, option);
            rules.Add(new ScheduleFilterRule(
                rules.Any(rule => rule.Field.Key == key && rule.FilterType.Type == filter.FilterType)
                    ? ScheduleFilterAction.Add
                    : ScheduleFilterAction.Set,
                option,
                ScheduleFilterTypeOption.Get(filter.FilterType),
                value));
        }

        return rules;
    }

    public IReadOnlyList<string> DescribeFilters(ViewSchedule schedule)
    {
        ScheduleDefinition definition = schedule.Definition;
        var lines = new List<string>();
        foreach (ScheduleFilter filter in definition.GetFilters())
        {
            ScheduleField field = definition.GetField(filter.FieldId);
            ScheduleFilterTypeOption type = ScheduleFilterTypeOption.Get(filter.FilterType);
            string value = type.NeedsValue ? $" \"{FormatFilterValue(filter, field, null)}\"" : string.Empty;
            string hidden = field.IsHidden ? " (ukryte)" : string.Empty;
            lines.Add($"{field.GetName()}{hidden} {type.Label}{value}");
        }

        return lines;
    }

    private string FormatFilterValue(ScheduleFilter filter, ScheduleField field, ScheduleFieldOption? option)
    {
        if (filter.IsNullValue)
        {
            return string.Empty;
        }

        if (filter.IsStringValue)
        {
            return filter.GetStringValue();
        }

        ForgeTypeId spec = SafeSpec(field);
        if (filter.IsIntegerValue)
        {
            int value = filter.GetIntegerValue();
            return spec == SpecTypeId.Boolean.YesNo ? (value != 0 ? "Tak" : "Nie") : value.ToString(CultureInfo.CurrentCulture);
        }

        if (filter.IsDoubleValue)
        {
            double value = filter.GetDoubleValue();
            return IsMeasurable(spec)
                ? UnitFormatUtils.Format(_document.GetUnits(), spec, value, false)
                : value.ToString(CultureInfo.CurrentCulture);
        }

        if (filter.IsElementIdValue)
        {
            ElementId id = filter.GetElementIdValue();
            string text = _document.GetElement(id)?.Name ?? id.Value.ToString(CultureInfo.InvariantCulture);
            if (option != null)
            {
                option.Storage ??= StorageType.ElementId;
                option.ElementIdsByText[text] = id;
            }

            return text;
        }

        return string.Empty;
    }

    public ScheduleAppearanceOptions ReadAppearance(ViewSchedule schedule)
    {
        ScheduleDefinition definition = schedule.Definition;
        return new ScheduleAppearanceOptions
        {
            ShowTitle = definition.ShowTitle,
            ShowHeaders = definition.ShowHeaders,
            ShowGridLines = definition.ShowGridLines,
            StripedRows = schedule.HasStripedRows,
            StripedRowsOnSheets = schedule.UseStripedRowsOnSheets,
            TitleTextTypeId = schedule.TitleTextTypeId,
            HeaderTextTypeId = schedule.HeaderTextTypeId,
            BodyTextTypeId = schedule.BodyTextTypeId
        };
    }

    public ScheduleBulkEditResult Apply(ScheduleBulkEditRequest request)
    {
        var result = new ScheduleBulkEditResult();
        bool editFilters = request.ClearExistingFilters || request.Rules.Count > 0;

        using var transaction = new Transaction(_document, "Schedule Bulk Edit");
        transaction.Start();

        foreach (ViewSchedule schedule in request.Schedules)
        {
            var messages = new List<string>();
            int operations = 0;
            int addedFields = 0;
            bool changed = false;

            using var sub = new SubTransaction(_document);
            sub.Start();
            try
            {
                if (IsOwnedByOther(schedule))
                {
                    result.Messages.Add($"{schedule.Name}: pominięto, zestawienie zajęte przez innego użytkownika.");
                    sub.RollBack();
                    continue;
                }

                if (editFilters)
                {
                    string? blocked = ControlledByTemplate(schedule, BuiltInParameter.SCHEDULE_FILTER_PARAM);
                    if (blocked != null)
                    {
                        messages.Add($"filtry pominięte, sterowane szablonem \"{blocked}\"");
                    }
                    else if (!schedule.Definition.CanFilter())
                    {
                        messages.Add("filtry pominięte, ten rodzaj zestawienia nie ma filtrów");
                    }
                    else
                    {
                        changed |= ApplyFilters(schedule, request, messages, ref operations, ref addedFields);
                    }
                }

                if (request.Appearance.HasChanges)
                {
                    string? blocked = ControlledByTemplate(schedule, BuiltInParameter.SCHEDULE_SHEET_APPEARANCE_PARAM);
                    if (blocked != null)
                    {
                        messages.Add($"wygląd pominięty, sterowany szablonem \"{blocked}\"");
                    }
                    else
                    {
                        changed |= ApplyAppearance(schedule, request.Appearance, messages);
                    }
                }

                sub.Commit();
            }
            catch (Exception exception)
            {
                sub.RollBack();
                result.Messages.Add($"{schedule.Name}: błąd, zestawienie bez zmian. {exception.Message}");
                continue;
            }

            if (changed)
            {
                result.ChangedSchedules++;
            }

            result.FilterOperations += operations;
            result.AddedHiddenFields += addedFields;
            if (messages.Count > 0)
            {
                result.Messages.Add($"{schedule.Name}: {string.Join("; ", messages)}.");
            }
        }

        if (result.ChangedSchedules > 0)
        {
            transaction.Commit();
        }
        else
        {
            transaction.RollBack();
        }

        return result;
    }

    private bool ApplyFilters(
        ViewSchedule schedule,
        ScheduleBulkEditRequest request,
        List<string> messages,
        ref int operations,
        ref int addedFields)
    {
        ScheduleDefinition definition = schedule.Definition;
        List<ScheduleFilter> filters = request.ClearExistingFilters ? [] : definition.GetFilters().ToList();
        bool fieldsLocked = ControlledByTemplate(schedule, BuiltInParameter.SCHEDULE_FIELDS_PARAM) != null;
        int changes = 0;

        foreach (ScheduleFilterRule rule in request.Rules)
        {
            ScheduleFieldId? fieldId = FindField(definition, rule.Field.Key);
            if (rule.Action == ScheduleFilterAction.Remove)
            {
                if (fieldId != null)
                {
                    changes += RemoveFilters(definition, filters, fieldId, rule, messages);
                }

                continue;
            }

            bool added = false;
            if (fieldId == null)
            {
                if (!request.AddMissingFieldsHidden || fieldsLocked)
                {
                    messages.Add($"brak pola \"{rule.Field.Name}\"");
                    continue;
                }

                fieldId = AddHiddenField(definition, rule.Field.Key);
                if (fieldId == null)
                {
                    messages.Add($"pola \"{rule.Field.Name}\" nie można dodać do tego zestawienia");
                    continue;
                }

                added = true;
            }

            string? error = CheckFilterType(definition, fieldId, rule.FilterType);
            ScheduleFilter? filter = error == null ? CreateFilter(definition, fieldId, rule, out error) : null;
            if (filter == null)
            {
                messages.Add($"\"{rule.Field.Name} {rule.FilterType.Label}\": {error}");
                if (added)
                {
                    definition.RemoveField(fieldId); // Do not leave a hidden field behind when no filter uses it.
                }

                continue;
            }

            if (added)
            {
                addedFields++;
            }

            int id = fieldId.IntegerValue;
            int existing = rule.Action == ScheduleFilterAction.Set
                ? filters.FindIndex(item => item.FieldId.IntegerValue == id && item.FilterType == filter.FilterType)
                : -1;
            if (existing >= 0)
            {
                filters[existing] = filter;
            }
            else
            {
                filters.Add(filter);
            }

            changes++;
        }

        if (changes == 0 && !request.ClearExistingFilters)
        {
            return addedFields > 0;
        }

        try
        {
            definition.SetFilters(filters);
        }
        catch (Autodesk.Revit.Exceptions.ArgumentException exception)
        {
            // Revit 2025 allows at most 8 filters; the API message names the limit of the running version.
            throw new InvalidOperationException($"po zmianach byłoby {filters.Count} filtrów, więcej niż pozwala Revit ({exception.Message})", exception);
        }

        operations += changes;
        return true;
    }

    /// <summary>
    /// Without a value: removes every filter on the field. With a value: only filters with the same
    /// field, condition and value (e.g. one of several "Zone not equal ..." filters).
    /// </summary>
    private int RemoveFilters(ScheduleDefinition definition, List<ScheduleFilter> filters, ScheduleFieldId fieldId, ScheduleFilterRule rule, List<string> messages)
    {
        int id = fieldId.IntegerValue;
        bool matchValue = rule.FilterType.NeedsValue && rule.ValueText.Trim().Length > 0;
        if (!matchValue)
        {
            return filters.RemoveAll(filter => filter.FieldId.IntegerValue == id);
        }

        ScheduleFilter? pattern = CreateFilter(definition, fieldId, rule, out string? error);
        if (pattern == null)
        {
            messages.Add($"\"{rule.Field.Name}\": {error}");
            return 0;
        }

        return filters.RemoveAll(filter => filter.FieldId.IntegerValue == id
                                           && filter.FilterType == pattern.FilterType
                                           && SameValue(filter, pattern));
    }

    private static bool SameValue(ScheduleFilter left, ScheduleFilter right)
    {
        if (left.IsStringValue && right.IsStringValue)
        {
            return string.Equals(left.GetStringValue(), right.GetStringValue(), StringComparison.CurrentCultureIgnoreCase);
        }

        if (left.IsIntegerValue && right.IsIntegerValue)
        {
            return left.GetIntegerValue() == right.GetIntegerValue();
        }

        if (left.IsDoubleValue && right.IsDoubleValue)
        {
            return Math.Abs(left.GetDoubleValue() - right.GetDoubleValue()) < 1e-6;
        }

        if (left.IsElementIdValue && right.IsElementIdValue)
        {
            return left.GetElementIdValue() == right.GetElementIdValue();
        }

        return false;
    }

    private ScheduleFieldId? FindField(ScheduleDefinition definition, string key)
    {
        for (int index = 0; index < definition.GetFieldCount(); index++)
        {
            ScheduleField field = definition.GetField(index);
            if (GetFieldKey(field) == key)
            {
                return field.FieldId;
            }
        }

        return null;
    }

    private ScheduleFieldId? AddHiddenField(ScheduleDefinition definition, string key)
    {
        SchedulableField? schedulable = definition.GetSchedulableFields().FirstOrDefault(field => GetFieldKey(field) == key);
        if (schedulable == null)
        {
            return null;
        }

        ScheduleField added = definition.AddField(schedulable);
        added.IsHidden = true;
        return added.FieldId;
    }

    private static string? CheckFilterType(ScheduleDefinition definition, ScheduleFieldId fieldId, ScheduleFilterTypeOption type)
    {
        return type.Type switch
        {
            ScheduleFilterType.HasParameter => definition.CanFilterByParameterExistence(fieldId) ? null : "to pole nie obsługuje warunku \"ma parametr\"",
            ScheduleFilterType.HasValue or ScheduleFilterType.HasNoValue => definition.CanFilterByValuePresence(fieldId) ? null : "to pole nie obsługuje warunku obecności wartości",
            _ when type.IsSubstring => definition.CanFilterBySubstring(fieldId) ? null : "to pole nie obsługuje warunków tekstowych",
            _ => definition.CanFilterByValue(fieldId) ? null : "tego pola nie można filtrować po wartości"
        };
    }

    private ScheduleFilter? CreateFilter(ScheduleDefinition definition, ScheduleFieldId fieldId, ScheduleFilterRule rule, out string? error)
    {
        error = null;
        ScheduleFilterType type = rule.FilterType.Type;
        if (!rule.FilterType.NeedsValue)
        {
            return new ScheduleFilter(fieldId, type);
        }

        string text = rule.ValueText.Trim();
        if (rule.FilterType.IsSubstring)
        {
            return new ScheduleFilter(fieldId, type, text);
        }

        ScheduleField field = definition.GetField(fieldId);
        ForgeTypeId spec = SafeSpec(field);
        ScheduleFieldOption option = rule.Field;

        if (option.Storage == StorageType.ElementId)
        {
            if (option.ElementIdsByText.TryGetValue(text, out ElementId? id))
            {
                return new ScheduleFilter(fieldId, type, id);
            }

            error = $"nie znaleziono elementu \"{text}\" (wybierz wartość z listy podpowiedzi)";
            return null;
        }

        if (spec == SpecTypeId.Boolean.YesNo)
        {
            int? flag = ParseYesNo(text);
            if (flag == null)
            {
                error = $"\"{text}\" to nie Tak/Nie";
                return null;
            }

            return new ScheduleFilter(fieldId, type, flag.Value);
        }

        if (spec == SpecTypeId.Int.Integer || option.Storage == StorageType.Integer)
        {
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int number)
                || int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            {
                return new ScheduleFilter(fieldId, type, number);
            }

            error = $"\"{text}\" to nie liczba całkowita";
            return null;
        }

        if (IsMeasurable(spec) || option.Storage == StorageType.Double)
        {
            if (IsMeasurable(spec) && UnitFormatUtils.TryParse(_document.GetUnits(), spec, text, out double parsed))
            {
                return new ScheduleFilter(fieldId, type, parsed);
            }

            string normalized = text.Replace(',', '.');
            if (double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double plain))
            {
                double internalValue = IsMeasurable(spec)
                    ? UnitUtils.ConvertToInternalUnits(plain, _document.GetUnits().GetFormatOptions(spec).GetUnitTypeId())
                    : plain;
                return new ScheduleFilter(fieldId, type, internalValue);
            }

            error = $"\"{text}\" to nie liczba";
            return null;
        }

        return new ScheduleFilter(fieldId, type, text);
    }

    private static int? ParseYesNo(string text)
    {
        return text.Trim().ToLowerInvariant() switch
        {
            "tak" or "yes" or "1" or "true" or "prawda" => 1,
            "nie" or "no" or "0" or "false" or "fałsz" => 0,
            _ => null
        };
    }

    private bool ApplyAppearance(ViewSchedule schedule, ScheduleAppearanceOptions appearance, List<string> messages)
    {
        ScheduleDefinition definition = schedule.Definition;
        bool changed = false;

        if (appearance.ShowTitle is bool showTitle && definition.ShowTitle != showTitle)
        {
            definition.ShowTitle = showTitle;
            changed = true;
        }

        if (appearance.ShowHeaders is bool showHeaders && definition.ShowHeaders != showHeaders)
        {
            definition.ShowHeaders = showHeaders;
            changed = true;
        }

        if (appearance.ShowGridLines is bool showGrid && definition.ShowGridLines != showGrid)
        {
            definition.ShowGridLines = showGrid;
            changed = true;
        }

        if (appearance.StripedRows is bool striped && schedule.HasStripedRows != striped)
        {
            schedule.HasStripedRows = striped;
            changed = true;
        }

        if (appearance.StripedRowsOnSheets is bool onSheets && schedule.UseStripedRowsOnSheets != onSheets)
        {
            schedule.UseStripedRowsOnSheets = onSheets;
            changed = true;
        }

        changed |= SetTextType(schedule, appearance.TitleTextTypeId, schedule.TitleTextTypeId, id => schedule.TitleTextTypeId = id, "tytułu", messages);
        changed |= SetTextType(schedule, appearance.HeaderTextTypeId, schedule.HeaderTextTypeId, id => schedule.HeaderTextTypeId = id, "nagłówków", messages);
        changed |= SetTextType(schedule, appearance.BodyTextTypeId, schedule.BodyTextTypeId, id => schedule.BodyTextTypeId = id, "treści", messages);
        return changed;
    }

    private static bool SetTextType(ViewSchedule schedule, ElementId? wanted, ElementId current, Action<ElementId> set, string label, List<string> messages)
    {
        if (wanted == null || wanted == current)
        {
            return false;
        }

        if (!schedule.IsValidTextTypeId(wanted))
        {
            messages.Add($"typ tekstu {label} niedozwolony");
            return false;
        }

        set(wanted);
        return true;
    }

    /// <summary>Name of the view template that controls the parameter, or null when the schedule may change it.</summary>
    private string? ControlledByTemplate(ViewSchedule schedule, BuiltInParameter parameter)
    {
        if (schedule.IsTemplate || schedule.ViewTemplateId == ElementId.InvalidElementId)
        {
            return null;
        }

        if (_document.GetElement(schedule.ViewTemplateId) is not View template)
        {
            return null;
        }

        var parameterId = new ElementId(parameter);
        return template.GetNonControlledTemplateParameterIds().Contains(parameterId) ? null : template.Name;
    }

    private bool IsOwnedByOther(Element element)
    {
        return _document.IsWorkshared
            && WorksharingUtils.GetCheckoutStatus(_document, element.Id) == CheckoutStatus.OwnedByOtherUser;
    }

    private static ForgeTypeId SafeSpec(ScheduleField field)
    {
        try
        {
            return field.GetSpecTypeId();
        }
        catch (Exception)
        {
            return new ForgeTypeId();
        }
    }

    private static bool IsMeasurable(ForgeTypeId spec)
    {
        return !spec.Empty() && UnitUtils.IsMeasurableSpec(spec);
    }
}
