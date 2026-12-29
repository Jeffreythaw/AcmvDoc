using AcmvDoc.Core.Models;

namespace AcmvDoc.Core.Schematic;

public enum MepMedium
{
    Unknown = 0,
    Piping = 1,
    Ductwork = 2,
    Electrical = 3,
    Bms = 4
}

public enum MepConnectorDirection
{
    Unknown = 0,
    In = 1,
    Out = 2,
    Bidirectional = 3
}

public enum SchematicElementRole
{
    Conduit = 0,
    Fitting = 1,
    DeviceOrEquipment = 2
}

public enum SchematicSymbolKind
{
    GenericBox = 0,
    Equipment = 1,
    Pump = 2,
    Fan = 3,
    Valve = 4,
    Damper = 5,
    AirTerminal = 6,
    Sprinkler = 7,
    PlumbingFixture = 8,
    Junction = 9,
    OpenEnd = 10,
    Panel = 11,
    ElectricalLoad = 12,
    Controller = 13,
    BmsPoint = 14
}

public enum SchematicDiagnosticIssueType
{
    UnconnectedConnector = 0,
    UnknownSystem = 1
}

public sealed record MepSystemDescriptor(
    string SystemKey,
    string SystemName,
    string SystemAbbreviation,
    string SystemClassification,
    MepMedium Medium,
    RgbColor? RevitLineColorRgb = null,
    int? RevitLineWeight = null);

public sealed record SchematicResolvedLineStyle(
    string StyleKey,
    string LineSubCategoryName,
    string DisplayName,
    RgbColor Rgb,
    int LineWeight,
    bool IsFromConfig,
    bool PreferLowerLane);

public sealed record MepConnectorSnapshot(
    int ConnectorId,
    long OwnerElementId,
    MepMedium Medium,
    bool IsConnected,
    IReadOnlyList<long> ConnectedElementIds,
    double XMm,
    double YMm,
    double ZMm,
    string? SizeDisplay,
    string? FlowDisplay,
    double? FlowNumeric,
    string? SystemName,
    string? SystemAbbreviation,
    string? SystemClassification)
{
    public MepConnectorDirection Direction { get; init; } = MepConnectorDirection.Unknown;
}

public sealed record MepModelElementSnapshot(
    long ElementId,
    string CategoryName,
    string BuiltInCategoryName,
    string FamilyAndType,
    string? PartTypeName,
    string? Mark,
    MepMedium Medium,
    SchematicElementRole ElementRole,
    string? SystemName,
    string? SystemAbbreviation,
    string? SystemClassification,
    string? LevelName,
    double? LevelElevationMm,
    string? SizeDisplay,
    string? FlowDisplay,
    double? FlowNumeric,
    string? FlowUnitLabel,
    string? SlopeDisplay,
    double XMm,
    double YMm,
    double ZMm,
    double StartZMm,
    double EndZMm,
    IReadOnlyList<MepConnectorSnapshot> Connectors)
{
    public double HorizontalLengthMm { get; init; }
}

public sealed record SchematicDiagnosticIssue(
    long ElementId,
    SchematicDiagnosticIssueType IssueType,
    string Category,
    string FamilyAndType,
    string Mark,
    string LevelName,
    string SystemName,
    string Details);

public sealed record SchematicGraphOptions(
    bool GroupRepeatedTerminals = true);

public sealed record SchematicGraphNode(
    string NodeId,
    long SourceElementId,
    SchematicSymbolKind SymbolKind,
    MepMedium Medium,
    string SystemKey,
    string SystemDisplayName,
    string Mark,
    string CategoryName,
    string FamilyAndType,
    string LevelName,
    double? LevelElevationMm,
    string? FlowDisplay,
    double? FlowNumeric,
    string? FlowUnitLabel,
    double SortXMm,
    double SortYMm,
    double SortZMm,
    int GroupedCount = 1,
    IReadOnlyList<long>? GroupedElementIds = null,
    bool IsSynthetic = false);

public sealed record SchematicGraphEdge(
    string EdgeId,
    string FromNodeId,
    string ToNodeId,
    MepMedium Medium,
    string SystemKey,
    string SystemDisplayName,
    string? SizeDisplay,
    string? FlowDisplay,
    string? SlopeDisplay,
    bool IsDrainSystem,
    bool IsRiser,
    IReadOnlyList<long> SourceElementIds)
{
    public string? CustomCallout { get; init; }
}

public sealed record SchematicLevelInfo(
    string LevelName,
    double? ElevationMm,
    int BandIndex);

public sealed record MepSchematicGraph(
    IReadOnlyList<SchematicGraphNode> Nodes,
    IReadOnlyList<SchematicGraphEdge> Edges,
    IReadOnlyList<SchematicLevelInfo> Levels,
    IReadOnlyList<SchematicDiagnosticIssue> Diagnostics,
    IReadOnlyDictionary<string, MepSystemDescriptor> Systems)
{
    public bool IsEmpty => Nodes.Count == 0 && Edges.Count == 0;
}

public sealed record SchematicPointMm(double XMm, double YMm);

public sealed record SchematicRectMm(double LeftMm, double BottomMm, double RightMm, double TopMm)
{
    public double WidthMm => RightMm - LeftMm;
    public double HeightMm => TopMm - BottomMm;
    public double CenterXMm => (LeftMm + RightMm) * 0.5;
    public double CenterYMm => (BottomMm + TopMm) * 0.5;

    public bool Intersects(SchematicRectMm other, double toleranceMm = 0.001)
    {
        return LeftMm < other.RightMm - toleranceMm
            && RightMm > other.LeftMm + toleranceMm
            && BottomMm < other.TopMm - toleranceMm
            && TopMm > other.BottomMm + toleranceMm;
    }
}

public sealed record SchematicLineSegment(
    SchematicPointMm Start,
    SchematicPointMm End,
    string StyleKey,
    string SourceRef);

public sealed record SchematicArcPrimitive(
    SchematicPointMm Center,
    double RadiusMm,
    double StartAngleRad,
    double EndAngleRad,
    string StyleKey,
    string SourceRef);

public sealed record SchematicFilledRegionPrimitive(
    IReadOnlyList<SchematicPointMm> BoundaryLoop,
    string StyleKey,
    string SourceRef);

public sealed record SchematicTextPrimitive(
    SchematicPointMm Position,
    string Text,
    double HeightMm,
    bool IsBold,
    string SourceRef);

public sealed record PlacedSchematicNode(
    SchematicGraphNode Node,
    SchematicRectMm Bounds,
    int LevelBandIndex);

public sealed record SchematicLevelBand(
    SchematicLevelInfo Level,
    double BottomYMm,
    double TopYMm,
    double UpperLaneTopYMm,
    double EquipmentCenterYMm,
    double LowerLaneBottomYMm);

public sealed record SchematicLayoutOptions(
    bool MarkIncomplete = false,
    IReadOnlySet<long>? BrokenElementIds = null,
    string? CoordinationDisclaimer = null);

public sealed record MepSchematicLayout(
    string Title,
    IReadOnlyDictionary<string, SchematicResolvedLineStyle> LineStyles,
    IReadOnlyList<SchematicResolvedLineStyle> LegendStyles,
    IReadOnlyList<SchematicLevelBand> LevelBands,
    IReadOnlyList<PlacedSchematicNode> PlacedNodes,
    IReadOnlyList<SchematicLineSegment> Lines,
    IReadOnlyList<SchematicArcPrimitive> Arcs,
    IReadOnlyList<SchematicFilledRegionPrimitive> FilledRegions,
    IReadOnlyList<SchematicTextPrimitive> Texts,
    double TotalWidthMm,
    double TotalHeightMm)
{
    public bool IsEmpty => PlacedNodes.Count == 0 && Lines.Count == 0 && Arcs.Count == 0;
}
