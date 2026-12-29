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
        CommandLog.Write($"{Title}: started, Revit {commandData.Application.Application.VersionNumber}, add-in {GetType().Assembly.GetName().Version}");
        try
        {
            var result = Run(commandData, ref message, elements);
            CommandLog.Write($"{Title}: {result}. {message}".TrimEnd());

            // Revit shows the message only for a failure; a stop with a reason must be visible too.
            if (result == Result.Cancelled && !string.IsNullOrWhiteSpace(message))
                Autodesk.Revit.UI.TaskDialog.Show(Title, message);
            return result;
        }
        catch (Autodesk.Revit.Exceptions.OperationCanceledException)
        {
            return Result.Cancelled;
        }
        catch (Exception ex)
        {
            CommandLog.Write($"{Title}: stopped by an error. {ex}");
            var hint = ex is IOException or UnauthorizedAccessException
                ? "\n\nIf the file is open in another program, close it. Otherwise save the model in a folder you can write to, such as Documents, and try again."
                : "\n\nThe command stopped and its unfinished changes were undone.";
            var dialog = new Autodesk.Revit.UI.TaskDialog(Title)
            {
                MainInstruction = "This command could not finish",
                MainContent = $"{ex.Message}{hint}\n\nDetails are saved in:\n{CommandLog.FilePath}",
                ExpandedContent = ex.ToString(),
                CommonButtons = TaskDialogCommonButtons.Close
            };
            dialog.Show();
            return Result.Failed;
        }
    }
}
