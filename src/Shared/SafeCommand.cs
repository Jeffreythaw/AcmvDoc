using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace AcmvDoc.Commands;

/// <summary>Base for every command: an unexpected error ends in a readable message instead of Revit's raw failure box.</summary>
public abstract class SafeCommand : IExternalCommand
{
    protected abstract string Title { get; }

    protected abstract Result Run(ExternalCommandData commandData, ref string message, ElementSet elements);

    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            return Run(commandData, ref message, elements);
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            return Result.Cancelled;
        }
        catch (Exception ex)
        {
            var hint = ex is IOException or UnauthorizedAccessException
                ? "\n\nIf the file is open in another program, close it. Otherwise save the model in a folder you can write to, such as Documents, and try again."
                : "\n\nThe command stopped and its unfinished changes were undone.";
            var dialog = new Autodesk.Revit.UI.TaskDialog(Title)
            {
                MainInstruction = "This command could not finish",
                MainContent = ex.Message + hint,
                ExpandedContent = ex.ToString(),
                CommonButtons = TaskDialogCommonButtons.Close
            };
            dialog.Show();
            return Result.Failed;
        }
    }
}
