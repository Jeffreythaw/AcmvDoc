using System.Globalization;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.ModelCheck;

internal sealed record RawRuleFinding(
    ModelCheckRuleId RuleId,
    ModelCheckSeverity Severity,
    ModelCheckElementSnapshot Element,
    string SubKey,
    string IssueCode,
    string MeasuredValue,
    string MeasuredSignature,
    string Message,
    long? SecondaryElementId = null,
    string? SecondaryModelDisplayName = null,
    BoundingBoxMm? RegionBoxMm = null);

internal sealed class RuleEvalOutcome
{
    public int ElementsInScope { get; set; }
    public int ElementsChecked { get; set; }
    public int ElementsNotChecked { get; set; }
    public bool RuleNotChecked { get; set; }
    public List<RawRuleFinding> Findings { get; } = new();
    public List<ModelCheckNotCheckedItem> NotCheckedItems { get; } = new();
    public List<string> Reasons { get; } = new();
}

/// <summary>
/// Pure-logic evaluators for Rules 1 (FAMILY), 2 (ELBOW), and 3 (SIZE), plus shared helpers.
/// Zero Revit API dependency.
/// </summary>
internal static class ModelCheckGeometryRules
{
    internal const double Epsilon = 1e-6;

    internal static bool IsDuctCategory(string categoryKey) =>
        categoryKey is "OST_DuctCurves" or "OST_FlexDuctCurves" or "OST_DuctFitting" or "OST_DuctAccessory";

    internal static bool IsPipeCategory(string categoryKey) =>
        categoryKey is "OST_PipeCurves" or "OST_FlexPipeCurves" or "OST_PipeFitting" or "OST_PipeAccessory";

    internal static bool IsDuctOrPipeCurve(string categoryKey) =>
        categoryKey is "OST_DuctCurves" or "OST_FlexDuctCurves" or "OST_PipeCurves" or "OST_FlexPipeCurves";

    internal static bool IsFittingOrAccessory(string categoryKey) =>
        categoryKey is "OST_DuctFitting" or "OST_DuctAccessory" or "OST_PipeFitting" or "OST_PipeAccessory";

    internal static bool IsDuctNetworkCategory(string? categoryKey) =>
        categoryKey is "OST_DuctCurves" or "OST_FlexDuctCurves" or "OST_DuctFitting" or "OST_DuctAccessory";

    internal static bool IsUndefinedSystem(string? classification)
    {
        if (string.IsNullOrWhiteSpace(classification))
            return true;

        var trimmed = classification.Trim();
        return trimmed.Equals("Undefined", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("None", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Other", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("Unassigned", StringComparison.OrdinalIgnoreCase);
    }

    // Rule 1: FAMILY
    public static RuleEvalOutcome EvaluateFamily(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome { ElementsInScope = elements.Count };
        var allowList = cfg.AllowedFamilyTypes
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var hasAllowList = allowList.Count > 0;
        if (!hasAllowList)
        {
            outcome.RuleNotChecked = true;
            const string reason = "Family allow-list is empty in config (ModelCheck.AllowedFamilyTypes); allow-list check not performed.";
            outcome.Reasons.Add(reason);
            outcome.NotCheckedItems.Add(new ModelCheckNotCheckedItem(
                ModelCheckNotCheckedReason.AllowListEmpty,
                ModelCheckRuleId.FAMILY,
                "Config",
                0,
                "RULE:FAMILY:ALLOWLIST",
                "All Categories",
                reason));
        }

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            if (e.IsGenericModel)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.FAMILY,
                    ModelCheckSeverity.Warning,
                    e,
                    "GENERIC_MODEL",
                    "FAMILY_GENERIC_MODEL",
                    e.FamilyAndType,
                    $"GENERIC|{e.FamilyAndType}",
                    $"Generic Model '{e.FamilyAndType}' is used as an ACMV part."));
            }

            if (e.IsInPlaceFamily)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.FAMILY,
                    ModelCheckSeverity.Warning,
                    e,
                    "IN_PLACE",
                    "FAMILY_IN_PLACE",
                    e.FamilyAndType,
                    $"INPLACE|{e.FamilyAndType}",
                    $"In-place family '{e.FamilyAndType}' is used as an ACMV part."));
            }

            if (!hasAllowList)
            {
                outcome.ElementsNotChecked++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(e.FamilyAndType) && string.IsNullOrWhiteSpace(e.FamilyName))
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.FAMILY,
                    ModelCheckSeverity.Uncertain,
                    e,
                    "MISSING_NAME",
                    "FAMILY_UNKNOWN",
                    "Missing",
                    "FAMILY_UNKNOWN",
                    "Element has no family or type name to check against allow-list."));
                outcome.ElementsChecked++;
                continue;
            }

            var matched = (!string.IsNullOrWhiteSpace(e.FamilyAndType) && allowList.Contains(e.FamilyAndType.Trim()))
                || (!string.IsNullOrWhiteSpace(e.FamilyName) && allowList.Contains(e.FamilyName.Trim()));

            if (!matched)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.FAMILY,
                    ModelCheckSeverity.Error,
                    e,
                    "NOT_ALLOWED",
                    "FAMILY_NOT_ALLOWED",
                    e.FamilyAndType,
                    $"NOT_ALLOWED|{e.FamilyAndType}",
                    $"Family/type '{e.FamilyAndType}' is not on the configured allow-list."));
            }

            outcome.ElementsChecked++;
        }

        return outcome;
    }

    // Rule 2: ELBOW
    public static RuleEvalOutcome EvaluateElbow(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome();
        var minRatio = cfg.MinElbowRadiusRatio;

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            if (!e.IsElbow)
                continue;

            if (IsPipeCategory(e.CategoryKey) && !cfg.CheckPipeElbows)
                continue;

            outcome.ElementsInScope++;
            var res = ElbowGeometryMath.Analyze(e);
            outcome.ElementsChecked++;

            if (res.Outcome == ElbowCalcOutcome.SquareElbow)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.ELBOW,
                    ModelCheckSeverity.Uncertain,
                    e,
                    "SQUARE",
                    "ELBOW_SQUARE",
                    "Square elbow",
                    "SQUARE",
                    "Square elbow: check turning vanes."));
                continue;
            }

            if (res.Outcome == ElbowCalcOutcome.Uncertain || !res.Ratio.HasValue)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.ELBOW,
                    ModelCheckSeverity.Uncertain,
                    e,
                    "UNCERTAIN",
                    "ELBOW_UNCERTAIN",
                    "Uncertain",
                    $"UNCERTAIN|{res.Reason}",
                    res.Reason));
                continue;
            }

            var ratio = res.Ratio.Value;
            if (ratio < minRatio - Epsilon)
            {
                var measured = string.Create(CultureInfo.InvariantCulture,
                    $"R/W={ratio:0.00} (R={res.RadiusMm:0.0} mm, W={res.WidthInBendPlaneMm:0.0} mm)");
                var sig = string.Create(CultureInfo.InvariantCulture,
                    $"RATIO|{ratio:0.000}|{res.RadiusMm:0.0}|{res.WidthInBendPlaneMm:0.0}|{minRatio:0.00}");
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.ELBOW,
                    ModelCheckSeverity.Error,
                    e,
                    "LOW_RATIO",
                    "ELBOW_LOW_RADIUS_RATIO",
                    measured,
                    sig,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Elbow centreline radius ratio {ratio:0.00} (R={res.RadiusMm:0.0} mm / W={res.WidthInBendPlaneMm:0.0} mm, angle {res.TurningAngleDeg:0.0} deg) is below minimum {minRatio:0.00}.")));
            }
        }

        return outcome;
    }

    // Rule 3: SIZE
    public static RuleEvalOutcome EvaluateSize(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome();
        var sizeTol = Math.Max(0.0, cfg.SizeMismatchToleranceMm);
        var maxAspect = cfg.MaxAspectRatio;

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            var isCurve = IsDuctOrPipeCurve(e.CategoryKey);
            var isFit = IsFittingOrAccessory(e.CategoryKey);
            if (!isCurve && !isFit)
                continue;

            outcome.ElementsInScope++;
            outcome.ElementsChecked++;

            if (isCurve)
                CheckCurveSizeAndAspect(e, maxAspect, outcome);
            else
                CheckFittingSizeAndMatch(e, sizeTol, outcome);
        }

        return outcome;
    }

    private static void CheckCurveSizeAndAspect(
        ModelCheckElementSnapshot e,
        double maxAspectRatio,
        RuleEvalOutcome outcome)
    {
        var missingOrZero = e.Shape switch
        {
            ConnectorShapeKind.Round => !e.DiameterMm.HasValue || e.DiameterMm.Value <= Epsilon,
            ConnectorShapeKind.Rectangular or ConnectorShapeKind.Oval =>
                !e.WidthMm.HasValue || e.WidthMm.Value <= Epsilon || !e.HeightMm.HasValue || e.HeightMm.Value <= Epsilon,
            _ => (!e.DiameterMm.HasValue || e.DiameterMm.Value <= Epsilon)
                 && ((!e.WidthMm.HasValue || e.WidthMm.Value <= Epsilon) || (!e.HeightMm.HasValue || e.HeightMm.Value <= Epsilon))
                 && (!e.NominalSizeMm.HasValue || e.NominalSizeMm.Value <= Epsilon)
        };

        if (missingOrZero)
        {
            outcome.Findings.Add(new RawRuleFinding(
                ModelCheckRuleId.SIZE,
                ModelCheckSeverity.Error,
                e,
                "ZERO_MISSING",
                "SIZE_ZERO_OR_MISSING",
                string.IsNullOrWhiteSpace(e.SizeDisplay) ? "Missing" : e.SizeDisplay,
                "SIZE_ZERO",
                $"{e.CategoryDisplayName} has zero or missing size."));
            return;
        }

        if (e.Shape is ConnectorShapeKind.Rectangular or ConnectorShapeKind.Oval
            && e.WidthMm is > Epsilon && e.HeightMm is > Epsilon)
        {
            var w = e.WidthMm.Value;
            var h = e.HeightMm.Value;
            var aspect = Math.Max(w, h) / Math.Min(w, h);
            if (aspect > maxAspectRatio + Epsilon)
            {
                var measured = string.Create(CultureInfo.InvariantCulture, $"{aspect:0.0}:1 ({w:0.0}x{h:0.0} mm)");
                var sig = string.Create(CultureInfo.InvariantCulture, $"ASPECT|{aspect:0.00}|{w:0.0}|{h:0.0}|{maxAspectRatio:0.0}");
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.SIZE,
                    ModelCheckSeverity.Warning,
                    e,
                    "ASPECT_RATIO",
                    "SIZE_ASPECT_RATIO",
                    measured,
                    sig,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Aspect ratio {aspect:0.0}:1 ({w:0.0} x {h:0.0} mm) exceeds configured limit {maxAspectRatio:0.0}:1.")));
            }
        }
    }

    private static void CheckFittingSizeAndMatch(
        ModelCheckElementSnapshot e,
        double sizeTolMm,
        RuleEvalOutcome outcome)
    {
        var conns = (e.Connectors ?? Array.Empty<ConnectorSnapshot>())
            .Where(c => !c.IsLogical && (c.Domain == ConnectorDomainKind.Hvac || c.Domain == ConnectorDomainKind.Piping))
            .ToList();

        if (conns.Count == 0)
        {
            if (!e.NominalSizeMm.HasValue || e.NominalSizeMm.Value <= Epsilon)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.SIZE,
                    ModelCheckSeverity.Error,
                    e,
                    "ZERO_MISSING",
                    "SIZE_ZERO_OR_MISSING",
                    "Missing",
                    "SIZE_ZERO_NO_CONN",
                    $"{e.CategoryDisplayName} has zero or missing size (no HVAC/piping connectors)."));
            }
            return;
        }

        foreach (var c in conns)
        {
            var connMissing = c.Shape switch
            {
                ConnectorShapeKind.Round => !c.DiameterMm.HasValue || c.DiameterMm.Value <= Epsilon,
                ConnectorShapeKind.Rectangular or ConnectorShapeKind.Oval =>
                    !c.WidthMm.HasValue || c.WidthMm.Value <= Epsilon || !c.HeightMm.HasValue || c.HeightMm.Value <= Epsilon,
                _ => (!c.DiameterMm.HasValue || c.DiameterMm.Value <= Epsilon)
                     && (!c.WidthMm.HasValue || c.WidthMm.Value <= Epsilon || !c.HeightMm.HasValue || c.HeightMm.Value <= Epsilon)
            };

            if (connMissing)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.SIZE,
                    ModelCheckSeverity.Error,
                    e,
                    $"CONN_ZERO_{c.ConnectorIndex}",
                    "SIZE_ZERO_OR_MISSING",
                    "0.0 mm",
                    $"CONN_ZERO|{c.ConnectorIndex}",
                    $"{e.CategoryDisplayName} connector #{c.ConnectorIndex} has zero or missing size."));
                continue;
            }

            if (!c.IsConnected || !IsDuctOrPipeCurve(c.ConnectedCategoryKey ?? string.Empty))
                continue;

            CheckSingleConnectorMatch(e, c, sizeTolMm, outcome);
        }
    }

    private static void CheckSingleConnectorMatch(
        ModelCheckElementSnapshot e,
        ConnectorSnapshot c,
        double sizeTolMm,
        RuleEvalOutcome outcome)
    {
        if (c.Shape != ConnectorShapeKind.Unknown
            && c.ConnectedShape != ConnectorShapeKind.Unknown
            && c.Shape != c.ConnectedShape)
        {
            outcome.Findings.Add(new RawRuleFinding(
                ModelCheckRuleId.SIZE,
                ModelCheckSeverity.Error,
                e,
                $"MISMATCH_{c.ConnectorIndex}",
                "SIZE_MISMATCH",
                $"{c.Shape} vs {c.ConnectedShape}",
                $"SHAPE|{c.ConnectorIndex}|{c.Shape}|{c.ConnectedShape}",
                $"Fitting connector shape ({c.Shape}) differs from connected duct/pipe ({c.ConnectedShape}).",
                SecondaryElementId: c.ConnectedElementId));
            return;
        }

        if (c.Shape == ConnectorShapeKind.Round && c.DiameterMm.HasValue && c.ConnectedDiameterMm.HasValue)
        {
            var diff = Math.Abs(c.DiameterMm.Value - c.ConnectedDiameterMm.Value);
            if (diff > sizeTolMm + Epsilon)
            {
                var measured = string.Create(CultureInfo.InvariantCulture,
                    $"D={c.DiameterMm.Value:0.0} mm vs {c.ConnectedDiameterMm.Value:0.0} mm");
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.SIZE,
                    ModelCheckSeverity.Error,
                    e,
                    $"MISMATCH_{c.ConnectorIndex}",
                    "SIZE_MISMATCH",
                    measured,
                    string.Create(CultureInfo.InvariantCulture, $"ROUND|{c.ConnectorIndex}|{c.DiameterMm.Value:0.0}|{c.ConnectedDiameterMm.Value:0.0}"),
                    string.Create(CultureInfo.InvariantCulture,
                        $"Fitting connector diameter ({c.DiameterMm.Value:0.0} mm) differs from connected duct/pipe ({c.ConnectedDiameterMm.Value:0.0} mm)."),
                    SecondaryElementId: c.ConnectedElementId));
            }
        }
        else if (c.Shape is ConnectorShapeKind.Rectangular or ConnectorShapeKind.Oval
                 && c.WidthMm.HasValue && c.HeightMm.HasValue
                 && c.ConnectedWidthMm.HasValue && c.ConnectedHeightMm.HasValue)
        {
            var fitMin = Math.Min(c.WidthMm.Value, c.HeightMm.Value);
            var fitMax = Math.Max(c.WidthMm.Value, c.HeightMm.Value);
            var runMin = Math.Min(c.ConnectedWidthMm.Value, c.ConnectedHeightMm.Value);
            var runMax = Math.Max(c.ConnectedWidthMm.Value, c.ConnectedHeightMm.Value);

            if (Math.Abs(fitMin - runMin) > sizeTolMm + Epsilon || Math.Abs(fitMax - runMax) > sizeTolMm + Epsilon)
            {
                var measured = string.Create(CultureInfo.InvariantCulture,
                    $"{c.WidthMm.Value:0.0}x{c.HeightMm.Value:0.0} mm vs {c.ConnectedWidthMm.Value:0.0}x{c.ConnectedHeightMm.Value:0.0} mm");
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.SIZE,
                    ModelCheckSeverity.Error,
                    e,
                    $"MISMATCH_{c.ConnectorIndex}",
                    "SIZE_MISMATCH",
                    measured,
                    string.Create(CultureInfo.InvariantCulture, $"RECT|{c.ConnectorIndex}|{fitMin:0.0}x{fitMax:0.0}|{runMin:0.0}x{runMax:0.0}"),
                    string.Create(CultureInfo.InvariantCulture,
                        $"Fitting connector size ({c.WidthMm.Value:0.0}x{c.HeightMm.Value:0.0} mm) differs from connected duct/pipe ({c.ConnectedWidthMm.Value:0.0}x{c.ConnectedHeightMm.Value:0.0} mm)."),
                    SecondaryElementId: c.ConnectedElementId));
            }
        }
    }
}
