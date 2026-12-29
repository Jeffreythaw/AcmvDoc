using System.Globalization;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.ModelCheck;

/// <summary>
/// Pure-logic evaluators for Rules 4 (CONNECTION), 5 (SYSTEM), and 6 (FLOW).
/// Zero Revit API dependency.
/// </summary>
internal static class ModelCheckNetworkRules
{
    private const double Epsilon = ModelCheckGeometryRules.Epsilon;

    // Rule 4: CONNECTION (HVAC / Piping domains only)
    public static RuleEvalOutcome EvaluateConnection(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        ModelCheckConfig cfg,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome();
        var gapLimit = Math.Max(0.0, cfg.DisconnectedGapMm);

        var openConns = new List<(ModelCheckElementSnapshot Elem, ConnectorSnapshot Conn, int GlobalIdx)>();
        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            var mepConns = (e.Connectors ?? Array.Empty<ConnectorSnapshot>())
                .Where(c => !c.IsLogical && (c.Domain == ConnectorDomainKind.Hvac || c.Domain == ConnectorDomainKind.Piping))
                .ToList();

            if (mepConns.Count == 0)
                continue;

            outcome.ElementsInScope++;
            outcome.ElementsChecked++;

            foreach (var c in mepConns)
            {
                if (!c.IsConnected)
                    openConns.Add((e, c, openConns.Count));
            }
        }

        // Spatial X-sweep: cheap coordinate tests before building any string keys
        var sorted = openConns.OrderBy(o => o.Conn.OriginMm.X).ToList();
        var pairedIndices = new HashSet<int>();

        for (var i = 0; i < sorted.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var a = sorted[i];
            if (pairedIndices.Contains(a.GlobalIdx))
                continue;

            var bestPartnerIdx = -1;
            var bestDist = double.MaxValue;

            for (var j = i + 1; j < sorted.Count; j++)
            {
                var b = sorted[j];
                if (b.Conn.OriginMm.X - a.Conn.OriginMm.X > gapLimit + Epsilon)
                    break;

                if (pairedIndices.Contains(b.GlobalIdx))
                    continue;

                if (a.Conn.Domain != b.Conn.Domain)
                    continue;

                if (a.Elem.ElementId == b.Elem.ElementId
                    && string.Equals(a.Elem.ModelKey, b.Elem.ModelKey, StringComparison.Ordinal))
                {
                    continue;
                }

                var dist = a.Conn.OriginMm.DistanceTo(b.Conn.OriginMm);
                if (dist <= gapLimit + Epsilon && dist < bestDist)
                {
                    bestDist = dist;
                    bestPartnerIdx = j;
                }
            }

            if (bestPartnerIdx >= 0)
            {
                var b = sorted[bestPartnerIdx];
                pairedIndices.Add(a.GlobalIdx);
                pairedIndices.Add(b.GlobalIdx);

                var keyA = ClashKeyGenerator.BuildElementKey(a.Elem.ModelKey, a.Elem.UniqueId);
                var keyB = ClashKeyGenerator.BuildElementKey(b.Elem.ModelKey, b.Elem.UniqueId);
                var (first, second) = string.CompareOrdinal(keyA, keyB) <= 0 ? (a, b) : (b, a);

                var region = BuildPointBox(first.Conn.OriginMm, second.Conn.OriginMm);
                var measured = string.Create(CultureInfo.InvariantCulture, $"{bestDist:0.0} mm gap");
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.CONNECTION,
                    ModelCheckSeverity.Error,
                    first.Elem,
                    $"DISCONN|{second.Elem.ModelKey}:{second.Elem.UniqueId}",
                    "CONN_LIKELY_DISCONNECTED",
                    measured,
                    string.Create(CultureInfo.InvariantCulture, $"DISCONN|{bestDist:0.0}|{gapLimit:0.0}"),
                    string.Create(CultureInfo.InvariantCulture,
                        $"Likely disconnected: two open {first.Conn.Domain} connectors are {bestDist:0.0} mm apart (<= {gapLimit:0.0} mm) between Element {first.Elem.ElementId} and Element {second.Elem.ElementId} [{second.Elem.ModelDisplayName}]."),
                    SecondaryElementId: second.Elem.ElementId,
                    SecondaryModelDisplayName: second.Elem.ModelDisplayName,
                    RegionBoxMm: region));
            }
        }

        // Report remaining unmatched open connectors separately
        foreach (var item in openConns)
        {
            if (pairedIndices.Contains(item.GlobalIdx))
                continue;

            outcome.Findings.Add(new RawRuleFinding(
                ModelCheckRuleId.CONNECTION,
                ModelCheckSeverity.Warning,
                item.Elem,
                $"OPEN_{item.Conn.ConnectorIndex}",
                "CONN_OPEN",
                $"Open {item.Conn.Domain}",
                $"OPEN|{item.Conn.ConnectorIndex}|{item.Conn.Domain}",
                $"Open {item.Conn.Domain} connector (#{item.Conn.ConnectorIndex}) on {item.Elem.CategoryDisplayName}: connect it, cap it, or accept it if the open end is intended.",
                RegionBoxMm: BuildPointBox(item.Conn.OriginMm, item.Conn.OriginMm)));
        }

        return outcome;
    }

    // Rule 5: SYSTEM
    public static RuleEvalOutcome EvaluateSystem(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome();

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            // Mechanical equipment (AHU, FCU, Chiller) legitimately bridges multiple systems.
            if (!ModelCheckGeometryRules.IsDuctCategory(e.CategoryKey)
                && !ModelCheckGeometryRules.IsPipeCategory(e.CategoryKey)
                && e.CategoryKey != "OST_DuctTerminal")
            {
                continue;
            }

            outcome.ElementsInScope++;
            outcome.ElementsChecked++;

            if (ModelCheckGeometryRules.IsUndefinedSystem(e.SystemClassification))
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.SYSTEM,
                    ModelCheckSeverity.Error,
                    e,
                    "UNDEFINED",
                    "SYS_UNDEFINED",
                    string.IsNullOrWhiteSpace(e.SystemClassification) ? "None" : e.SystemClassification,
                    $"SYS_UNDEF|{e.SystemClassification}",
                    $"{e.CategoryDisplayName} has none or undefined system classification."));
            }

            if (string.IsNullOrWhiteSpace(e.SystemName))
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.SYSTEM,
                    ModelCheckSeverity.Error,
                    e,
                    "MISSING_NAME",
                    "SYS_MISSING_NAME",
                    "Missing",
                    "SYS_NO_NAME",
                    $"{e.CategoryDisplayName} is missing a system name."));
            }

            var validOwn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var conflicts = new List<string>();
            if (!ModelCheckGeometryRules.IsUndefinedSystem(e.SystemClassification))
                validOwn.Add(e.SystemClassification.Trim());

            foreach (var c in e.Connectors ?? Array.Empty<ConnectorSnapshot>())
            {
                if (c.IsLogical || (c.Domain != ConnectorDomainKind.Hvac && c.Domain != ConnectorDomainKind.Piping))
                    continue;

                if (!ModelCheckGeometryRules.IsUndefinedSystem(c.SystemClassification))
                    validOwn.Add(c.SystemClassification.Trim());

                if (c.IsConnected
                    && !string.Equals(c.ConnectedCategoryKey, "OST_MechanicalEquipment", StringComparison.OrdinalIgnoreCase)
                    && !ModelCheckGeometryRules.IsUndefinedSystem(c.SystemClassification)
                    && !ModelCheckGeometryRules.IsUndefinedSystem(c.ConnectedSystemClassification)
                    && !string.Equals(c.SystemClassification.Trim(), c.ConnectedSystemClassification!.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    conflicts.Add($"{c.SystemClassification.Trim()} vs {c.ConnectedSystemClassification.Trim()}");
                }
            }

            if (validOwn.Count > 1)
                conflicts.Add(string.Join(" / ", validOwn.OrderBy(s => s, StringComparer.OrdinalIgnoreCase)));

            if (conflicts.Count > 0)
            {
                var summary = string.Join("; ", conflicts.Distinct(StringComparer.OrdinalIgnoreCase));
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.SYSTEM,
                    ModelCheckSeverity.Error,
                    e,
                    "CONFLICT",
                    "SYS_CONFLICT",
                    summary,
                    $"SYS_CONFLICT|{summary}",
                    $"Conflicting system classifications joined on {e.CategoryDisplayName}: {summary}."));
            }
        }

        return outcome;
    }

    // Rule 6: FLOW
    public static RuleEvalOutcome EvaluateFlow(
        IReadOnlyList<ModelCheckElementSnapshot> elements,
        CancellationToken ct)
    {
        var outcome = new RuleEvalOutcome();

        foreach (var e in elements)
        {
            ct.ThrowIfCancellationRequested();

            if (!string.Equals(e.CategoryKey, "OST_DuctTerminal", StringComparison.OrdinalIgnoreCase))
                continue;

            outcome.ElementsInScope++;
            outcome.ElementsChecked++;

            if (!e.FlowLps.HasValue)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.FLOW,
                    ModelCheckSeverity.Error,
                    e,
                    "FLOW_MISSING",
                    "FLOW_MISSING",
                    "Missing",
                    "FLOW_MISSING",
                    "Air terminal airflow parameter is missing."));
            }
            else if (e.FlowLps.Value <= Epsilon)
            {
                var measured = string.Create(CultureInfo.InvariantCulture, $"{e.FlowLps.Value:0.0} L/s");
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.FLOW,
                    ModelCheckSeverity.Error,
                    e,
                    "FLOW_ZERO",
                    "FLOW_ZERO",
                    measured,
                    string.Create(CultureInfo.InvariantCulture, $"FLOW_ZERO|{e.FlowLps.Value:0.0}"),
                    string.Create(CultureInfo.InvariantCulture, $"Air terminal airflow is zero or non-positive ({e.FlowLps.Value:0.0} L/s).")));
            }

            var hasDuct = (e.Connectors ?? Array.Empty<ConnectorSnapshot>())
                .Any(c => !c.IsLogical
                    && c.Domain == ConnectorDomainKind.Hvac
                    && c.IsConnected
                    && ModelCheckGeometryRules.IsDuctNetworkCategory(c.ConnectedCategoryKey));

            if (!hasDuct)
            {
                outcome.Findings.Add(new RawRuleFinding(
                    ModelCheckRuleId.FLOW,
                    ModelCheckSeverity.Error,
                    e,
                    "NO_DUCT",
                    "FLOW_NO_DUCT",
                    "No duct",
                    "FLOW_NO_DUCT",
                    "Air terminal is not connected to a duct."));
            }
        }

        return outcome;
    }

    private static BoundingBoxMm BuildPointBox(Vector3Mm a, Vector3Mm b)
    {
        const double pad = 100.0;
        return new BoundingBoxMm(
            Math.Min(a.X, b.X) - pad,
            Math.Min(a.Y, b.Y) - pad,
            Math.Min(a.Z, b.Z) - pad,
            Math.Max(a.X, b.X) + pad,
            Math.Max(a.Y, b.Y) + pad,
            Math.Max(a.Z, b.Z) + pad);
    }
}
