using AcmvDoc.Core.AutoTag;

namespace AcmvDoc.Core.StartHere;

public enum StartHereToolId
{
    AutoTag = 0,
    ViewTemplate = 1,
    PdfDwgExport = 2,
    ClashCheck = 3,
    ModelCheck = 4,
    MepSchematic = 5
}

public enum StartHereStatus
{
    Ready = 0,
    NeedsSomething = 1
}

public sealed record StartHereToolRow(
    StartHereToolId ToolId,
    string ToolName,
    StartHereStatus Status,
    string WhatItChanges,
    string Detail)
{
    public string StatusLabel => Status == StartHereStatus.Ready ? "Ready" : "Needs something";
}

public sealed record StartHereAddInInfo(
    string ComponentName,
    string AssemblyName,
    bool IsInstalled,
    string Version,
    string DllPath);

public sealed record StartHereActiveViewInfo(
    string Name,
    string ViewType,
    int Scale,
    bool CropBoxActive,
    string PhaseName,
    bool IsTemplate,
    bool IsAutoTagSupportedView,
    bool IsSheet);

public sealed record StartHereModelCounts(
    string ModelName,
    bool IsHost,
    bool IsLoaded,
    string LinkStatus,
    bool IsNested,
    IReadOnlyDictionary<AutoTagCategory, int> WholeModelByCategory,
    IReadOnlyDictionary<AutoTagCategory, int> ActiveViewByCategory,
    IReadOnlyDictionary<AutoTagCategory, int> ActiveViewUntaggedByCategory,
    int TargetCategoryElementCount,
    int MechanicalSystemCount,
    int PipingSystemCount)
{
    public int WholeModelAcmvTotal => WholeModelByCategory.Values.Sum();
    public int ActiveViewAcmvTotal => ActiveViewByCategory.Values.Sum();
    public int ActiveViewUntaggedTotal => ActiveViewUntaggedByCategory.Values.Sum();
    public int DuctAndPipeWholeModelTotal =>
        WholeModelByCategory.GetValueOrDefault(AutoTagCategory.Ducts)
        + WholeModelByCategory.GetValueOrDefault(AutoTagCategory.FlexDucts)
        + WholeModelByCategory.GetValueOrDefault(AutoTagCategory.Pipes)
        + WholeModelByCategory.GetValueOrDefault(AutoTagCategory.FlexPipes);
    public int TotalSystems => MechanicalSystemCount + PipingSystemCount;
}

public sealed record StartHereLoadedTagsInfo(
    IReadOnlyDictionary<AutoTagCategory, IReadOnlyList<string>> SpecificTagsByCategory,
    IReadOnlyList<string> MultiCategoryTags)
{
    public bool HasTagFor(AutoTagCategory category) =>
        (SpecificTagsByCategory.TryGetValue(category, out var list) && list.Count > 0)
        || MultiCategoryTags.Count > 0;
}

public sealed record StartHereSnapshot(
    DateTimeOffset CapturedAt,
    string ProjectTitle,
    bool IsFamilyDocument,
    string RevitVersionName,
    string RevitVersionNumber,
    string RevitVersionBuild,
    bool ConfigValid,
    IReadOnlyList<string> ConfigErrors,
    string ViewTemplateName,
    bool ViewTemplateExists,
    int FloorPlanCount,
    int TemplateTargetViewCount,
    int PrintableSheetCount,
    int PlaceholderSheetCount,
    StartHereActiveViewInfo? ActiveView,
    IReadOnlyList<StartHereAddInInfo> AddIns,
    StartHereModelCounts HostCounts,
    IReadOnlyList<StartHereModelCounts> LinkCounts,
    IReadOnlyList<string> NestedLinkNames,
    StartHereLoadedTagsInfo LoadedTags,
    IReadOnlyList<string> RecentCommandLogLines,
    IReadOnlyList<string> ScanWarnings);
