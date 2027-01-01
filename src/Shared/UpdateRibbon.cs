using System.Diagnostics;
using System.Reflection;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using AcmvDoc.Core.Config;
using AcmvDoc.Core.Updates;

namespace AcmvDoc.Updates;

/// <summary>
/// "Updates" panel on the shared tab. This file is compiled into every add-in, so it works with any
/// combination installed; the first add-in that loads in a Revit session owns the panel.
/// </summary>
public static class UpdateRibbon
{
    private const string SessionKey = "AcmvDoc.UpdateRibbon.Loaded";
    private const string PanelName = "Updates";

    public static void TryAdd(UIControlledApplication application, string tabName)
    {
        try
        {
            if (AppDomain.CurrentDomain.GetData(SessionKey) is not null)
                return;
            AppDomain.CurrentDomain.SetData(SessionKey, true);

            var button = AddButton(application, tabName);
            StartCheck(application, button);
        }
        catch (Exception ex)
        {
            // The update notice is optional: it must never stop an add-in from loading.
            Trace.TraceWarning($"AcmvDoc update notice is unavailable: {ex.Message}");
        }
    }

    internal static string StatePath(string? assemblyDir) =>
        Path.Combine(UserConfigStorage.GetUserConfigDirectory(assemblyDir), UpdateCheck.StateFileName);

    internal static void OpenDownloadPage() =>
        Process.Start(new ProcessStartInfo(UpdateCheck.DownloadPageUrl) { UseShellExecute = true });

    internal static void ShowUpdateDialog(string latestTag)
    {
        var dialog = new Autodesk.Revit.UI.TaskDialog("AcmvDoc Update")
        {
            MainInstruction = $"AcmvDoc {latestTag} is available",
            MainContent = $"Installed: v{UpdateCheck.CurrentVersion.ToString(3)}\n\n"
                + "Download the new installer, close Revit, then run it over the current version. Your settings are kept.",
            CommonButtons = TaskDialogCommonButtons.Close
        };
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open the download page");
        if (dialog.Show() == TaskDialogResult.CommandLink1)
            OpenDownloadPage();
    }

    private static PushButton? AddButton(UIControlledApplication application, string tabName)
    {
        var data = new PushButtonData(
            "ACMV_CheckUpdates",
            "Check for\nUpdates",
            Assembly.GetExecutingAssembly().Location,
            typeof(CheckForUpdatesCommand).FullName)
        {
            ToolTip = $"AcmvDoc v{UpdateCheck.CurrentVersion.ToString(3)}. Looks for a newer release on GitHub. No project data is sent.",
            AvailabilityClassName = typeof(AlwaysAvailable).FullName
        };
        RibbonIcon.Apply(data);
        return application.CreateRibbonPanel(tabName, PanelName).AddItem(data) as PushButton;
    }

    private static void StartCheck(UIControlledApplication application, PushButton? button)
    {
        var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        var config = UserConfigStorage.LoadActiveConfig(assemblyDir, out _).Config;
        if (button is null || config is { CheckForUpdates: false })
            return;

        var statePath = StatePath(assemblyDir);
        var check = Task.Run(() => RefreshStateAsync(statePath));

        // Ribbon and dialogs may only be touched on Revit's own thread, so the result is picked up on Idling.
        void OnIdling(object? sender, IdlingEventArgs args)
        {
            if (!check.IsCompleted)
                return;

            application.Idling -= OnIdling;
            try
            {
                if (check.IsCompletedSuccessfully)
                    ShowResult(check.Result, button, statePath);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Could not display the update notice: {ex.Message}");
            }
        }

        application.Idling += OnIdling;
    }

    private static async Task<UpdateState> RefreshStateAsync(string statePath)
    {
        var state = UpdateCheck.LoadState(statePath);
        if (!UpdateCheck.IsDue(state, DateTimeOffset.UtcNow))
            return state;

        try
        {
            var tag = await UpdateCheck.FetchLatestTagAsync().ConfigureAwait(false);
            state = state with { CheckedAtUtc = DateTimeOffset.UtcNow, LatestTag = tag };
            UpdateCheck.SaveState(statePath, state);
        }
        catch (Exception ex)
        {
            // Offline or blocked: stay quiet at startup. The button reports the reason when clicked.
            Trace.TraceInformation($"AcmvDoc update check skipped: {ex.Message}");
        }
        return state;
    }

    private static void ShowResult(UpdateState state, PushButton button, string statePath)
    {
        if (!UpdateCheck.IsNewer(state.LatestTag, UpdateCheck.CurrentVersion))
            return;

        button.ItemText = $"Update\n{state.LatestTag}";
        button.ToolTip = $"AcmvDoc {state.LatestTag} is available. Click to open the download page.";

        // The pop-up appears once per release; the ribbon text stays until the update is installed.
        if (state.NotifiedTag == state.LatestTag)
            return;
        UpdateCheck.SaveState(statePath, state with { NotifiedTag = state.LatestTag });
        ShowUpdateDialog(state.LatestTag!);
    }
}

public sealed class AlwaysAvailable : IExternalCommandAvailability
{
    public bool IsCommandAvailable(UIApplication applicationData, CategorySet selectedCategories) => true;
}

[Transaction(TransactionMode.ReadOnly)]
public sealed class CheckForUpdatesCommand : IExternalCommand
{
    public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
    {
        try
        {
            var latest = Task.Run(UpdateCheck.FetchLatestTagAsync).GetAwaiter().GetResult();
            if (UpdateCheck.IsNewer(latest, UpdateCheck.CurrentVersion))
                UpdateRibbon.ShowUpdateDialog(latest);
            else
                Autodesk.Revit.UI.TaskDialog.Show("AcmvDoc Update", $"You have the latest version (v{UpdateCheck.CurrentVersion.ToString(3)}).");
            return Result.Succeeded;
        }
        catch (Exception ex)
        {
            Autodesk.Revit.UI.TaskDialog.Show(
                "AcmvDoc Update",
                $"Could not check for updates: {ex.Message}\n\nYou can look here:\n{UpdateCheck.DownloadPageUrl}");
            return Result.Succeeded;
        }
    }
}
