using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Mechanical;
using Autodesk.Revit.DB.Plumbing;
using Autodesk.Revit.UI;
using Nice3point.Revit.Extensions;
using AcmvDoc.Commands;
using AcmvDoc.Core.AutoTag;
using AcmvDoc.Core.StartHere;

namespace AcmvDoc.Revit.Services;

/// <summary>
/// Strictly read-only collector for the Start Here window (never opens a transaction).
/// Gathers installed add-in versions/paths, Revit version/build, active view info,
/// host and linked per-category counts, loaded tag families, sheet/system counts,
/// and the last 200 lines of command-log.txt.
/// </summary>
internal static class StartHereCollector
{
    private static readonly BuiltInCategory[] ClashTargetCategories =
    [
        BuiltInCategory.OST_StructuralFraming,
        BuiltInCategory.OST_StructuralColumns,
        BuiltInCategory.OST_Floors,
        BuiltInCategory.OST_Walls,
        BuiltInCategory.OST_Ceilings,
        BuiltInCategory.OST_Roofs,
        BuiltInCategory.OST_Sprinklers,
        BuiltInCategory.OST_CableTray,
        BuiltInCategory.OST_Conduit,
        BuiltInCategory.OST_GenericModel
    ];

    public static StartHereSnapshot Collect(UIApplication uiApp, UIDocument uiDoc)
    {
        ArgumentNullException.ThrowIfNull(uiApp);
        ArgumentNullException.ThrowIfNull(uiDoc);

        var doc = uiDoc.Document;
        var activeView = uiDoc.ActiveView;
        var app = uiApp.Application;
        var warnings = new List<string>();

        var configResult = ConfigPathResolver.LoadActiveConfig(out _);
        var templateName = configResult.Config?.ViewTemplate?.TemplateName ?? "ACMV_Documentation";

        var addIns = CollectInstalledAddIns(uiApp);
        var activeViewInfo = ReadActiveViewInfo(doc, activeView);

        // Reuse AutoTagScanner when the active view supports Auto Tag so untagged counts match 100%.
        AutoTagViewScan? autoTagScan = null;
        if (activeView is not null && !doc.IsFamilyDocument && AutoTagScanner.ValidateActiveView(activeView, out _))
        {
            try
            {
                autoTagScan = AutoTagScanner.ScanView(doc, activeView, Array.Empty<ElementId>());
                warnings.AddRange(autoTagScan.LinkNotes);
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not scan active view for tags: {ex.Message}");
            }
        }

        // Group active-view counts by LinkInstanceId and AutoTagCategory
        var activeByModelAndCat = new Dictionary<long, Dictionary<AutoTagCategory, int>>();
        var untaggedByModelAndCat = new Dictionary<long, Dictionary<AutoTagCategory, int>>();
        if (autoTagScan is not null)
        {
            foreach (var input in autoTagScan.AllInputs)
            {
                IncrementNested(activeByModelAndCat, input.LinkInstanceId, input.Category);
                if (!input.AlreadyTagged)
                    IncrementNested(untaggedByModelAndCat, input.LinkInstanceId, input.Category);
            }
        }

        // Sheets, floor plans, target views, view template existence
        var printableSheets = 0;
        var placeholderSheets = 0;
        var floorPlans = 0;
        var targetViews = 0;
        var templateExists = false;

        if (!doc.IsFamilyDocument)
        {
            foreach (var sheet in doc.CollectElements().OfClass<ViewSheet>().ToElements().OfType<ViewSheet>())
            {
                if (sheet.IsPlaceholder) placeholderSheets++;
                else printableSheets++;
            }

            foreach (var view in doc.CollectElements().OfClass<View>().ToElements().OfType<View>())
            {
                if (view.IsTemplate)
                {
                    if (string.Equals(view.Name, templateName, StringComparison.OrdinalIgnoreCase))
                        templateExists = true;
                    continue;
                }

                if (view.ViewType == ViewType.FloorPlan)
                    floorPlans++;

                if (view.ViewType is ViewType.FloorPlan or ViewType.CeilingPlan or ViewType.EngineeringPlan or ViewType.Section or ViewType.Elevation)
                    targetViews++;
            }
        }

        // Host counts
        var hostCounts = CollectModelCounts(
            modelDoc: doc,
            modelName: string.IsNullOrWhiteSpace(doc.Title) ? "Open model" : doc.Title.Trim(),
            isHost: true,
            isLoaded: true,
            linkStatus: "Host",
            isNested: false,
            activeByCat: activeByModelAndCat.GetValueOrDefault(AutoTagElementKey.HostLinkInstanceId),
            untaggedByCat: untaggedByModelAndCat.GetValueOrDefault(AutoTagElementKey.HostLinkInstanceId),
            warnings: warnings);

        // Link counts + nested links
        var (linkCounts, nestedLinks) = doc.IsFamilyDocument
            ? (new List<StartHereModelCounts>(), new List<string>())
            : CollectLinkCounts(doc, activeByModelAndCat, untaggedByModelAndCat, warnings);

        // Loaded tag families
        var loadedTags = doc.IsFamilyDocument
            ? new StartHereLoadedTagsInfo(new Dictionary<AutoTagCategory, IReadOnlyList<string>>(), Array.Empty<string>())
            : CollectLoadedTags(doc);

        var recentLog = StartHereReportFormatter.ReadLastLines(CommandLog.FilePath, StartHereReportFormatter.MaxCommandLogLines);

        return new StartHereSnapshot(
            CapturedAt: DateTimeOffset.Now,
            ProjectTitle: string.IsNullOrWhiteSpace(doc.Title) ? "(unnamed)" : doc.Title.Trim(),
            IsFamilyDocument: doc.IsFamilyDocument,
            RevitVersionName: app.VersionName ?? string.Empty,
            RevitVersionNumber: app.VersionNumber ?? string.Empty,
            RevitVersionBuild: app.VersionBuild ?? string.Empty,
            ConfigValid: configResult.IsValid,
            ConfigErrors: configResult.Errors,
            ViewTemplateName: templateName,
            ViewTemplateExists: templateExists,
            FloorPlanCount: floorPlans,
            TemplateTargetViewCount: targetViews,
            PrintableSheetCount: printableSheets,
            PlaceholderSheetCount: placeholderSheets,
            ActiveView: activeViewInfo,
            AddIns: addIns,
            HostCounts: hostCounts,
            LinkCounts: linkCounts,
            NestedLinkNames: nestedLinks,
            LoadedTags: loadedTags,
            RecentCommandLogLines: recentLog,
            ScanWarnings: warnings.Distinct(StringComparer.Ordinal).ToList());
    }

    private static IReadOnlyList<StartHereAddInInfo> CollectInstalledAddIns(UIApplication uiApp)
    {
        var loadedByAssembly = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (var obj in uiApp.LoadedApplications)
            {
                if (obj is null)
                    continue;
                var asm = obj.GetType().Assembly;
                var name = asm.GetName().Name;
                if (!string.IsNullOrWhiteSpace(name))
                    loadedByAssembly[name] = asm;
            }
        }
        catch (Exception ex)
        {
            CommandLog.Write($"Start Here: could not inspect LoadedApplications: {ex.Message}");
        }

        // Ensure current assembly (AcmvDoc.Revit) is always recorded
        var currentAsm = Assembly.GetExecutingAssembly();
        var currentName = currentAsm.GetName().Name;
        if (!string.IsNullOrWhiteSpace(currentName))
            loadedByAssembly.TryAdd(currentName, currentAsm);

        var expected = new (string ComponentName, string AssemblyName)[]
        {
            ("Documentation & Export", StartHereEvaluator.RevitAssembly),
            ("Clash Check", StartHereEvaluator.ClashCheckAssembly),
            ("Model Check", StartHereEvaluator.ModelCheckAssembly),
            ("Schematic", StartHereEvaluator.SchematicAssembly)
        };

        var result = new List<StartHereAddInInfo>(expected.Length);
        foreach (var (compName, asmName) in expected)
        {
            if (loadedByAssembly.TryGetValue(asmName, out var asm))
            {
                var ver = asm.GetName().Version?.ToString(3) ?? "unknown";
                result.Add(new StartHereAddInInfo(compName, asmName, IsInstalled: true, ver, asm.Location));
            }
            else
            {
                result.Add(new StartHereAddInInfo(compName, asmName, IsInstalled: false, string.Empty, string.Empty));
            }
        }

        return result;
    }

    private static StartHereActiveViewInfo? ReadActiveViewInfo(Document doc, View? view)
    {
        if (view is null)
            return null;

        var phaseName = string.Empty;
        try
        {
            var phaseId = view.FindParameter(BuiltInParameter.VIEW_PHASE)?.AsElementId();
            if (phaseId is not null && phaseId != ElementId.InvalidElementId)
                phaseName = phaseId.ToElementOrDefault<Phase>(doc)?.Name ?? string.Empty;
        }
        catch (Exception)
        {
            phaseName = string.Empty;
        }

        var cropActive = false;
        try
        {
            cropActive = view.CropBoxActive;
        }
        catch (Exception)
        {
            cropActive = false;
        }

        var scale = 0;
        try
        {
            scale = view.Scale;
        }
        catch (Exception)
        {
            scale = 0;
        }

        return new StartHereActiveViewInfo(
            Name: view.Name,
            ViewType: view.ViewType.ToString(),
            Scale: scale,
            CropBoxActive: cropActive,
            PhaseName: phaseName,
            IsTemplate: view.IsTemplate,
            IsAutoTagSupportedView: AutoTagScanner.ValidateActiveView(view, out _),
            IsSheet: view is ViewSheet { IsPlaceholder: false });
    }

    private static StartHereModelCounts CollectModelCounts(
        Document modelDoc,
        string modelName,
        bool isHost,
        bool isLoaded,
        string linkStatus,
        bool isNested,
        Dictionary<AutoTagCategory, int>? activeByCat,
        Dictionary<AutoTagCategory, int>? untaggedByCat,
        List<string> warnings)
    {
        var wholeByCat = new Dictionary<AutoTagCategory, int>();
        foreach (var (bic, cat) in AutoTagRevitCategories.HostCategoryMap)
        {
            try
            {
                wholeByCat[cat] = modelDoc.CollectElements().OfCategory(bic).Instances().Count();
            }
            catch (Exception ex)
            {
                wholeByCat[cat] = 0;
                warnings.Add($"Could not count {cat} in '{modelName}': {ex.Message}");
            }
        }

        var targetCount = 0;
        try
        {
            targetCount = modelDoc.CollectElements().OfCategories(ClashTargetCategories).Instances().Count();
        }
        catch (Exception)
        {
            targetCount = 0;
        }

        var mechSystems = 0;
        var pipeSystems = 0;
        try
        {
            mechSystems = modelDoc.CollectElements().OfClass<MechanicalSystem>().Count();
            pipeSystems = modelDoc.CollectElements().OfClass<PipingSystem>().Count();
        }
        catch (Exception)
        {
            // Systems unavailable in non-MEP or family docs
        }

        return new StartHereModelCounts(
            ModelName: modelName,
            IsHost: isHost,
            IsLoaded: isLoaded,
            LinkStatus: linkStatus,
            IsNested: isNested,
            WholeModelByCategory: wholeByCat,
            ActiveViewByCategory: activeByCat ?? new Dictionary<AutoTagCategory, int>(),
            ActiveViewUntaggedByCategory: untaggedByCat ?? new Dictionary<AutoTagCategory, int>(),
            TargetCategoryElementCount: targetCount,
            MechanicalSystemCount: mechSystems,
            PipingSystemCount: pipeSystems);
    }

    private static (List<StartHereModelCounts> Links, List<string> Nested) CollectLinkCounts(
        Document hostDoc,
        Dictionary<long, Dictionary<AutoTagCategory, int>> activeByModelAndCat,
        Dictionary<long, Dictionary<AutoTagCategory, int>> untaggedByModelAndCat,
        List<string> warnings)
    {
        var links = new List<StartHereModelCounts>();
        var nested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTypes = new HashSet<long>();

        var instances = hostDoc.CollectElements()
            .OfClass<RevitLinkInstance>()
            .ToElements()
            .OfType<RevitLinkInstance>()
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(l => l.Id.Value)
            .ToList();

        foreach (var inst in instances)
        {
            var linkType = inst.GetTypeId().ToElementOrDefault<RevitLinkType>(hostDoc);
            if (linkType is not null)
                seenTypes.Add(linkType.Id.Value);

            var isNested = false;
            var status = "Unknown";
            try
            {
                if (linkType is not null)
                {
                    isNested = linkType.IsNestedLink;
                    status = linkType.GetLinkedFileStatus().ToString();
                }
            }
            catch (Exception)
            {
                status = "Unknown";
            }

            var linkDoc = inst.GetLinkDocument();
            var displayName = !string.IsNullOrWhiteSpace(linkDoc?.Title)
                ? linkDoc.Title.Trim()
                : !string.IsNullOrWhiteSpace(linkType?.Name)
                    ? linkType.Name.Trim()
                    : inst.Name;

            if (isNested)
            {
                nested.Add(displayName);
                continue;
            }

            if (linkDoc is null)
            {
                links.Add(new StartHereModelCounts(
                    ModelName: displayName,
                    IsHost: false,
                    IsLoaded: false,
                    LinkStatus: status == "Loaded" ? "Unloaded" : status,
                    IsNested: false,
                    WholeModelByCategory: new Dictionary<AutoTagCategory, int>(),
                    ActiveViewByCategory: new Dictionary<AutoTagCategory, int>(),
                    ActiveViewUntaggedByCategory: new Dictionary<AutoTagCategory, int>(),
                    TargetCategoryElementCount: 0,
                    MechanicalSystemCount: 0,
                    PipingSystemCount: 0));
                continue;
            }

            try
            {
                foreach (var child in linkDoc.CollectElements().OfClass<RevitLinkInstance>().ToElements().OfType<RevitLinkInstance>())
                    nested.Add($"{child.Name} (inside {displayName})");
            }
            catch (Exception)
            {
                // Ignore unreadable child links
            }

            try
            {
                links.Add(CollectModelCounts(
                    modelDoc: linkDoc,
                    modelName: displayName,
                    isHost: false,
                    isLoaded: true,
                    linkStatus: "Loaded",
                    isNested: false,
                    activeByCat: activeByModelAndCat.GetValueOrDefault(inst.Id.Value),
                    untaggedByCat: untaggedByModelAndCat.GetValueOrDefault(inst.Id.Value),
                    warnings: warnings));
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not inspect linked model '{displayName}': {ex.Message}");
            }
        }

        // Also catch unloaded RevitLinkTypes with no instances placed
        foreach (var lt in hostDoc.CollectElements().OfClass<RevitLinkType>().ToElements().OfType<RevitLinkType>())
        {
            if (seenTypes.Contains(lt.Id.Value))
                continue;
            try
            {
                if (lt.IsNestedLink)
                {
                    nested.Add(lt.Name);
                    continue;
                }

                var status = lt.GetLinkedFileStatus();
                if (status != LinkedFileStatus.Loaded)
                {
                    links.Add(new StartHereModelCounts(
                        ModelName: lt.Name,
                        IsHost: false,
                        IsLoaded: false,
                        LinkStatus: status.ToString(),
                        IsNested: false,
                        WholeModelByCategory: new Dictionary<AutoTagCategory, int>(),
                        ActiveViewByCategory: new Dictionary<AutoTagCategory, int>(),
                        ActiveViewUntaggedByCategory: new Dictionary<AutoTagCategory, int>(),
                        TargetCategoryElementCount: 0,
                        MechanicalSystemCount: 0,
                        PipingSystemCount: 0));
                }
            }
            catch (Exception)
            {
                // Ignore unreadable link types
            }
        }

        return (links, nested.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static StartHereLoadedTagsInfo CollectLoadedTags(Document doc)
    {
        var specific = new Dictionary<AutoTagCategory, List<string>>();
        foreach (var info in AutoTagCatalog.All)
            specific[info.Category] = [];

        var multi = new List<string>();
        var symbols = doc.CollectElements()
            .OfCategories(AutoTagRevitCategories.AllTagCategories)
            .Types()
            .ToElements()
            .OfType<FamilySymbol>();

        foreach (var sym in symbols)
        {
            if (sym.Category is null)
                continue;

            var label = string.Equals(sym.FamilyName, sym.Name, StringComparison.OrdinalIgnoreCase)
                ? sym.Name
                : $"{sym.FamilyName} : {sym.Name}";

            var bic = sym.Category.BuiltInCategory;
            if (bic == BuiltInCategory.OST_MultiCategoryTags)
                multi.Add(label);
            else if (AutoTagRevitCategories.TagCategoryMap.TryGetValue(bic, out var cat))
                specific[cat].Add(label);
        }

        var readonlySpecific = specific.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<string>)kv.Value.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList());

        return new StartHereLoadedTagsInfo(
            readonlySpecific,
            multi.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static void IncrementNested(
        Dictionary<long, Dictionary<AutoTagCategory, int>> dict,
        long modelId,
        AutoTagCategory category)
    {
        if (!dict.TryGetValue(modelId, out var inner))
        {
            inner = new Dictionary<AutoTagCategory, int>();
            dict[modelId] = inner;
        }
        inner[category] = inner.GetValueOrDefault(category) + 1;
    }
}
