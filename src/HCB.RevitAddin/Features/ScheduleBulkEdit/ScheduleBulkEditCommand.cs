using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using HCB.RevitAddin.Features.ScheduleBulkEdit.Models;
using HCB.RevitAddin.Features.ScheduleBulkEdit.UI;

namespace HCB.RevitAddin.Features.ScheduleBulkEdit;

[Transaction(TransactionMode.Manual)]
public sealed class ScheduleBulkEditCommand : IExternalCommand
{
    private const string Title = "Zbiorcza edycja zestawień";

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        UIDocument? uiDocument = commandData.Application.ActiveUIDocument;
        if (uiDocument?.Document == null || uiDocument.Document.IsFamilyDocument)
        {
            TaskDialog.Show(Title, "Otwórz projekt z zestawieniami.");
            return Result.Cancelled;
        }

        Document document = uiDocument.Document;
        var service = new ScheduleBulkEditService(document);
        IReadOnlyList<ViewSchedule> schedules = service.GetEditableSchedules();
        if (schedules.Count == 0)
        {
            TaskDialog.Show(Title, "W modelu nie ma zestawień.");
            return Result.Cancelled;
        }

        HashSet<long> preselected = GetPreselectedScheduleIds(uiDocument);
        List<ScheduleListItem> items = schedules
            .Select(schedule => new ScheduleListItem(schedule, Describe(document, schedule))
            {
                IsChecked = preselected.Contains(schedule.Id.Value)
            })
            .ToList();

        var window = new ScheduleBulkEditWindow(service, items, service.GetTextTypes());
        if (window.ShowDialog() != true || window.Request == null)
        {
            return Result.Cancelled;
        }

        ScheduleBulkEditResult result = service.Apply(window.Request);

        string summary =
            $"Zmienione zestawienia: {result.ChangedSchedules} z {window.Request.Schedules.Count}\n" +
            $"Operacje na filtrach: {result.FilterOperations}\n" +
            $"Dodane ukryte pola: {result.AddedHiddenFields}";
        if (result.Messages.Count > 0)
        {
            summary += "\n\nUwagi:\n" + string.Join("\n", result.Messages.Take(25));
            if (result.Messages.Count > 25)
            {
                summary += $"\n... i {result.Messages.Count - 25} więcej.";
            }
        }

        TaskDialog.Show(Title, summary);
        return Result.Succeeded;
    }

    /// <summary>Schedules selected in the Project Browser or placed on a sheet; otherwise the active schedule.</summary>
    private static HashSet<long> GetPreselectedScheduleIds(UIDocument uiDocument)
    {
        Document document = uiDocument.Document;
        var ids = new HashSet<long>();
        foreach (ElementId id in uiDocument.Selection.GetElementIds())
        {
            switch (document.GetElement(id))
            {
                case ViewSchedule schedule:
                    ids.Add(schedule.Id.Value);
                    break;
                case ScheduleSheetInstance instance:
                    ids.Add(instance.ScheduleId.Value);
                    break;
            }
        }

        if (ids.Count == 0 && document.ActiveView is ViewSchedule active)
        {
            ids.Add(active.Id.Value);
        }

        return ids;
    }

    private static string Describe(Document document, ViewSchedule schedule)
    {
        ScheduleDefinition definition = schedule.Definition;
        string template = schedule.ViewTemplateId != ElementId.InvalidElementId
            ? $", szablon: {document.GetElement(schedule.ViewTemplateId)?.Name}"
            : string.Empty;
        return $"Pola: {definition.GetFieldCount()}, filtry: {definition.GetFilterCount()}{template}";
    }
}
