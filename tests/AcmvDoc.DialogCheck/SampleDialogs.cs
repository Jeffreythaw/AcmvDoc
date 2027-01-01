using AcmvDoc.ClashCheck.Services;
using AcmvDoc.ClashCheck.UI;
using AcmvDoc.Core.AutoTag;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.ModelCheck;
using AcmvDoc.Core.StartHere;
using AcmvDoc.Dialogs;
using AcmvDoc.Core.Models;
using AcmvDoc.Core.Schematic;
using AcmvDoc.ModelCheck.Services;
using AcmvDoc.ModelCheck.UI;
using AcmvDoc.Revit.UI;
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
        ("start-here", () => new StartHereDialog("Sample_Tower_MEP.rvt", "Level 1 - Mechanical Plan (FloorPlan, 1:100)", StartHereRows(), () => @"C:\Users\sample\Desktop\ACMV_Report_20261015_143000.txt")),
        ("auto-tag", () => new AutoTagDialog("Level 1 - Mechanical Plan - Working View", AutoTagRows(), 12)),
        ("auto-tag-links", () => new AutoTagDialog("Level 1 - Mechanical Plan - Coordination", AutoTagRowsWithLinks(), 6, AutoTagModels(), ["Unloaded link(s) skipped: Arch_Base.rvt.", "Nested link(s) are not tagged: ChillerPlant.rvt (inside MEP_Link.rvt)."])),
        ("schematic", () => new SystemSelectionDialog(Systems())),
        ("schematic-precheck", () => new PreCheckDialog(PreCheck(), "MEP Schematic", string.Empty, null)),
        ("schematic-busy", () => new BusyWindow("ACMV - Schematic")),
        ("clash-setup", () => new ClashSetupDialog(ClashCheckConfig.CreateDefault(), [new LinkSelectionItem("a", LongLink, Date, true), new LinkSelectionItem("b", "Architecture.rvt", null, false)], Levels, "Level 1 - Mechanical Plan - Coordination - Working View", () => MessageBox.Show("Sample only. Run the self-test in Revit."))),
        ("clash-precheck", () => new ClashPreCheckDialog(ClashPreCheck())),
        ("clash-progress", () => new ClashProgressDialog()),
        ("clash-results", () => new ClashResultsDialog(ClashReport(), new ClashStatusStore(), "Reviewer Name", string.Empty, (_, _, _) => { }, _ => { }, action => action())),
        ("model-setup", () => new ModelCheckSetupDialog(ModelCheckConfig.CreateDefault(), [new ModelCheckLinkItem("a", LongLink, true)], Levels, Enumerable.Range(1, 20).Select(i => new PlanViewChoice(i, $"Level {i} Mechanical", "FloorPlan")).ToArray(), "Level 1 - Mechanical Plan - Coordination - Working View")),
        ("model-progress", () => new ModelCheckProgressDialog()),
        ("model-results", () => new ModelCheckResultsDialog(ModelReport(), new ModelCheckStatusStore(), "Reviewer Name", string.Empty, _ => { }, _ => { }, _ => { })),
    ];

    private static AutoTagCategoryRowState[] AutoTagRows() =>
    [
        new(AutoTagCatalog.Get(AutoTagCategory.Ducts), 24, 6,
            [new(1, "M_Duct Size Tag:Standard", "M_Duct Size Tag : Standard", false, 15), new(9, "M_Multi-Category Tag:Standard", "[Multi-Category] M_Multi-Category Tag : Standard", true, 0)], 0, true),
        new(AutoTagCatalog.Get(AutoTagCategory.FlexDucts), 4, 0,
            [new(2, "M_Flex Duct Size Tag:Standard", "M_Flex Duct Size Tag : Standard", false, 2)], 0, true),
        new(AutoTagCatalog.Get(AutoTagCategory.Pipes), 18, 4,
            [new(3, "M_Pipe Size Tag:Standard", "M_Pipe Size Tag : Standard", false, 10)], 0, true),
        new(AutoTagCatalog.Get(AutoTagCategory.FlexPipes), 0, 0, Array.Empty<AutoTagTypeOption>(), -1, false),
        new(AutoTagCatalog.Get(AutoTagCategory.AirTerminals), 32, 2,
            [new(4, "M_Air Terminal Tag:Boxed", "M_Air Terminal Tag : Boxed", false, 20)], 0, true),
        new(AutoTagCatalog.Get(AutoTagCategory.MechanicalEquipment), 6, 0,
            [new(5, "M_Mechanical Equipment Tag:Standard", "M_Mechanical Equipment Tag : Standard", false, 6)], 0, true),
        new(AutoTagCatalog.Get(AutoTagCategory.DuctAccessories), 9, 0,
            [new(6, "M_Duct Accessory Tag:Standard", "M_Duct Accessory Tag : Standard", false, 1)], 0, false),
        new(AutoTagCatalog.Get(AutoTagCategory.PipeAccessories), 5, 0, Array.Empty<AutoTagTypeOption>(), -1, false)
    ];

    private static AutoTagModelSource[] AutoTagModels() =>
    [
        new(AutoTagElementKey.HostLinkInstanceId, "Open model", 18, 22, IsHost: true),
        new(501, LongLink, 42, 50, IsHost: false),
        new(502, "MEP_Riser_Link.rvt", 0, 8, IsHost: false)
    ];

    private static AutoTagCategoryRowState[] AutoTagRowsWithLinks() =>
    [
        new(AutoTagCatalog.Get(AutoTagCategory.Ducts), 30, 4,
            [new(1, "M_Duct Size Tag:Standard", "M_Duct Size Tag : Standard", false, 15)], 0, true,
            new Dictionary<long, int> { [0] = 10, [501] = 20, [502] = 0 }),
        new(AutoTagCatalog.Get(AutoTagCategory.FlexDucts), 6, 0,
            [new(2, "M_Flex Duct Size Tag:Standard", "M_Flex Duct Size Tag : Standard", false, 2)], 0, true,
            new Dictionary<long, int> { [0] = 2, [501] = 4, [502] = 0 }),
        new(AutoTagCatalog.Get(AutoTagCategory.Pipes), 18, 2,
            [new(3, "M_Pipe Size Tag:Standard", "M_Pipe Size Tag : Standard", false, 10)], 0, true,
            new Dictionary<long, int> { [0] = 6, [501] = 12, [502] = 0 }),
        new(AutoTagCatalog.Get(AutoTagCategory.FlexPipes), 0, 0, Array.Empty<AutoTagTypeOption>(), -1, false,
            new Dictionary<long, int>()),
        new(AutoTagCatalog.Get(AutoTagCategory.AirTerminals), 6, 0, Array.Empty<AutoTagTypeOption>(), -1, false,
            new Dictionary<long, int> { [0] = 0, [501] = 6, [502] = 0 }),
        new(AutoTagCatalog.Get(AutoTagCategory.MechanicalEquipment), 0, 0,
            [new(5, "M_Mechanical Equipment Tag:Standard", "M_Mechanical Equipment Tag : Standard", false, 6)], 0, false,
            new Dictionary<long, int>()),
        new(AutoTagCatalog.Get(AutoTagCategory.DuctAccessories), 0, 0,
            [new(6, "M_Duct Accessory Tag:Standard", "M_Duct Accessory Tag : Standard", false, 1)], 0, false,
            new Dictionary<long, int>()),
        new(AutoTagCatalog.Get(AutoTagCategory.PipeAccessories), 0, 0, Array.Empty<AutoTagTypeOption>(), -1, false,
            new Dictionary<long, int>())
    ];

    private static StartHereToolRow[] StartHereRows() =>
    [
        new(StartHereToolId.AutoTag, "Auto Tag", StartHereStatus.Ready,
            "Adds tags in the active view (does not move model elements; one Ctrl+Z undoes).",
            "Ready: 240 ducts and pipes without tag in this view (includes 120 in linked model(s))."),
        new(StartHereToolId.ViewTemplate, "View Template", StartHereStatus.Ready,
            "Creates or updates ACMV_Documentation View Template, ACMV filters, and halftone link overrides on target views.",
            "Ready: 6 target view(s) (will create ACMV_Documentation; 2 loaded link(s) can be toned)."),
        new(StartHereToolId.PdfDwgExport, "PDF/DWG Export", StartHereStatus.NeedsSomething,
            "Only makes files (PDF, DWG, Drawing_Register.csv, CTB_Mapping_Guide.csv); does not change model geometry.",
            "Needs: a sheet."),
        new(StartHereToolId.ClashCheck, "Clash Check", StartHereStatus.Ready,
            "Only makes a clash list and optional CSV (can create 3D view ACMV_Clash when zooming; never moves elements).",
            "Ready: 310 ACMV element(s) and 420 target element(s) across host + 2 loaded link(s)."),
        new(StartHereToolId.ModelCheck, "Model Check", StartHereStatus.NeedsSomething,
            "Only makes a QA issue list and optional CSV (can create 3D view ACMV_ModelCheck when zooming; never edits elements).",
            "Not installed: run AcmvDoc Setup and tick Model Check to add this tool."),
        new(StartHereToolId.MepSchematic, "MEP Schematic", StartHereStatus.NeedsSomething,
            "Creates or updates a 2D Drafting View schematic and check CSVs (does not change 3D model elements).",
            "Ducts are only in linked model MEP_Link.rvt: open that file for the MEP Schematic.")
    ];

    private static MepSystemOption[] Systems() => Enumerable.Range(1, 14)
        .Select(i => new MepSystemOption(new ElementId(i), new MepSystemDescriptor($"k{i}", $"Mechanical Supply Air {i}", "SA", "SupplyAir", i % 2 == 0 ? MepMedium.Piping : MepMedium.Ductwork), i * 10))
        .ToArray();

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
        ClashElementSnapshot Duct(int id, double x) => new(id, $"D-{id}", "HOST", "Host",
            "OST_DuctCurves", "Ducts", "Rectangular", "SA", "Level 1", "600x400", 600,
            new(x, 0, 0, x + 600, 400, 400), true, IsDuctCategory: true);
        var wall = new ClashElementSnapshot(10, "W-10", "arch", LongLink, "OST_Walls", "Walls",
            "Wall", "", "Level 1", "200", 200, new(500, 0, 0, 700, 400, 400), true);
        return ClashEvaluator.Evaluate([Duct(1, 0), Duct(2, 730), Duct(3, 40)], [wall],
            ClashPreChecker.RunPreCheck([], [], [], [], 50),
            new(50, false, ClashScopeKind.WholeModel, "Whole Model", ClashCheckConfig.CreateDefault()), [],
            (a, b) => ClashEvaluator.DefaultBoundingBoxOnlyResolver(a, b) with { Mode = GeometryCheckMode.SolidVerified });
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
