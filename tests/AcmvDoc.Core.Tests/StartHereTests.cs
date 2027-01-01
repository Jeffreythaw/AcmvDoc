using AcmvDoc.Core.AutoTag;
using AcmvDoc.Core.StartHere;
using Xunit;

namespace AcmvDoc.Core.Tests;

public sealed class StartHereTests
{
    private static StartHereModelCounts MakeModel(
        string name,
        bool isHost,
        bool isLoaded = true,
        Dictionary<AutoTagCategory, int>? whole = null,
        Dictionary<AutoTagCategory, int>? active = null,
        Dictionary<AutoTagCategory, int>? untagged = null,
        int targetCount = 50,
        int mechSystems = 2,
        int pipeSystems = 1) =>
        new(
            ModelName: name,
            IsHost: isHost,
            IsLoaded: isLoaded,
            LinkStatus: isHost ? "Host" : (isLoaded ? "Loaded" : "Unloaded"),
            IsNested: false,
            WholeModelByCategory: whole ?? new Dictionary<AutoTagCategory, int>(),
            ActiveViewByCategory: active ?? new Dictionary<AutoTagCategory, int>(),
            ActiveViewUntaggedByCategory: untagged ?? new Dictionary<AutoTagCategory, int>(),
            TargetCategoryElementCount: targetCount,
            MechanicalSystemCount: mechSystems,
            PipingSystemCount: pipeSystems);

    private static StartHereAddInInfo[] AllAddInsInstalled() =>
    [
        new("Documentation & Export", StartHereEvaluator.RevitAssembly, true, "0.4.0", @"C:\Users\alice\AppData\Roaming\Autodesk\Revit\Addins\2026\AcmvDoc\AcmvDoc.Revit.dll"),
        new("Clash Check", StartHereEvaluator.ClashCheckAssembly, true, "0.4.0", @"C:\Users\alice\AppData\Roaming\Autodesk\Revit\Addins\2026\AcmvDoc\AcmvDoc.ClashCheck.dll"),
        new("Model Check", StartHereEvaluator.ModelCheckAssembly, true, "0.4.0", @"C:\Users\alice\AppData\Roaming\Autodesk\Revit\Addins\2026\AcmvDoc\AcmvDoc.ModelCheck.dll"),
        new("Schematic", StartHereEvaluator.SchematicAssembly, true, "0.4.0", @"C:\Users\alice\AppData\Roaming\Autodesk\Revit\Addins\2026\AcmvDoc\AcmvDoc.Schematic.dll")
    ];

    private static StartHereLoadedTagsInfo LoadedTags(params AutoTagCategory[] categories)
    {
        var dict = new Dictionary<AutoTagCategory, IReadOnlyList<string>>();
        foreach (var c in categories)
            dict[c] = [$"M_{c} Tag : Standard"];
        return new StartHereLoadedTagsInfo(dict, Array.Empty<string>());
    }

    private static StartHereSnapshot BaseSnapshot(
        StartHereActiveViewInfo? activeView = null,
        StartHereModelCounts? host = null,
        IReadOnlyList<StartHereModelCounts>? links = null,
        StartHereLoadedTagsInfo? tags = null,
        IReadOnlyList<StartHereAddInInfo>? addIns = null,
        int printableSheets = 4,
        int floorPlans = 2,
        int targetViews = 3,
        bool templateExists = false,
        bool isFamily = false,
        bool configValid = true,
        IReadOnlyList<string>? logLines = null) =>
        new(
            CapturedAt: new DateTimeOffset(2026, 10, 15, 14, 30, 0, TimeSpan.FromHours(8)),
            ProjectTitle: "Hospital_MEP_L1.rvt",
            IsFamilyDocument: isFamily,
            RevitVersionName: "Autodesk Revit 2026",
            RevitVersionNumber: "2026",
            RevitVersionBuild: "26.4.10.0",
            ConfigValid: configValid,
            ConfigErrors: configValid ? [] : ["Invalid JSON"],
            ViewTemplateName: "ACMV_Documentation",
            ViewTemplateExists: templateExists,
            FloorPlanCount: floorPlans,
            TemplateTargetViewCount: targetViews,
            PrintableSheetCount: printableSheets,
            PlaceholderSheetCount: 0,
            ActiveView: activeView ?? new StartHereActiveViewInfo("Level 1 Mechanical", "FloorPlan", 100, true, "New Construction", false, true, false),
            AddIns: addIns ?? AllAddInsInstalled(),
            HostCounts: host ?? MakeModel(
                "Open model",
                isHost: true,
                whole: new() { [AutoTagCategory.Ducts] = 160, [AutoTagCategory.Pipes] = 80 },
                active: new() { [AutoTagCategory.Ducts] = 160, [AutoTagCategory.Pipes] = 80 },
                untagged: new() { [AutoTagCategory.Ducts] = 160, [AutoTagCategory.Pipes] = 80 }),
            LinkCounts: links ?? Array.Empty<StartHereModelCounts>(),
            NestedLinkNames: Array.Empty<string>(),
            LoadedTags: tags ?? LoadedTags(AutoTagCategory.Ducts, AutoTagCategory.Pipes),
            RecentCommandLogLines: logLines ?? Array.Empty<string>(),
            ScanWarnings: Array.Empty<string>());

    [Fact]
    public void Evaluator_ReadyProject_AllSixToolsReadyWithPlainDescriptions()
    {
        var snapshot = BaseSnapshot();
        var rows = StartHereEvaluator.Evaluate(snapshot);

        Assert.Equal(6, rows.Count);
        Assert.All(rows, r => Assert.Equal(StartHereStatus.Ready, r.Status));

        var autoTag = rows.Single(r => r.ToolId == StartHereToolId.AutoTag);
        Assert.Contains("240 ducts and pipes without tag in this view", autoTag.Detail);

        var export = rows.Single(r => r.ToolId == StartHereToolId.PdfDwgExport);
        Assert.Contains("Only makes files", export.WhatItChanges);

        var clash = rows.Single(r => r.ToolId == StartHereToolId.ClashCheck);
        Assert.Contains("Only makes a clash list", clash.WhatItChanges);

        var modelCheck = rows.Single(r => r.ToolId == StartHereToolId.ModelCheck);
        Assert.Contains("Only makes a QA issue list", modelCheck.WhatItChanges);
    }

    [Fact]
    public void Evaluator_MissingPrerequisites_ReportsExactReasonPerTool()
    {
        var link = MakeModel(
            "MEP_Link_X.rvt",
            isHost: false,
            isLoaded: true,
            whole: new() { [AutoTagCategory.Ducts] = 45 },
            active: new() { [AutoTagCategory.Ducts] = 45 },
            untagged: new() { [AutoTagCategory.Ducts] = 45 },
            targetCount: 0,
            mechSystems: 3,
            pipeSystems: 0);

        var host = MakeModel("Open model", isHost: true, targetCount: 10, mechSystems: 0, pipeSystems: 0);

        // 1. Wrong view type (3D), no sheets, no duct tag loaded, ducts only in link
        var snapshot = BaseSnapshot(
            activeView: new StartHereActiveViewInfo("{3D}", "ThreeD", 100, false, "New Construction", false, false, false),
            host: host,
            links: [link],
            tags: new StartHereLoadedTagsInfo(new Dictionary<AutoTagCategory, IReadOnlyList<string>>(), []),
            printableSheets: 0);

        var rows = StartHereEvaluator.Evaluate(snapshot);

        var autoTag = rows.Single(r => r.ToolId == StartHereToolId.AutoTag);
        Assert.Equal(StartHereStatus.NeedsSomething, autoTag.Status);
        Assert.Contains("open a floor plan", autoTag.Detail);

        var export = rows.Single(r => r.ToolId == StartHereToolId.PdfDwgExport);
        Assert.Equal(StartHereStatus.NeedsSomething, export.Status);
        Assert.Contains("Needs: a sheet", export.Detail);

        var schematic = rows.Single(r => r.ToolId == StartHereToolId.MepSchematic);
        Assert.Equal(StartHereStatus.NeedsSomething, schematic.Status);
        Assert.Contains("Ducts are only in linked model MEP_Link_X.rvt", schematic.Detail);

        // 2. Floor plan open, but missing duct tag family
        var snapshotNoTag = snapshot with
        {
            ActiveView = new StartHereActiveViewInfo("Level 1", "FloorPlan", 100, true, "New Construction", false, true, false)
        };
        var autoTagNoFam = StartHereEvaluator.Evaluate(snapshotNoTag).Single(r => r.ToolId == StartHereToolId.AutoTag);
        Assert.Equal(StartHereStatus.NeedsSomething, autoTagNoFam.Status);
        Assert.Contains("duct tag family", autoTagNoFam.Detail);
        Assert.Contains("Insert > Load Family > Annotations", autoTagNoFam.Detail);
    }

    [Fact]
    public void Evaluator_UninstalledOptionalAddIns_ReportsNotInstalledAccurately()
    {
        var onlyDocInstalled = new StartHereAddInInfo[]
        {
            new("Documentation & Export", StartHereEvaluator.RevitAssembly, true, "0.4.0", @"C:\Users\bob\AppData\Roaming\Autodesk\Revit\Addins\2026\AcmvDoc\AcmvDoc.Revit.dll"),
            new("Clash Check", StartHereEvaluator.ClashCheckAssembly, false, string.Empty, string.Empty),
            new("Model Check", StartHereEvaluator.ModelCheckAssembly, false, string.Empty, string.Empty),
            new("Schematic", StartHereEvaluator.SchematicAssembly, false, string.Empty, string.Empty)
        };

        var rows = StartHereEvaluator.Evaluate(BaseSnapshot(addIns: onlyDocInstalled));

        Assert.Equal(StartHereStatus.Ready, rows.Single(r => r.ToolId == StartHereToolId.AutoTag).Status);
        Assert.Equal(StartHereStatus.Ready, rows.Single(r => r.ToolId == StartHereToolId.ViewTemplate).Status);
        Assert.Equal(StartHereStatus.Ready, rows.Single(r => r.ToolId == StartHereToolId.PdfDwgExport).Status);

        foreach (var id in new[] { StartHereToolId.ClashCheck, StartHereToolId.ModelCheck, StartHereToolId.MepSchematic })
        {
            var row = rows.Single(r => r.ToolId == id);
            Assert.Equal(StartHereStatus.NeedsSomething, row.Status);
            Assert.Contains("Not installed", row.Detail);
        }
    }

    [Fact]
    public void ReportFormatter_SanitizesUserProfileAndProjectPathAndKeepsViewAndLinkNames()
    {
        var logLines = Enumerable.Range(1, 250)
            .Select(i => $@"2026-10-15 10:00:{i % 60:00}  Line {i}: C:\Users\alice\Documents\SecretProject\Hospital_MEP_L1.rvt")
            .ToList();

        var link = MakeModel("Arch_Link_TowerA.rvt", isHost: false, isLoaded: false, targetCount: 0, mechSystems: 0, pipeSystems: 0);
        var snapshot = BaseSnapshot(links: [link], logLines: logLines);
        var rows = StartHereEvaluator.Evaluate(snapshot);

        var text = StartHereReportFormatter.FormatReport(
            snapshot,
            rows,
            userProfilePath: @"C:\Users\alice",
            projectFullPath: @"C:\Users\alice\Documents\SecretProject\Hospital_MEP_L1.rvt");

        Assert.DoesNotContain("alice", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SecretProject", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%", text);
        Assert.Contains("Level 1 Mechanical", text);
        Assert.Contains("Arch_Link_TowerA.rvt", text);
        Assert.Contains("nothing is sent anywhere", text);
        Assert.Contains("26.4.10.0", text);
        // Only last 200 lines of log kept (line 51..250 present, line 50 absent)
        Assert.DoesNotContain("Line 50:", text);
        Assert.Contains("Line 51:", text);
        Assert.Contains("Line 250:", text);
    }

    [Fact]
    public void ReportFormatter_ResolveReportDirectory_FallsBackDesktopToDocumentsToAppData()
    {
        var desktop = "/fake/desktop";
        var docs = "/fake/documents";
        var appData = "/fake/appdata/AcmvDoc";

        Assert.Equal(desktop, StartHereReportFormatter.ResolveReportDirectory(desktop, docs, appData, _ => true));
        Assert.Equal(docs, StartHereReportFormatter.ResolveReportDirectory(desktop, docs, appData, p => p != desktop));
        Assert.Equal(appData, StartHereReportFormatter.ResolveReportDirectory(desktop, docs, appData, p => p == appData));
        Assert.Equal("ACMV_Report_20261015_143000.txt", StartHereReportFormatter.BuildFileName(new DateTimeOffset(2026, 10, 15, 14, 30, 0, TimeSpan.FromHours(8))));
    }
}
