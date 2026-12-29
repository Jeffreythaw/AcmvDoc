using AcmvDoc.ClashCheck.Services;
using AcmvDoc.ClashCheck.UI;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.ModelCheck;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Schematic;
using AcmvDoc.ModelCheck.Services;
using AcmvDoc.ModelCheck.UI;
using AcmvDoc.Schematic.Services;
using AcmvDoc.Schematic.UI;
using Autodesk.Revit.DB;

namespace AcmvDoc.DialogCheck;

internal static class SampleDialogs
{
    private const string LongLink = "Sample Tower - Level 1 to 12 - Structural Model - Coordination Issue.rvt";
    private static readonly DateTimeOffset Date = new(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private static readonly LevelSnapshot[] Levels = Enumerable.Range(1, 12).Select(i => new LevelSnapshot($"Level {i}", i * 4000)).ToArray();

    public static IReadOnlyList<(string Name, Func<Form> Create)> All { get; } =
    [
        ("schematic", () => new SystemSelectionDialog(Systems())),
        ("sld", () => new ElectricalSelectionDialog(Enumerable.Range(1, 9).Select(i => new ElectricalPanelOption(new ElementId(i), $"DB-{i} (Level {i}, {i} power circuit(s))")).ToArray())),
        ("bms", () => new BmsSelectionDialog([new BmsControlCircuitSnapshot(1, "1", "Controls", 2, "DDC-1", Equipment())], Equipment(), string.Empty)),
        ("schematic-precheck", () => new PreCheckDialog(PreCheck(), "MEP Schematic", string.Empty, null)),
        ("schematic-busy", () => new BusyWindow("ACMV - Schematic")),
        ("clash-setup", () => new ClashSetupDialog(ClashCheckConfig.CreateDefault(), [new LinkSelectionItem("a", LongLink, Date, true), new LinkSelectionItem("b", "Architecture.rvt", null, false)], Levels, "Level 1 - Mechanical Plan - Coordination - Working View")),
        ("clash-precheck", () => new ClashPreCheckDialog(ClashPreCheck())),
        ("clash-progress", () => new ClashProgressDialog()),
        ("clash-results", () => new ClashResultsDialog(ClashReport(), new ClashStatusStore(), "Reviewer Name", string.Empty, _ => { }, _ => { })),
        ("model-setup", () => new ModelCheckSetupDialog(ModelCheckConfig.CreateDefault(), [new ModelCheckLinkItem("a", LongLink, true)], Levels, Enumerable.Range(1, 20).Select(i => new PlanViewChoice(i, $"Level {i} Mechanical", "FloorPlan")).ToArray(), "Level 1 - Mechanical Plan - Coordination - Working View")),
        ("model-progress", () => new ModelCheckProgressDialog()),
        ("model-results", () => new ModelCheckResultsDialog(ModelReport(), new ModelCheckStatusStore(), "Reviewer Name", string.Empty, _ => { }, _ => { }, _ => { })),
    ];

    private static MepSystemOption[] Systems() => Enumerable.Range(1, 14)
        .Select(i => new MepSystemOption(new ElementId(i), new MepSystemDescriptor($"k{i}", $"Mechanical Supply Air {i}", "SA", "SupplyAir", i % 2 == 0 ? MepMedium.Piping : MepMedium.Ductwork), i * 10))
        .ToArray();

    private static BmsEquipmentItem[] Equipment() => Enumerable.Range(1, 9)
        .Select(i => new BmsEquipmentItem(i, $"AHU-{i}", "Mechanical Equipment", "Air Handling Unit: 5000 L/s", $"Level {i}", 0)).ToArray();

    private static SchematicPreCheckReport PreCheck() => new(Enumerable.Range(1, 8)
        .Select(i => new SchematicCheckFinding(i % 2 == 0 ? SchematicCheckSeverity.Error : SchematicCheckSeverity.Warning, SchematicCheckCode.UnconnectedConnector, i, "Ducts", "Rectangular", "D-1", "Level 1", "SA 1", "One connector of this duct is not connected to anything.")).ToArray());

    private static ClashPreCheckReport ClashPreCheck() => new(
        [new LinkConfirmationInfo("a", "Structure", LongLink, Date, true)],
        [new LinkAlignmentResult("a", "Structure", LongLink, LinkAlignmentStatus.Misaligned, 3, 2, 120, 0, "Grid A is 120 mm away from the host grid.")],
        [new ClashPreCheckWarning("LINK_MISALIGNED", true, LongLink, "Grid offset is above the tolerance.")],
        [],
        ["a"]);

    private static ClashCheckReport ClashReport()
    {
        NotCheckedItem[] notChecked = [new(NotCheckedReason.LinkUnloaded, LongLink, 0, string.Empty, "Link", "The link is unloaded, so nothing in it was checked.")];
        var coverage = new ClashCoverageSummary(5000, 4200, 800, 1, 2, false, 12, 30, 4, 1,
            new Dictionary<NotCheckedReason, int> { [NotCheckedReason.LinkUnloaded] = 1, [NotCheckedReason.WorksetClosed] = 2 },
            "INCOMPLETE CHECK: 46 issue(s) found, but 800 element(s) were not checked. Do not treat this as a clear model.");
        return new ClashCheckReport(Date, new ClashRunOptions(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()), ClashPreCheck(), coverage, [], [], [], notChecked, false);
    }

    private static ModelCheckReport ModelReport()
    {
        var rules = ModelCheckRuleCatalog.AllRules
            .Select(r => new RuleCoverageRecord(r.Id, r.Code, r.Name, true, RuleCoverageStatus.Partial, 100, 90, 10, 3, 2, 1, ["The allow-list is empty"])).ToArray();
        var coverage = new ModelCheckCoverageSummary(5000, 12, 10, 2, 1, 2, 5, 6, false, 30, 20, 10, 100, rules, new Dictionary<ModelCheckNotCheckedReason, int>(),
            "INCOMPLETE CHECK: 60 issue(s) found, but 2 rule(s) were only partly checked. Do not treat this as a clear model.");
        return new ModelCheckReport(Date, new ModelCheckRunOptions(new HashSet<ModelCheckRuleId>(), ModelCheckScopeKind.WholeModel, "Whole Model", ModelCheckConfig.CreateDefault()), coverage, [], [], []);
    }
}
