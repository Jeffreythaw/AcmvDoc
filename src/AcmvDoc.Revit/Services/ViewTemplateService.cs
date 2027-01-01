using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.Export;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Revit.Services;

public sealed record ViewTemplateApplyReport(
    string TemplateName,
    bool TemplateCreated,
    int FiltersConfigured,
    int NonAcmvCategoriesMuted,
    int ViewsUpdated,
    int LinkInstancesToned,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> UpdatedViewNames,
    int TotalDuctPipeElementsInTargetViews,
    int MatchedHostElements,
    int MatchedLinkedElements,
    int MatchedFilterCount,
    IReadOnlyDictionary<string, int> FilterMatchCounts,
    IReadOnlyList<string> SampleUnmatchedSystems)
{
    public int TotalMatchedElements => MatchedHostElements + MatchedLinkedElements;
}

/// <summary>
/// Creates/updates the Singapore ACMV View Template (ACMV_Documentation),
/// ParameterFilterElement view filters, non-ACMV MEP category toning,
/// vector-PDF-safe display flags, and RevitLinkInstance halftone overrides.
/// Counts how many host and linked duct/pipe elements in target views each ACMV filter matches
/// so the command can report truthfully when nothing changed visually.
/// </summary>
public sealed class ViewTemplateService
{
    private static readonly BuiltInCategory[] DuctAndPipeCategories =
    [
        BuiltInCategory.OST_DuctCurves,
        BuiltInCategory.OST_FlexDuctCurves,
        BuiltInCategory.OST_PipeCurves,
        BuiltInCategory.OST_FlexPipeCurves
    ];

    public ViewTemplateApplyReport SetupAndApply(
        Document document,
        AcmvDocConfig config,
        IReadOnlyList<View> targetViews)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(targetViews);

        var warnings = new List<string>();
        var filtersConfigured = 0;
        var nonAcmvCategoriesMuted = 0;
        var viewsUpdated = 0;
        var linkInstancesToned = 0;
        var templateCreated = false;
        var configuredFilters = new List<ParameterFilterElement>();
        var updatedViews = new List<View>();

        using var tx = new Transaction(document, "ACMV: Setup & Apply View Template");
        tx.Start();

        var template = FindOrCreateViewTemplate(document, config.ViewTemplate, out templateCreated, warnings);
        if (template is null)
        {
            tx.RollBack();
            return new ViewTemplateApplyReport(
                config.ViewTemplate.TemplateName,
                false,
                0,
                0,
                0,
                0,
                warnings,
                Array.Empty<string>(),
                0,
                0,
                0,
                0,
                new Dictionary<string, int>(),
                Array.Empty<string>());
        }

        ConfigureVectorSafeTemplateSettings(template, config.ViewTemplate, warnings);

        // 1. Mute non-ACMV MEP categories inside the View Template
        nonAcmvCategoriesMuted = ApplyNonAcmvMepCategoryOverrides(document, template, config.NonAcmvMepServices, warnings);

        // 2. Create/update ParameterFilterElement rules & apply crisp ACMV system overrides
        foreach (var systemPreset in config.AcmvSystems)
        {
            try
            {
                var filter = CreateOrUpdateAcmvFilter(document, systemPreset, warnings);
                if (filter is null)
                    continue;

                var ogs = BuildOverrideGraphicSettings(
                    systemPreset.Rgb,
                    systemPreset.ProjectionLineWeight,
                    systemPreset.CutLineWeight,
                    systemPreset.Halftone);

                if (!template.GetFilters().Contains(filter.Id))
                {
                    template.AddFilter(filter.Id);
                }

                template.SetFilterVisibility(filter.Id, true);
                template.SetFilterOverrides(filter.Id, ogs);
                configuredFilters.Add(filter);
                filtersConfigured++;
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                // One rule this model does not accept must not undo the whole template.
                warnings.Add($"Filter '{systemPreset.FilterName}' was skipped: {ex.Message}");
            }
        }

        // 3. Collect RevitLinkInstance elements for Arch/Struct/MEP coordination halftone toning
        var linkInstances = document.CollectElements()
            .OfClass<RevitLinkInstance>()
            .ToElements()
            .OfType<RevitLinkInstance>()
            .ToList();

        // 4. Apply View Template to target views and tone Revit Links per view
        foreach (var view in targetViews)
        {
            if (view.IsTemplate)
                continue;

            try
            {
                view.ViewTemplateId = template.Id;
                viewsUpdated++;
                updatedViews.Add(view);
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not assign template to view '{view.Name}': {ex.Message}");
                continue;
            }

            foreach (var link in linkInstances)
            {
                var linkType = link.GetTypeId().ToElementOrDefault<RevitLinkType>(document);
                var descriptor = $"{link.Name} {linkType?.Name}";
                var styleRule = LinkDisciplineClassifier.ResolveStyleRule(descriptor, config.Links);
                if (styleRule is null)
                    continue;

                var linkOgs = BuildOverrideGraphicSettings(
                    styleRule.Rgb,
                    styleRule.ProjectionLineWeight,
                    styleRule.CutLineWeight,
                    styleRule.Halftone);

                try
                {
                    view.SetElementOverrides(link.Id, linkOgs);
                    linkInstancesToned++;
                }
                catch (Exception ex)
                {
                    warnings.Add($"Could not override link '{link.Name}' in view '{view.Name}': {ex.Message}");
                }
            }
        }

        if (tx.Commit() != TransactionStatus.Committed)
            throw new InvalidOperationException("Revit did not save the view template changes.");

        // 5. Count how many host and linked duct/pipe elements in the updated views each ACMV filter matches
        var matchStats = CountFilterMatchesInViews(document, updatedViews, linkInstances, configuredFilters, warnings);

        return new ViewTemplateApplyReport(
            TemplateName: template.Name,
            TemplateCreated: templateCreated,
            FiltersConfigured: filtersConfigured,
            NonAcmvCategoriesMuted: nonAcmvCategoriesMuted,
            ViewsUpdated: viewsUpdated,
            LinkInstancesToned: linkInstancesToned,
            Warnings: warnings,
            UpdatedViewNames: updatedViews.Select(v => v.Name).ToList(),
            TotalDuctPipeElementsInTargetViews: matchStats.TotalDuctPipeElements,
            MatchedHostElements: matchStats.MatchedHostElements,
            MatchedLinkedElements: matchStats.MatchedLinkedElements,
            MatchedFilterCount: matchStats.MatchedFilterCount,
            FilterMatchCounts: matchStats.FilterMatchCounts,
            SampleUnmatchedSystems: matchStats.SampleUnmatchedSystems);
    }

    private sealed record FilterMatchStats(
        int TotalDuctPipeElements,
        int MatchedHostElements,
        int MatchedLinkedElements,
        int MatchedFilterCount,
        IReadOnlyDictionary<string, int> FilterMatchCounts,
        IReadOnlyList<string> SampleUnmatchedSystems);

    private static FilterMatchStats CountFilterMatchesInViews(
        Document document,
        IReadOnlyList<View> updatedViews,
        IReadOnlyList<RevitLinkInstance> linkInstances,
        IReadOnlyList<ParameterFilterElement> configuredFilters,
        List<string> warnings)
    {
        var filterMatchCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var compiledFilters = new List<(string Name, HashSet<long> CategoryIds, ElementFilter? Filter)>(configuredFilters.Count);

        foreach (var pf in configuredFilters)
        {
            filterMatchCounts[pf.Name] = 0;
            try
            {
                var catIds = pf.GetCategories().Select(id => id.Value).ToHashSet();
                var elemFilter = pf.GetElementFilter();
                compiledFilters.Add((pf.Name, catIds, elemFilter));
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not evaluate filter '{pf.Name}' matches: {ex.Message}");
            }
        }

        var loadedLinks = linkInstances.Where(l => l.GetLinkDocument() is not null).ToList();
        var seenDuctPipes = new HashSet<(long LinkId, long ElemId)>();
        var matchedHost = new HashSet<long>();
        var matchedLinked = new HashSet<(long LinkId, long ElemId)>();
        var perFilterSeen = compiledFilters.ToDictionary(f => f.Name, _ => new HashSet<(long LinkId, long ElemId)>(), StringComparer.OrdinalIgnoreCase);
        var sampleSystems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void EvaluateElements(long linkInstanceId, IEnumerable<Element> elements)
        {
            foreach (var elem in elements)
            {
                if (elem.Category is null)
                    continue;

                var elemKey = (linkInstanceId, elem.Id.Value);
                seenDuctPipes.Add(elemKey);

                var catIdVal = elem.Category.Id.Value;
                var elemMatchedAny = false;

                foreach (var (name, catIds, elemFilter) in compiledFilters)
                {
                    if (!catIds.Contains(catIdVal))
                        continue;

                    var passes = false;
                    try
                    {
                        passes = elemFilter is null || elemFilter.PassesFilter(elem);
                    }
                    catch (Exception)
                    {
                        passes = false;
                    }

                    if (!passes)
                        continue;

                    elemMatchedAny = true;
                    perFilterSeen[name].Add(elemKey);
                }

                if (elemMatchedAny)
                {
                    if (linkInstanceId == 0)
                        matchedHost.Add(elem.Id.Value);
                    else
                        matchedLinked.Add(elemKey);
                }
                else if (sampleSystems.Count < 8)
                {
                    var label = DescribeElementSystem(elem);
                    if (!string.IsNullOrWhiteSpace(label))
                        sampleSystems.Add(label);
                }
            }
        }

        foreach (var view in updatedViews)
        {
            try
            {
                var hostElements = document.CollectElements(view)
                    .OfCategories(DuctAndPipeCategories)
                    .Instances()
                    .ToElements();
                EvaluateElements(0, hostElements);
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not count host ducts/pipes in view '{view.Name}': {ex.Message}");
            }

            foreach (var link in loadedLinks)
            {
                try
                {
                    using var linkCollector = new FilteredElementCollector(document, view.Id, link.Id);
                    var linkedElements = linkCollector
                        .OfCategories(DuctAndPipeCategories)
                        .Instances()
                        .ToElements();
                    EvaluateElements(link.Id.Value, linkedElements);
                }
                catch (Exception ex)
                {
                    warnings.Add($"Could not count linked ducts/pipes from '{link.Name}' in view '{view.Name}': {ex.Message}");
                }
            }
        }

        foreach (var (name, set) in perFilterSeen)
            filterMatchCounts[name] = set.Count;

        var matchedFilterCount = filterMatchCounts.Values.Count(c => c > 0);

        return new FilterMatchStats(
            TotalDuctPipeElements: seenDuctPipes.Count,
            MatchedHostElements: matchedHost.Count,
            MatchedLinkedElements: matchedLinked.Count,
            MatchedFilterCount: matchedFilterCount,
            FilterMatchCounts: filterMatchCounts,
            SampleUnmatchedSystems: sampleSystems.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).Take(6).ToList());
    }

    private static string DescribeElementSystem(Element elem)
    {
        var cls = elem.FindParameter(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM)?.AsString()?.Trim();
        var name = elem.FindParameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString()?.Trim();
        var abbr = elem.FindParameter(BuiltInParameter.RBS_DUCT_PIPE_SYSTEM_ABBREVIATION_PARAM)?.AsString()?.Trim();

        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(cls)) parts.Add(cls);
        if (!string.IsNullOrWhiteSpace(name)) parts.Add(name);
        if (!string.IsNullOrWhiteSpace(abbr)) parts.Add($"abbr:{abbr}");
        return parts.Count > 0 ? string.Join(" / ", parts) : "(no system assigned)";
    }

    private static View? FindOrCreateViewTemplate(
        Document document,
        ViewTemplateConfig vtConfig,
        out bool created,
        List<string> warnings)
    {
        created = false;

        var existingTemplate = document.CollectElements()
            .OfClass<View>()
            .WhereParameter(BuiltInParameter.VIEW_NAME).Equals(vtConfig.TemplateName)
            .FirstOrDefault() as View;

        if (existingTemplate is not null && existingTemplate.IsTemplate)
            return existingTemplate;

        // Revit API requires creating a View Template from an existing compatible view
        var seedView = document.CollectElements()
            .OfClass<ViewPlan>()
            .ToElements()
            .OfType<ViewPlan>()
            .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan);

        if (seedView is null)
        {
            warnings.Add("No non-template Floor Plan view found to seed the View Template.");
            return null;
        }

        var duplicatedId = seedView.Duplicate(ViewDuplicateOption.Duplicate);
        var duplicatedView = duplicatedId.ToElementOrDefault<View>(document);
        if (duplicatedView is null)
        {
            warnings.Add("Failed to duplicate seed Floor Plan view for View Template creation.");
            return null;
        }

        var newTemplate = duplicatedView.CreateViewTemplate();
        document.Delete(duplicatedId);

        newTemplate.Name = vtConfig.TemplateName;
        created = true;
        return newTemplate;
    }

    private static void ConfigureVectorSafeTemplateSettings(
        View template,
        ViewTemplateConfig vtConfig,
        List<string> warnings)
    {
        template.DisplayStyle = ParseDisplayStyle(vtConfig.DisplayStyle);
        template.DetailLevel = ParseDetailLevel(vtConfig.DetailLevel);

        try
        {
            template.Discipline = ParseDiscipline(vtConfig.Discipline);
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not set template discipline: {ex.Message}");
        }

        if (vtConfig.DefaultScale > 0)
        {
            try
            {
                template.Scale = vtConfig.DefaultScale;
            }
            catch (Exception ex)
            {
                warnings.Add($"Could not set template scale 1:{vtConfig.DefaultScale}: {ex.Message}");
            }
        }

        if (vtConfig.DisableShadows)
        {
            TrySetIntParameter(template, BuiltInParameter.VIEW_GRAPH_SUN_PATH, 0);
            TrySetIntParameter(template, BuiltInParameter.GRAPHIC_DISPLAY_OPTIONS_SHADOWS, 0);
            TrySetIntParameter(template, BuiltInParameter.VIEW_SOLARSTUDY_SHADOWS_INTENSITY_VALUE, 0);

            try
            {
                if (template.ShadowIntensity > 0)
                    template.ShadowIntensity = 0;
            }
            catch (Exception ex)
            {
                warnings.Add($"ShadowIntensity reset skipped: {ex.Message}");
            }

            try
            {
                var displayModel = template.GetViewDisplayModel();
                if (displayModel is not null)
                {
                    displayModel.Transparency = 0;
                    displayModel.SmoothEdges = false;
                    displayModel.EnableSilhouettes = false;
                    template.SetViewDisplayModel(displayModel);
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"ViewDisplayModel vector optimization skipped: {ex.Message}");
            }
        }

        if (vtConfig.DisableSketchyLines && template.AreGraphicsOverridesAllowed())
        {
            try
            {
                var sketchy = template.GetSketchyLines();
                if (sketchy is not null && sketchy.EnableSketchyLines)
                {
                    sketchy.EnableSketchyLines = false;
                    template.SetSketchyLines(sketchy);
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Sketchy lines check skipped: {ex.Message}");
            }
        }

        if (vtConfig.DisableDepthCueing && template.CanUseDepthCueing())
        {
            try
            {
                var depthCueing = template.GetDepthCueing();
                if (depthCueing is not null && depthCueing.EnableDepthCueing)
                {
                    depthCueing.EnableDepthCueing = false;
                    template.SetDepthCueing(depthCueing);
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Depth cueing check skipped: {ex.Message}");
            }
        }
    }

    private static int ApplyNonAcmvMepCategoryOverrides(
        Document document,
        View template,
        IEnumerable<DisciplineGraphicPreset> presets,
        List<string> warnings)
    {
        var mutedCount = 0;

        foreach (var preset in presets)
        {
            var ogs = BuildOverrideGraphicSettings(
                preset.Rgb,
                preset.ProjectionLineWeight,
                preset.CutLineWeight,
                preset.Halftone);

            foreach (var catName in preset.BuiltInCategories)
            {
                if (!Enum.TryParse<BuiltInCategory>(catName, ignoreCase: true, out var bic))
                {
                    warnings.Add($"Unknown BuiltInCategory '{catName}' in NonAcmvMepServices[{preset.Key}].");
                    continue;
                }

                var category = Category.GetCategory(document, bic);
                if (category is null || !template.CanCategoryBeHidden(category.Id))
                    continue;

                try
                {
                    template.SetCategoryOverrides(category.Id, ogs);
                    mutedCount++;
                }
                catch (Exception ex)
                {
                    warnings.Add($"Category override skipped for '{catName}': {ex.Message}");
                }
            }
        }

        return mutedCount;
    }

    private static ParameterFilterElement? CreateOrUpdateAcmvFilter(
        Document document,
        AcmvSystemPreset preset,
        List<string> warnings)
    {
        var categoryIds = new List<ElementId>();
        foreach (var catName in preset.BuiltInCategories)
        {
            if (Enum.TryParse<BuiltInCategory>(catName, ignoreCase: true, out var bic))
            {
                categoryIds.Add(new ElementId(bic));
            }
            else
            {
                warnings.Add($"Unknown BuiltInCategory '{catName}' in AcmvSystems[{preset.Key}].");
            }
        }

        if (categoryIds.Count == 0)
        {
            warnings.Add($"No valid categories resolved for ACMV filter '{preset.FilterName}'.");
            return null;
        }

        var existing = document.CollectElements()
            .OfClass<ParameterFilterElement>()
            .ToElements()
            .OfType<ParameterFilterElement>()
            .FirstOrDefault(f => string.Equals(f.Name, preset.FilterName, StringComparison.OrdinalIgnoreCase));

        ParameterFilterElement filterElement;
        if (existing is not null)
        {
            filterElement = existing;
            filterElement.SetCategories(categoryIds);
        }
        else
        {
            filterElement = ParameterFilterElement.Create(document, preset.FilterName, categoryIds);
        }

        var elementFilter = BuildElementFilter(preset);
        if (elementFilter is not null)
        {
            filterElement.SetElementFilter(elementFilter);
        }
        else
        {
            filterElement.ClearRules();
        }

        return filterElement;
    }

    private static ElementFilter? BuildElementFilter(AcmvSystemPreset preset)
    {
        if (string.Equals(preset.MatchMode, "CategoryOnly", StringComparison.OrdinalIgnoreCase))
            return null;

        var paramId = preset.MatchMode.ToUpperInvariant() switch
        {
            "SYSTEMCLASSIFICATION" => new ElementId(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM),
            "SYSTEMNAME" => new ElementId(BuiltInParameter.RBS_SYSTEM_NAME_PARAM),
            "SYSTEMABBREVIATION" => new ElementId(BuiltInParameter.RBS_DUCT_PIPE_SYSTEM_ABBREVIATION_PARAM),
            _ => new ElementId(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM)
        };

        var subFilters = new List<ElementFilter>();
        foreach (var token in preset.MatchTokens)
        {
            if (string.IsNullOrWhiteSpace(token))
                continue;

            foreach (var (text, match) in FilterToken.Patterns(token.Trim()))
            {
                var rule = match switch
                {
                    StringMatch.EqualsText => ParameterFilterRuleFactory.CreateEqualsRule(paramId, text),
                    StringMatch.Begins => ParameterFilterRuleFactory.CreateBeginsWithRule(paramId, text),
                    StringMatch.Ends => ParameterFilterRuleFactory.CreateEndsWithRule(paramId, text),
                    _ => ParameterFilterRuleFactory.CreateContainsRule(paramId, text)
                };
                subFilters.Add(new ElementParameterFilter(rule));
            }
        }

        return subFilters.Count switch
        {
            0 => null,
            1 => subFilters[0],
            _ => new LogicalOrFilter(subFilters)
        };
    }

    private static OverrideGraphicSettings BuildOverrideGraphicSettings(
        RgbColor rgb,
        int projectionLineWeight,
        int cutLineWeight,
        bool halftone)
    {
        var color = new Color(rgb.R, rgb.G, rgb.B);
        var ogs = new OverrideGraphicSettings();
        ogs.SetHalftone(halftone);
        ogs.SetProjectionLineColor(color);
        ogs.SetProjectionLineWeight(projectionLineWeight);
        ogs.SetCutLineColor(color);
        ogs.SetCutLineWeight(cutLineWeight);
        return ogs;
    }

    private static void TrySetIntParameter(Element element, BuiltInParameter bip, int value)
    {
        var param = element.FindParameter(bip);
        if (param is not null && !param.IsReadOnly && param.StorageType == StorageType.Integer)
        {
            param.Set(value);
        }
    }

    private static DisplayStyle ParseDisplayStyle(string? style) => style?.ToUpperInvariant() switch
    {
        "WIREFRAME" => DisplayStyle.Wireframe,
        "SHADED" => DisplayStyle.Shading,
        "HIDDENLINE" or "HLR" or _ => DisplayStyle.HLR
    };

    private static ViewDetailLevel ParseDetailLevel(string? level) => level?.ToUpperInvariant() switch
    {
        "COARSE" => ViewDetailLevel.Coarse,
        "MEDIUM" => ViewDetailLevel.Medium,
        "FINE" or _ => ViewDetailLevel.Fine
    };

    private static ViewDiscipline ParseDiscipline(string? discipline) => discipline?.ToUpperInvariant() switch
    {
        "ARCHITECTURAL" => ViewDiscipline.Architectural,
        "STRUCTURAL" => ViewDiscipline.Structural,
        "ELECTRICAL" => ViewDiscipline.Electrical,
        "PLUMBING" => ViewDiscipline.Plumbing,
        "COORDINATION" => ViewDiscipline.Coordination,
        "MECHANICAL" or _ => ViewDiscipline.Mechanical
    };
}
