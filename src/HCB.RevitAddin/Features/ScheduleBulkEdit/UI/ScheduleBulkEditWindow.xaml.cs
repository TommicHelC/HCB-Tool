using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Autodesk.Revit.DB;
using HCB.RevitAddin.Features.ScheduleBulkEdit.Models;

namespace HCB.RevitAddin.Features.ScheduleBulkEdit.UI;

public partial class ScheduleBulkEditWindow : Window
{
    private const string NoChange = "(bez zmian)";

    private readonly ScheduleBulkEditService _service;
    private readonly IReadOnlyList<ScheduleListItem> _items;
    private readonly Dictionary<string, ScheduleFieldOption> _fieldCache = [];
    private readonly ObservableCollection<ScheduleFilterRule> _rules = [];
    private readonly IReadOnlyList<TextTypeOption> _textTypes;

    public ScheduleBulkEditWindow(
        ScheduleBulkEditService service,
        IReadOnlyList<ScheduleListItem> items,
        IReadOnlyList<TextTypeOption> textTypes)
    {
        InitializeComponent();

        _service = service;
        _items = items;
        _textTypes = textTypes;

        ShowTemplatesCheckBox.IsChecked = _items.Any(item => item.IsChecked && item.Schedule.IsTemplate);
        RulesListBox.ItemsSource = _rules;
        FilterTypeComboBox.ItemsSource = ScheduleFilterTypeOption.All;
        FilterTypeComboBox.SelectedIndex = 0;
        ActionComboBox.SelectedIndex = 0;

        foreach (ComboBox combo in new[] { ShowTitleComboBox, ShowHeadersComboBox, GridLinesComboBox, StripedRowsComboBox, StripedOnSheetsComboBox })
        {
            combo.ItemsSource = new[] { NoChange, "Tak", "Nie" };
            combo.SelectedIndex = 0;
        }

        List<TextTypeOption> textOptions = [new TextTypeOption(null, NoChange), .. _textTypes];
        foreach (ComboBox combo in new[] { TitleTextComboBox, HeaderTextComboBox, BodyTextComboBox })
        {
            combo.ItemsSource = textOptions;
            combo.SelectedIndex = 0;
        }

        RefreshScheduleList();
        ScheduleListBox.SelectedItem = _items.FirstOrDefault(item => item.IsChecked);
        if (ScheduleListBox.SelectedItem != null)
        {
            ScheduleListBox.ScrollIntoView(ScheduleListBox.SelectedItem);
        }

        RefreshFields();
        UpdateStatus();
    }

    public ScheduleBulkEditRequest? Request { get; private set; }

    private IReadOnlyList<ViewSchedule> CheckedSchedules =>
        _items.Where(item => item.IsChecked).Select(item => item.Schedule).ToList();

    private ViewSchedule? HighlightedSchedule => (ScheduleListBox.SelectedItem as ScheduleListItem)?.Schedule;

    // ---- Schedules ----

    private void RefreshScheduleList()
    {
        string search = SearchTextBox.Text.Trim();
        bool templates = ShowTemplatesCheckBox.IsChecked == true;
        ScheduleListBox.ItemsSource = _items
            .Where(item => templates || !item.Schedule.IsTemplate || item.IsChecked)
            .Where(item => search.Length == 0 || item.Name.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0)
            .ToList();
    }

    private void SearchTextBox_OnTextChanged(object sender, TextChangedEventArgs e) => RefreshScheduleList();

    private void ShowTemplatesCheckBox_OnClick(object sender, RoutedEventArgs e) => RefreshScheduleList();

    private void SelectAllButton_OnClick(object sender, RoutedEventArgs e)
    {
        foreach (ScheduleListItem item in ScheduleListBox.Items.Cast<ScheduleListItem>())
        {
            item.IsChecked = true;
        }

        ScheduleListBox.Items.Refresh();
        OnCheckedSchedulesChanged();
    }

    private void SelectNoneButton_OnClick(object sender, RoutedEventArgs e)
    {
        foreach (ScheduleListItem item in _items)
        {
            item.IsChecked = false;
        }

        ScheduleListBox.Items.Refresh();
        OnCheckedSchedulesChanged();
    }

    private void ScheduleCheckBox_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ScheduleListItem item })
        {
            ScheduleListBox.SelectedItem = item;
        }

        OnCheckedSchedulesChanged();
    }

    private void OnCheckedSchedulesChanged()
    {
        RefreshFields();
        UpdateStatus();
    }

    private void ScheduleListBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ViewSchedule? schedule = HighlightedSchedule;
        if (schedule == null)
        {
            CurrentScheduleNameText.Text = "Obecne filtry";
            CurrentFiltersText.Text = "Podświetl zestawienie, aby zobaczyć jego filtry.";
            return;
        }

        CurrentScheduleNameText.Text = $"Obecne filtry: {schedule.Name}";
        IReadOnlyList<string> filters = _service.DescribeFilters(schedule);
        string template = schedule.ViewTemplateId != ElementId.InvalidElementId
            ? $"\nSzablon widoku: {schedule.Document.GetElement(schedule.ViewTemplateId)?.Name}."
            : string.Empty;
        CurrentFiltersText.Text = (filters.Count == 0
            ? "Brak filtrów."
            : string.Join("\n", filters.Select((line, index) => $"{index + 1}. {line}"))) + template;
    }

    // ---- Fields and rules ----

    private void RefreshFields()
    {
        object? selectedKey = (FieldComboBox.SelectedItem as ScheduleFieldOption)?.Key;
        IReadOnlyList<ViewSchedule> schedules = CheckedSchedules;
        if (schedules.Count == 0)
        {
            FieldComboBox.ItemsSource = null;
            return;
        }

        IReadOnlyList<ScheduleFieldOption> fields = _service.GetFieldOptions(schedules, ShowAllFieldsCheckBox.IsChecked == true, _fieldCache);
        FieldComboBox.ItemsSource = fields;
        FieldComboBox.SelectedItem = fields.FirstOrDefault(field => Equals(field.Key, selectedKey));
        RulesListBox.Items.Refresh();
    }

    private void ShowAllFieldsCheckBox_OnClick(object sender, RoutedEventArgs e) => RefreshFields();

    private void ActionComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateEditorState();

    private void FilterTypeComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateEditorState();

    private void FieldComboBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        string text = ValueComboBox.Text;
        if (FieldComboBox.SelectedItem is ScheduleFieldOption field)
        {
            _service.SampleValues(field, CheckedSchedules);
            ValueComboBox.ItemsSource = field.Suggestions.ToList();
        }
        else
        {
            ValueComboBox.ItemsSource = null;
        }

        ValueComboBox.Text = text;
        UpdateEditorState();
    }

    private ScheduleFilterAction SelectedAction =>
        Enum.TryParse((ActionComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out ScheduleFilterAction action)
            ? action
            : ScheduleFilterAction.Set;

    private void UpdateEditorState()
    {
        if (FilterTypeComboBox == null || ValueComboBox == null || ValueHintText == null)
        {
            return; // Called while InitializeComponent is still building the tree.
        }

        bool remove = SelectedAction == ScheduleFilterAction.Remove;
        var type = FilterTypeComboBox.SelectedItem as ScheduleFilterTypeOption;
        ValueComboBox.IsEnabled = type?.NeedsValue == true;

        var field = FieldComboBox.SelectedItem as ScheduleFieldOption;
        ValueHintText.Text = remove
            ? "Pusta wartość: usuwa każdy filtr tego pola. Z wartością: tylko filtr o tym warunku i wartości."
            : type?.NeedsValue != true
                ? "Ten warunek nie potrzebuje wartości."
                : field?.Storage == StorageType.ElementId && type?.IsSubstring != true
                    ? "Pole wskazuje element (np. poziom, typ): wybierz wartość z listy."
                    : "Liczby w jednostkach projektu (można dopisać jednostkę). Tak/Nie dla pól Tak/Nie.";
    }

    private ScheduleFilterRule? BuildRuleFromEditor()
    {
        if (FieldComboBox.SelectedItem is not ScheduleFieldOption field)
        {
            FooterBar.StatusText = "Wybierz pole.";
            return null;
        }

        var type = FilterTypeComboBox.SelectedItem as ScheduleFilterTypeOption ?? ScheduleFilterTypeOption.All[0];
        string value = ValueComboBox.Text?.Trim() ?? string.Empty;
        ScheduleFilterAction action = SelectedAction;
        if (action != ScheduleFilterAction.Remove && type.NeedsValue && value.Length == 0 && field.Storage != StorageType.String)
        {
            FooterBar.StatusText = "Podaj wartość filtru.";
            return null;
        }

        return new ScheduleFilterRule(action, field, type, value);
    }

    private void AddRuleButton_OnClick(object sender, RoutedEventArgs e)
    {
        ScheduleFilterRule? rule = BuildRuleFromEditor();
        if (rule == null)
        {
            return;
        }

        _rules.Add(rule);
        RulesListBox.SelectedItem = rule;
        UpdateStatus();
    }

    private void UpdateRuleButton_OnClick(object sender, RoutedEventArgs e)
    {
        int index = RulesListBox.SelectedIndex;
        ScheduleFilterRule? rule = index >= 0 ? BuildRuleFromEditor() : null;
        if (rule == null)
        {
            return;
        }

        _rules[index] = rule;
        RulesListBox.SelectedIndex = index;
        UpdateStatus();
    }

    private void RulesListBox_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateRuleButton.IsEnabled = RulesListBox.SelectedItem != null;
        if (RulesListBox.SelectedItem is not ScheduleFilterRule rule)
        {
            return;
        }

        ActionComboBox.SelectedItem = ActionComboBox.Items.Cast<ComboBoxItem>().First(item => item.Tag?.ToString() == rule.Action.ToString());
        if (FieldComboBox.ItemsSource is IEnumerable<ScheduleFieldOption> fields && !fields.Contains(rule.Field))
        {
            FieldComboBox.ItemsSource = fields.Append(rule.Field).ToList();
        }

        FieldComboBox.SelectedItem = rule.Field;
        FilterTypeComboBox.SelectedItem = rule.FilterType;
        ValueComboBox.Text = rule.ValueText;
    }

    private void MoveUpButton_OnClick(object sender, RoutedEventArgs e) => MoveRule(-1);

    private void MoveDownButton_OnClick(object sender, RoutedEventArgs e) => MoveRule(1);

    private void MoveRule(int offset)
    {
        int index = RulesListBox.SelectedIndex;
        int target = index + offset;
        if (index < 0 || target < 0 || target >= _rules.Count)
        {
            return;
        }

        _rules.Move(index, target);
        RulesListBox.SelectedIndex = target;
    }

    private void RemoveRuleButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (RulesListBox.SelectedItem is ScheduleFilterRule rule)
        {
            _rules.Remove(rule);
            UpdateStatus();
        }
    }

    private void ClearRulesButton_OnClick(object sender, RoutedEventArgs e)
    {
        _rules.Clear();
        UpdateStatus();
    }

    private void LoadFiltersButton_OnClick(object sender, RoutedEventArgs e)
    {
        ViewSchedule? schedule = HighlightedSchedule;
        if (schedule == null)
        {
            FooterBar.StatusText = "Podświetl zestawienie na liście po lewej.";
            return;
        }

        _rules.Clear();
        foreach (ScheduleFilterRule rule in _service.ReadFilters(schedule, _fieldCache))
        {
            _rules.Add(rule);
        }

        RefreshFields();
        FooterBar.StatusText = _rules.Count == 0
            ? $"\"{schedule.Name}\" nie ma filtrów."
            : $"Wczytano {_rules.Count} filtr(y) z \"{schedule.Name}\". Zaznacz \"Najpierw usuń wszystkie istniejące filtry\", aby skopiować je 1:1.";
    }

    // ---- Appearance ----

    private void LoadAppearanceButton_OnClick(object sender, RoutedEventArgs e)
    {
        ViewSchedule? schedule = HighlightedSchedule;
        if (schedule == null)
        {
            FooterBar.StatusText = "Podświetl zestawienie na liście po lewej.";
            return;
        }

        ScheduleAppearanceOptions appearance = _service.ReadAppearance(schedule);
        SetYesNo(ShowTitleComboBox, appearance.ShowTitle);
        SetYesNo(ShowHeadersComboBox, appearance.ShowHeaders);
        SetYesNo(GridLinesComboBox, appearance.ShowGridLines);
        SetYesNo(StripedRowsComboBox, appearance.StripedRows);
        SetYesNo(StripedOnSheetsComboBox, appearance.StripedRowsOnSheets);
        SetTextType(TitleTextComboBox, appearance.TitleTextTypeId);
        SetTextType(HeaderTextComboBox, appearance.HeaderTextTypeId);
        SetTextType(BodyTextComboBox, appearance.BodyTextTypeId);
        FooterBar.StatusText = $"Wczytano wygląd z \"{schedule.Name}\".";
    }

    private static void SetYesNo(ComboBox combo, bool? value)
    {
        combo.SelectedIndex = value == null ? 0 : value.Value ? 1 : 2;
    }

    private static bool? GetYesNo(ComboBox combo)
    {
        return combo.SelectedIndex switch
        {
            1 => true,
            2 => false,
            _ => null
        };
    }

    private static void SetTextType(ComboBox combo, ElementId? id)
    {
        combo.SelectedItem = combo.Items.Cast<TextTypeOption>().FirstOrDefault(option => option.Id != null && option.Id == id)
                             ?? combo.Items[0];
    }

    private ScheduleAppearanceOptions ReadAppearanceFromUi()
    {
        return new ScheduleAppearanceOptions
        {
            ShowTitle = GetYesNo(ShowTitleComboBox),
            ShowHeaders = GetYesNo(ShowHeadersComboBox),
            ShowGridLines = GetYesNo(GridLinesComboBox),
            StripedRows = GetYesNo(StripedRowsComboBox),
            StripedRowsOnSheets = GetYesNo(StripedOnSheetsComboBox),
            TitleTextTypeId = (TitleTextComboBox.SelectedItem as TextTypeOption)?.Id,
            HeaderTextTypeId = (HeaderTextComboBox.SelectedItem as TextTypeOption)?.Id,
            BodyTextTypeId = (BodyTextComboBox.SelectedItem as TextTypeOption)?.Id
        };
    }

    // ---- Footer ----

    private void UpdateStatus()
    {
        int count = _items.Count(item => item.IsChecked);
        FooterBar.StatusText = count == 0
            ? "Zaznacz zestawienia do edycji."
            : $"Zaznaczone zestawienia: {count}. Reguły filtrów: {_rules.Count}.";
    }

    private void ApplyButton_OnClick(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<ViewSchedule> schedules = CheckedSchedules;
        if (schedules.Count == 0)
        {
            FooterBar.StatusText = "Zaznacz co najmniej jedno zestawienie.";
            return;
        }

        ScheduleAppearanceOptions appearance = ReadAppearanceFromUi();
        bool clear = ClearFiltersCheckBox.IsChecked == true;
        if (_rules.Count == 0 && !clear && !appearance.HasChanges)
        {
            FooterBar.StatusText = "Brak zmian: dodaj regułę filtru albo ustaw coś w sekcji Wygląd.";
            return;
        }

        Request = new ScheduleBulkEditRequest
        {
            Schedules = schedules,
            Rules = _rules.ToList(),
            ClearExistingFilters = clear,
            AddMissingFieldsHidden = AddHiddenFieldsCheckBox.IsChecked == true,
            Appearance = appearance
        };
        DialogResult = true;
        Close();
    }

    private void CancelButton_OnClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
