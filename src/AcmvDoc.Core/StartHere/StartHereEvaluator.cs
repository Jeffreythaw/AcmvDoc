using AcmvDoc.Core.AutoTag;

namespace AcmvDoc.Core.StartHere;

/// <summary>
/// Pure readiness rules for the Start Here window (zero Revit dependency).
/// Evaluates all six AcmvDoc tools against a read-only project snapshot and explains
/// what each tool changes or creates and the exact missing prerequisite, if any.
/// </summary>
public static class StartHereEvaluator
{
    public const string RevitAssembly = "AcmvDoc.Revit";
    public const string ClashCheckAssembly = "AcmvDoc.ClashCheck";
    public const string ModelCheckAssembly = "AcmvDoc.ModelCheck";
    public const string SchematicAssembly = "AcmvDoc.Schematic";

    public static IReadOnlyList<StartHereToolRow> Evaluate(StartHereSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        return
        [
            EvaluateAutoTag(snapshot),
            EvaluateViewTemplate(snapshot),
            EvaluatePdfDwgExport(snapshot),
            EvaluateClashCheck(snapshot),
            EvaluateModelCheck(snapshot),
            EvaluateMepSchematic(snapshot)
        ];
    }

    private static StartHereToolRow EvaluateAutoTag(StartHereSnapshot s)
    {
        const string name = "Auto Tag";
        const string changes = "Adds tags in the active view (does not move model elements; one Ctrl+Z undoes).";

        if (!IsInstalled(s, RevitAssembly))
            return NotInstalledRow(StartHereToolId.AutoTag, name, changes, "Documentation & Export");

        if (s.IsFamilyDocument)
            return Needs(StartHereToolId.AutoTag, name, changes, "Needs: open a Revit project (.rvt), not a family.");

        if (s.ActiveView is null || s.ActiveView.IsTemplate || !s.ActiveView.IsAutoTagSupportedView)
        {
            var viewDesc = s.ActiveView is null
                ? "no active view"
                : s.ActiveView.IsTemplate
                    ? $"view template '{s.ActiveView.Name}'"
                    : s.ActiveView.ViewType;
            return Needs(
                StartHereToolId.AutoTag,
                name,
                changes,
                $"Needs: open a floor plan, ceiling plan, section, or elevation view (current: {viewDesc}).");
        }

        var loadedModels = AllLoadedModels(s);
        var visibleTotal = loadedModels.Sum(m => m.ActiveViewAcmvTotal);
        if (visibleTotal == 0)
        {
            var unloaded = UnloadedLinkNames(s);
            if (unloaded.Count > 0)
            {
                return Needs(
                    StartHereToolId.AutoTag,
                    name,
                    changes,
                    $"Needs: visible ACMV elements in this view (unloaded link(s): {string.Join(", ", unloaded)}).");
            }

            var wholeModelTotal = loadedModels.Sum(m => m.WholeModelAcmvTotal);
            if (wholeModelTotal > 0)
            {
                return Needs(
                    StartHereToolId.AutoTag,
                    name,
                    changes,
                    $"Needs: open a view where ACMV elements are visible ({wholeModelTotal} ACMV element(s) exist elsewhere in the project).");
            }

            return Needs(
                StartHereToolId.AutoTag,
                name,
                changes,
                "Needs: ACMV ducts, pipes, terminals, or equipment in the open model or a loaded link.");
        }

        var untaggedByCategory = new Dictionary<AutoTagCategory, int>();
        foreach (var info in AutoTagCatalog.All)
            untaggedByCategory[info.Category] = loadedModels.Sum(m => m.ActiveViewUntaggedByCategory.GetValueOrDefault(info.Category));

        var totalUntagged = untaggedByCategory.Values.Sum();
        if (totalUntagged == 0)
        {
            return Needs(
                StartHereToolId.AutoTag,
                name,
                changes,
                $"Needs: untagged ACMV elements (all {visibleTotal} visible ACMV element(s) in this view already have tags).");
        }

        var taggableUntagged = 0;
        var missingCategories = new List<AutoTagCategory>();
        foreach (var info in AutoTagCatalog.All)
        {
            var count = untaggedByCategory[info.Category];
            if (count <= 0)
                continue;

            if (s.LoadedTags.HasTagFor(info.Category))
                taggableUntagged += count;
            else
                missingCategories.Add(info.Category);
        }

        if (taggableUntagged == 0)
        {
            var missingNames = FormatMissingTagFamilyNames(missingCategories);
            return Needs(
                StartHereToolId.AutoTag,
                name,
                changes,
                $"Needs: {missingNames} tag family. Insert > Load Family > Annotations");
        }

        var itemPhrase = DescribeUntaggedCounts(untaggedByCategory, s.LoadedTags);
        var linkUntagged = s.LinkCounts.Where(l => l.IsLoaded).Sum(l => l.ActiveViewUntaggedTotal);
        var linkSuffix = linkUntagged > 0 ? $" (includes {linkUntagged} in linked model(s))" : string.Empty;
        var missingSuffix = missingCategories.Count > 0
            ? $". Missing tag family for {FormatMissingTagFamilyNames(missingCategories)}: Insert > Load Family > Annotations"
            : string.Empty;

        return Ready(
            StartHereToolId.AutoTag,
            name,
            changes,
            $"Ready: {itemPhrase} without tag in this view{linkSuffix}{missingSuffix}");
    }

    private static StartHereToolRow EvaluateViewTemplate(StartHereSnapshot s)
    {
        const string name = "View Template";
        var tplName = string.IsNullOrWhiteSpace(s.ViewTemplateName) ? "ACMV_Documentation" : s.ViewTemplateName;
        var changes = $"Creates or updates {tplName} View Template, ACMV filters, and halftone link overrides on target views.";

        if (!IsInstalled(s, RevitAssembly))
            return NotInstalledRow(StartHereToolId.ViewTemplate, name, changes, "Documentation & Export");

        if (s.IsFamilyDocument)
            return Needs(StartHereToolId.ViewTemplate, name, changes, "Needs: open a Revit project (.rvt), not a family.");

        if (!s.ConfigValid)
            return Needs(StartHereToolId.ViewTemplate, name, changes, ConfigErrorDetail(s));

        if (!s.ViewTemplateExists && s.FloorPlanCount == 0)
            return Needs(StartHereToolId.ViewTemplate, name, changes, $"Needs: a floor plan view to create {tplName}.");

        if (s.TemplateTargetViewCount == 0)
            return Needs(StartHereToolId.ViewTemplate, name, changes, "Needs: a floor plan, ceiling plan, section, or elevation view.");

        var totalAcmv = AllLoadedModels(s).Sum(m => m.WholeModelAcmvTotal);
        if (totalAcmv == 0)
        {
            return Needs(
                StartHereToolId.ViewTemplate,
                name,
                changes,
                "Needs: ACMV ducts, pipes, terminals, or equipment (filters would match nothing yet).");
        }

        var actionWord = s.ViewTemplateExists ? "will update" : "will create";
        var loadedLinks = s.LinkCounts.Count(l => l.IsLoaded);
        var linkText = loadedLinks > 0 ? $"; {loadedLinks} loaded link(s) can be toned" : string.Empty;

        return Ready(
            StartHereToolId.ViewTemplate,
            name,
            changes,
            $"Ready: {s.TemplateTargetViewCount} target view(s) ({actionWord} {tplName}{linkText}).");
    }

    private static StartHereToolRow EvaluatePdfDwgExport(StartHereSnapshot s)
    {
        const string name = "PDF/DWG Export";
        const string changes = "Only makes files (PDF, DWG, Drawing_Register.csv, CTB_Mapping_Guide.csv); does not change model geometry.";

        if (!IsInstalled(s, RevitAssembly))
            return NotInstalledRow(StartHereToolId.PdfDwgExport, name, changes, "Documentation & Export");

        if (s.IsFamilyDocument)
            return Needs(StartHereToolId.PdfDwgExport, name, changes, "Needs: open a Revit project (.rvt) with sheets, not a family.");

        if (!s.ConfigValid)
            return Needs(StartHereToolId.PdfDwgExport, name, changes, ConfigErrorDetail(s));

        if (s.PrintableSheetCount == 0)
        {
            var placeholderNote = s.PlaceholderSheetCount > 0
                ? $" ({s.PlaceholderSheetCount} placeholder sheet(s) cannot be exported)"
                : string.Empty;
            return Needs(StartHereToolId.PdfDwgExport, name, changes, $"Needs: a sheet{placeholderNote}.");
        }

        var activeSheetNote = s.ActiveView is { IsSheet: true }
            ? $" (active sheet '{s.ActiveView.Name}' will export first)"
            : string.Empty;

        return Ready(
            StartHereToolId.PdfDwgExport,
            name,
            changes,
            $"Ready: {s.PrintableSheetCount} printable sheet(s) in this project{activeSheetNote}.");
    }

    private static StartHereToolRow EvaluateClashCheck(StartHereSnapshot s)
    {
        const string name = "Clash Check";
        const string changes = "Only makes a clash list and optional CSV (can create 3D view ACMV_Clash when zooming; never moves elements).";

        if (!IsInstalled(s, ClashCheckAssembly))
            return NotInstalledRow(StartHereToolId.ClashCheck, name, changes, "Clash Check");

        if (s.IsFamilyDocument)
            return Needs(StartHereToolId.ClashCheck, name, changes, "Needs: open a Revit project (.rvt), not a family.");

        if (!s.ConfigValid)
            return Needs(StartHereToolId.ClashCheck, name, changes, ConfigErrorDetail(s));

        var loadedModels = AllLoadedModels(s);
        var acmvCount = loadedModels.Sum(m => m.WholeModelAcmvTotal);
        if (acmvCount == 0)
            return Needs(StartHereToolId.ClashCheck, name, changes, "Needs: ACMV ducts, pipes, terminals, or equipment in the open model or a loaded link.");

        var targetCount = loadedModels.Sum(m => m.TargetCategoryElementCount);
        if (targetCount == 0)
        {
            var unloaded = UnloadedLinkNames(s);
            if (unloaded.Count > 0)
            {
                return Needs(
                    StartHereToolId.ClashCheck,
                    name,
                    changes,
                    $"Needs: reload linked model(s) ({string.Join(", ", unloaded)}) or model structure/architecture to check against.");
            }

            return Needs(
                StartHereToolId.ClashCheck,
                name,
                changes,
                "Needs: structural, architectural, or other MEP elements (or a loaded link) to check against.");
        }

        var loadedLinks = s.LinkCounts.Count(l => l.IsLoaded);
        var unloadedCount = s.LinkCounts.Count(l => !l.IsLoaded);
        var unloadedNote = unloadedCount > 0 ? $"; {unloadedCount} unloaded link(s) will be marked Not Checked" : string.Empty;

        return Ready(
            StartHereToolId.ClashCheck,
            name,
            changes,
            $"Ready: {acmvCount} ACMV element(s) and {targetCount} target element(s) across host + {loadedLinks} loaded link(s){unloadedNote}.");
    }

    private static StartHereToolRow EvaluateModelCheck(StartHereSnapshot s)
    {
        const string name = "Model Check";
        const string changes = "Only makes a QA issue list and optional CSV (can create 3D view ACMV_ModelCheck when zooming; never edits elements).";

        if (!IsInstalled(s, ModelCheckAssembly))
            return NotInstalledRow(StartHereToolId.ModelCheck, name, changes, "Model Check");

        if (s.IsFamilyDocument)
            return Needs(StartHereToolId.ModelCheck, name, changes, "Needs: open a Revit project (.rvt), not a family.");

        if (!s.ConfigValid)
            return Needs(StartHereToolId.ModelCheck, name, changes, ConfigErrorDetail(s));

        var hostAcmv = s.HostCounts.WholeModelAcmvTotal;
        var linkAcmv = s.LinkCounts.Where(l => l.IsLoaded).Sum(l => l.WholeModelAcmvTotal);
        if (hostAcmv + linkAcmv == 0)
        {
            var unloaded = UnloadedLinkNames(s);
            if (unloaded.Count > 0)
            {
                return Needs(
                    StartHereToolId.ModelCheck,
                    name,
                    changes,
                    $"Needs: ACMV elements to check (reload link(s): {string.Join(", ", unloaded)}).");
            }

            return Needs(StartHereToolId.ModelCheck, name, changes, "Needs: ACMV ducts, pipes, terminals, or equipment in the open model or a loaded link.");
        }

        if (hostAcmv == 0 && linkAcmv > 0)
        {
            var linkNames = string.Join(", ", s.LinkCounts.Where(l => l.IsLoaded && l.WholeModelAcmvTotal > 0).Select(l => l.ModelName));
            return Ready(
                StartHereToolId.ModelCheck,
                name,
                changes,
                $"Ready: {linkAcmv} ACMV element(s) in linked model(s) ({linkNames}) — tick the link(s) in Model Check setup.");
        }

        var extra = linkAcmv > 0 ? $" (+ {linkAcmv} in loaded link(s))" : string.Empty;
        return Ready(
            StartHereToolId.ModelCheck,
            name,
            changes,
            $"Ready: {hostAcmv} ACMV element(s) in open model{extra}.");
    }

    private static StartHereToolRow EvaluateMepSchematic(StartHereSnapshot s)
    {
        const string name = "MEP Schematic";
        const string changes = "Creates or updates a 2D Drafting View schematic and check CSVs (does not change 3D model elements).";

        if (!IsInstalled(s, SchematicAssembly))
            return NotInstalledRow(StartHereToolId.MepSchematic, name, changes, "Schematic");

        if (s.IsFamilyDocument)
            return Needs(StartHereToolId.MepSchematic, name, changes, "Needs: open a Revit project (.rvt), not a family.");

        if (!s.ConfigValid)
            return Needs(StartHereToolId.MepSchematic, name, changes, ConfigErrorDetail(s));

        if (s.HostCounts.TotalSystems > 0)
        {
            return Ready(
                StartHereToolId.MepSchematic,
                name,
                changes,
                $"Ready: {s.HostCounts.TotalSystems} MEP system(s) in open model ({s.HostCounts.MechanicalSystemCount} duct, {s.HostCounts.PipingSystemCount} pipe).");
        }

        var linksWithDuctsOrPipes = s.LinkCounts
            .Where(l => l.IsLoaded && (l.DuctAndPipeWholeModelTotal > 0 || l.TotalSystems > 0))
            .ToList();

        if (linksWithDuctsOrPipes.Count > 0)
        {
            var hasDucts = linksWithDuctsOrPipes.Any(l =>
                l.WholeModelByCategory.GetValueOrDefault(AutoTagCategory.Ducts) > 0
                || l.WholeModelByCategory.GetValueOrDefault(AutoTagCategory.FlexDucts) > 0
                || l.MechanicalSystemCount > 0);
            var hasPipes = linksWithDuctsOrPipes.Any(l =>
                l.WholeModelByCategory.GetValueOrDefault(AutoTagCategory.Pipes) > 0
                || l.WholeModelByCategory.GetValueOrDefault(AutoTagCategory.FlexPipes) > 0
                || l.PipingSystemCount > 0);
            var subject = (hasDucts, hasPipes) switch
            {
                (true, true) => "Ducts and pipes",
                (true, false) => "Ducts",
                (false, true) => "Pipes",
                _ => "MEP systems"
            };
            var names = string.Join(", ", linksWithDuctsOrPipes.Select(l => l.ModelName));
            var targetText = linksWithDuctsOrPipes.Count == 1 ? $"linked model {names}: open that file" : $"linked models ({names}): open one of those files";
            return Needs(
                StartHereToolId.MepSchematic,
                name,
                changes,
                $"{subject} are only in {targetText} for the MEP Schematic.");
        }

        if (s.HostCounts.DuctAndPipeWholeModelTotal > 0)
        {
            return Needs(
                StartHereToolId.MepSchematic,
                name,
                changes,
                "Needs: Mechanical or Piping systems (ducts/pipes exist in this model without assigned Revit systems).");
        }

        return Needs(
            StartHereToolId.MepSchematic,
            name,
            changes,
            "Needs: pipe or duct systems in the open model.");
    }

    private static bool IsInstalled(StartHereSnapshot s, string assemblyName) =>
        s.AddIns.Any(a => a.IsInstalled && string.Equals(a.AssemblyName, assemblyName, StringComparison.OrdinalIgnoreCase));

    private static List<StartHereModelCounts> AllLoadedModels(StartHereSnapshot s)
    {
        var list = new List<StartHereModelCounts>(1 + s.LinkCounts.Count) { s.HostCounts };
        foreach (var l in s.LinkCounts)
        {
            if (l.IsLoaded)
                list.Add(l);
        }
        return list;
    }

    private static List<string> UnloadedLinkNames(StartHereSnapshot s) =>
        s.LinkCounts.Where(l => !l.IsLoaded).Select(l => l.ModelName).ToList();

    private static string ConfigErrorDetail(StartHereSnapshot s) =>
        s.ConfigErrors.Count > 0
            ? $"Needs: fix acmv-doc-config.json ({s.ConfigErrors[0]})."
            : "Needs: fix config errors in acmv-doc-config.json.";

    private static string DescribeUntaggedCounts(
        Dictionary<AutoTagCategory, int> untaggedByCategory,
        StartHereLoadedTagsInfo loadedTags)
    {
        var ductCount = (loadedTags.HasTagFor(AutoTagCategory.Ducts) ? untaggedByCategory.GetValueOrDefault(AutoTagCategory.Ducts) : 0)
            + (loadedTags.HasTagFor(AutoTagCategory.FlexDucts) ? untaggedByCategory.GetValueOrDefault(AutoTagCategory.FlexDucts) : 0);
        var pipeCount = (loadedTags.HasTagFor(AutoTagCategory.Pipes) ? untaggedByCategory.GetValueOrDefault(AutoTagCategory.Pipes) : 0)
            + (loadedTags.HasTagFor(AutoTagCategory.FlexPipes) ? untaggedByCategory.GetValueOrDefault(AutoTagCategory.FlexPipes) : 0);
        var otherCount = AutoTagCatalog.All
            .Where(i => i.Category is not (AutoTagCategory.Ducts or AutoTagCategory.FlexDucts or AutoTagCategory.Pipes or AutoTagCategory.FlexPipes))
            .Where(i => loadedTags.HasTagFor(i.Category))
            .Sum(i => untaggedByCategory.GetValueOrDefault(i.Category));

        var total = ductCount + pipeCount + otherCount;
        if (otherCount == 0 && ductCount > 0 && pipeCount > 0)
            return $"{total} ducts and pipes";
        if (otherCount == 0 && ductCount > 0)
            return $"{ductCount} duct(s)";
        if (otherCount == 0 && pipeCount > 0)
            return $"{pipeCount} pipe(s)";
        return $"{total} ACMV element(s)";
    }

    private static string FormatMissingTagFamilyNames(IReadOnlyList<AutoTagCategory> categories)
    {
        var labels = categories.Select(c => c switch
        {
            AutoTagCategory.Ducts => "duct",
            AutoTagCategory.FlexDucts => "flex duct",
            AutoTagCategory.Pipes => "pipe",
            AutoTagCategory.FlexPipes => "flex pipe",
            AutoTagCategory.AirTerminals => "air terminal",
            AutoTagCategory.MechanicalEquipment => "mechanical equipment",
            AutoTagCategory.DuctAccessories => "duct accessory",
            AutoTagCategory.PipeAccessories => "pipe accessory",
            _ => c.ToString()
        });
        return string.Join(", ", labels);
    }

    private static StartHereToolRow Ready(StartHereToolId id, string name, string changes, string detail) =>
        new(id, name, StartHereStatus.Ready, changes, detail);

    private static StartHereToolRow Needs(StartHereToolId id, string name, string changes, string detail) =>
        new(id, name, StartHereStatus.NeedsSomething, changes, detail);

    private static StartHereToolRow NotInstalledRow(StartHereToolId id, string name, string changes, string componentName) =>
        new(
            id,
            name,
            StartHereStatus.NeedsSomething,
            changes,
            $"Not installed: run AcmvDoc Setup and tick {componentName} to add this tool.");
}
