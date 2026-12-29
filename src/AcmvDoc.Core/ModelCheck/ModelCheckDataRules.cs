using System.Globalization;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.ModelCheck;

/// <summary>
/// Pure-logic evaluators for Rules 7 (PARAMETER), 8 (INSULATION), and 9 (LEVEL).
/// Zero Revit API dependency.
/// </summary>
internal static class ModelCheckDataRules
{
    private const double Epsilon = ModelCheckGeometryRules.Epsilon;

    // Rule 7: PARAMETER
    public static RuleEvalOutcome EvaluateParameter(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome();
        var reqByCat = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in cfg.RequiredParametersByCategory)
        {
            var cleaned = kv.Value
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Select(n => n.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (cleaned.Count > 0)
                reqByCat[kv.Key.Trim()] = cleaned;
        }

        if (reqByCat.Count == 0)
        {
            outcome.RuleNotChecked = true;
            const string reason = "Required parameter list is empty in config (ModelCheck.RequiredParametersByCategory).";
            outcome.Reasons.Add(reason);
            outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.ConfigEmpty,
                ModelCheckRuleId.PARAMETER,
                "Config",
                0,
                "RULE:PARAMETER:CONFIG",
                "All Categories",
                reason));
            return outcome;
        }

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            if (!reqByCat.TryGetValue(e.CategoryKey, out var requiredNames))
                continue;

            outcome.ElementsInScope++;
            var snapshotByName = (e.RequiredParameters ?? Array.Empty<ParameterCheckSnapshot>())
                .ToDictionary(p => p.ParameterName.Trim(), StringComparer.OrdinalIgnoreCase);

            var allChecked = true;
            foreach (var paramName in requiredNames)
            {
                if (!snapshotByName.TryGetValue(paramName, out var snap))
                {
                    allChecked = false;
                    outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                        ModelCheckNotCheckedReason.MissingGeometryOrData,
                        ModelCheckRuleId.PARAMETER,
                        e.ModelDisplayName,
                        e.ElementId,
                        e.UniqueId,
                        e.CategoryDisplayName,
                        $"Required parameter '{paramName}' was not extracted for Element {e.ElementId}."));
                    continue;
                }

                if (snap.Presence == ParameterPresenceKind.DoesNotExist)
                {
                    outcome.Findings.Add(new RawRuleFinding(
                        ModelCheckRuleId.PARAMETER,
                        ModelCheckSeverity.Error,
                        e,
                        $"MISSING|{paramName}",
                        "PARAM_DOES_NOT_EXIST",
                        $"{paramName}: does not exist",
                        $"PARAM_MISSING|{paramName}",
                        $"Required parameter '{paramName}' does not exist on instance or type."));
                }
                else if (snap.Presence == ParameterPresenceKind.Empty)
                {
                    outcome.Findings.Add(new RawRuleFinding(
                        ModelCheckRuleId.PARAMETER,
                        ModelCheckSeverity.Warning,
                        e,
                        $"EMPTY|{paramName}",
                        "PARAM_EMPTY",
                        $"{paramName}: empty ({snap.FoundOnScope})",
                        $"PARAM_EMPTY|{paramName}|{snap.FoundOnScope}",
                        $"Required parameter '{paramName}' exists on {snap.FoundOnScope} but is empty."));
                }
            }

            if (allChecked)
                outcome.ElementsChecked++;
            else
                outcome.ElementsNotChecked++;
        }

        return outcome;
    }

    // Rule 8: INSULATION
    public static RuleEvalOutcome EvaluateInsulation(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome();
        var requiredClasses = cfg.InsulatedSystemClassifications
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToList();

        if (requiredClasses.Count == 0)
        {
            outcome.RuleNotChecked = true;
            const string reason = "Insulated system classification list is empty in config (ModelCheck.InsulatedSystemClassifications).";
            outcome.Reasons.Add(reason);
            outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.ConfigEmpty,
                ModelCheckRuleId.INSULATION,
                "Config",
                0,
                "RULE:INSULATION:CONFIG",
                "Ducts & Pipes",
                reason));
            return outcome;
        }

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            var isDuct = e.CategoryKey is "OST_DuctCurves" or "OST_DuctFitting";
            var isPipe = e.CategoryKey is "OST_PipeCurves" or "OST_PipeFitting";
            if (!isDuct && !isPipe)
                continue;

            outcome.ElementsInScope++;
            outcome.ElementsChecked++;

            if (ModelCheckGeometryRules.IsUndefinedSystem(e.SystemClassification))
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.INSULATION,
                    ModelCheckSeverity.Uncertain,
                    e,
                    "SYS_UNDEFINED",
                    "INSUL_SYSTEM_UNDEFINED",
                    "Undefined system",
                    "INSUL_SYS_UNDEF",
                    "Cannot determine if insulation is required because system classification is undefined."));
                continue;
            }

            var needsInsulation = requiredClasses.Any(rc =>
                e.SystemClassification.Trim().Equals(rc, StringComparison.OrdinalIgnoreCase)
                || e.SystemClassification.Contains(rc, StringComparison.OrdinalIgnoreCase));

            if (!needsInsulation)
                continue;

            if (!e.HasInsulation || e.InsulationThicknessMm <= Epsilon)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.INSULATION,
                    ModelCheckSeverity.Error,
                    e,
                    "MISSING",
                    "INSUL_MISSING",
                    "0.0 mm",
                    $"INSUL_MISSING|{e.SystemClassification.Trim()}",
                    $"Missing insulation on {e.SystemClassification.Trim()} {e.CategoryDisplayName}."));
                continue;
            }

            var minThick = isDuct ? cfg.MinDuctInsulationThicknessMm : cfg.MinPipeInsulationThicknessMm;
            if (minThick.HasValue && e.InsulationThicknessMm < minThick.Value - Epsilon)
            {
                var measured = string.Create(CultureInfo.InvariantCulture, $"{e.InsulationThicknessMm:0.0} mm");
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.INSULATION,
                    ModelCheckSeverity.Warning,
                    e,
                    "THIN",
                    "INSUL_BELOW_MIN",
                    measured,
                    string.Create(CultureInfo.InvariantCulture, $"INSUL_THIN|{e.InsulationThicknessMm:0.0}|{minThick.Value:0.0}"),
                    string.Create(CultureInfo.InvariantCulture,
                        $"Insulation thickness {e.InsulationThicknessMm:0.0} mm is below configured minimum {minThick.Value:0.0} mm.")));
            }
        }

        return outcome;
    }

    // Rule 9: LEVEL
    public static RuleEvalOutcome EvaluateLevel(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome { ElementsInScope = elements.Count };
        var maxOffset = Math.Max(0.0, cfg.MaxLevelOffsetMm);

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            if (!e.HasLevel || !e.LevelProjectElevationMm.HasValue)
            {
                outcome.ElementsChecked++;
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.LEVEL,
                    ModelCheckSeverity.Error,
                    e,
                    "MISSING",
                    "LEVEL_MISSING",
                    "No level",
                    "LEVEL_MISSING",
                    $"{e.CategoryDisplayName} has no assigned reference level."));
                continue;
            }

            if (e.BoundingBoxMm is null)
            {
                outcome.ElementsNotChecked++;
                outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.MissingGeometryOrData,
                    ModelCheckRuleId.LEVEL,
                    e.ModelDisplayName,
                    e.ElementId,
                    e.UniqueId,
                    e.CategoryDisplayName,
                    $"Cannot check offset to level '{e.LevelName}': element has no bounding box."));
                continue;
            }

            outcome.ElementsChecked++;
            var elev = e.LevelProjectElevationMm.Value;
            var box = e.BoundingBoxMm;
            double distMm;
            if (box.MinZ > elev)
                distMm = box.MinZ - elev;
            else if (box.MaxZ < elev)
                distMm = elev - box.MaxZ;
            else
                distMm = 0.0;

            if (distMm > maxOffset + Epsilon)
            {
                var measured = string.Create(CultureInfo.InvariantCulture, $"{distMm:0.0} mm from {e.LevelName}");
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.LEVEL,
                    ModelCheckSeverity.Warning,
                    e,
                    "FAR_OFFSET",
                    "LEVEL_OFFSET_EXCEEDED",
                    measured,
                    string.Create(CultureInfo.InvariantCulture, $"LEVEL_FAR|{e.LevelName}|{distMm:0.0}|{maxOffset:0.0}"),
                    string.Create(CultureInfo.InvariantCulture,
                        $"Element is {distMm:0.0} mm vertically from reference level '{e.LevelName}' (ProjectElevation {elev:0.0} mm), exceeding {maxOffset:0.0} mm.")));
            }
        }

        return outcome;
    }
}
