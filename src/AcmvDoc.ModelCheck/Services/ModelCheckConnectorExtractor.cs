using Autodesk.Revit.DB;
using Nice3point.Revit.Extensions;
using AcmvDoc.Core.ModelCheck;

namespace AcmvDoc.ModelCheck.Services;

/// <summary>
/// Extracts world-transformed HVAC and piping connector snapshots from Revit MEP elements.
/// Turns any connector API exception into a Not Checked item rather than swallowing it.
/// </summary>
internal static class ModelCheckConnectorExtractor
{
    public static IReadOnlyList<ConnectorSnapshot> ExtractConnectors(
        Element elem,
        string modelKey,
        Transform transform,
        string modelDisplayName,
        List<ModelCheckNotCheckedItem> notChecked)
    {
        var cm = elem switch
        {
            MEPCurve curve => curve.ConnectorManager,
            FamilyInstance fi => fi.MEPModel?.ConnectorManager,
            _ => null
        };

        if (cm is null)
            return Array.Empty<ConnectorSnapshot>();

        var list = new List<ConnectorSnapshot>();
        foreach (Connector conn in cm.Connectors)
        {
            var idx = conn.Id;
            try
            {
                // Logical and electrical connectors have no position or profile; reading them throws.
                var domain = MapDomain(conn.Domain);
                if (conn.ConnectorType == ConnectorType.Logical
                    || domain is not (ConnectorDomainKind.Hvac or ConnectorDomainKind.Piping))
                {
                    continue;
                }

                var shape = MapShape(conn.Shape);

                var cs = conn.CoordinateSystem;
                var origin = ToVectorMm(transform.OfPoint(cs.Origin));
                var bx = ToUnitVector(transform.OfVector(cs.BasisX));
                var by = ToUnitVector(transform.OfVector(cs.BasisY));
                var bz = ToUnitVector(transform.OfVector(cs.BasisZ));

                var (wMm, hMm, rMm) = ReadConnectorDims(conn, shape);
                var ownSysClass = ReadConnectorSystemClassification(conn);

                string? connModelKey = null;
                long? connElemId = null;
                string? connCatKey = null;
                string? connSysClass = null;
                var connShape = ConnectorShapeKind.Unknown;
                double? connW = null, connH = null, connR = null;

                if (conn.IsConnected)
                {
                    foreach (Connector other in conn.AllRefs)
                    {
                        if (other.ConnectorType == ConnectorType.Logical)
                            continue;
                        var owner = other.Owner;
                        if (owner is null || owner.Id == elem.Id || owner is MEPSystem)
                            continue;

                        connModelKey = modelKey;
                        connElemId = owner.Id.Value;
                        connCatKey = owner.Category is not null
                            ? ((BuiltInCategory)owner.Category.Id.Value).ToString()
                            : "Unknown";
                        connSysClass = ReadConnectorSystemClassification(other);
                        connShape = MapShape(other.Shape);
                        (connW, connH, connR) = ReadConnectorDims(other, connShape);
                        break;
                    }
                }

                list.Add(new ConnectorSnapshot(
                    ConnectorIndex: idx,
                    Domain: domain,
                    Shape: shape,
                    OriginMm: origin,
                    BasisX: bx,
                    BasisY: by,
                    BasisZ: bz,
                    WidthMm: wMm,
                    HeightMm: hMm,
                    RadiusMm: rMm,
                    IsConnected: conn.IsConnected,
                    IsLogical: false,
                    SystemClassification: ownSysClass,
                    ConnectedModelKey: connModelKey,
                    ConnectedElementId: connElemId,
                    ConnectedCategoryKey: connCatKey,
                    ConnectedSystemClassification: connSysClass,
                    ConnectedShape: connShape,
                    ConnectedWidthMm: connW,
                    ConnectedHeightMm: connH,
                    ConnectedRadiusMm: connR));
            }
            catch (Exception ex)
            {
                notChecked.Add(new ModelCheckNotCheckedItem(
                    ModelCheckNotCheckedReason.ExtractionError,
                    null,
                    modelDisplayName,
                    elem.Id.Value,
                    elem.UniqueId,
                    elem.Category?.Name ?? "Unknown",
                    $"Failed to extract connector #{idx} on Element {elem.Id.Value}: {ex.Message}"));
            }
        }

        return list;
    }

    private static (double? WidthMm, double? HeightMm, double? RadiusMm) ReadConnectorDims(Connector conn, ConnectorShapeKind shape)
    {
        if (shape == ConnectorShapeKind.Round)
            return (null, null, Math.Round(conn.Radius.ToMillimeters(), 2));

        if (shape is ConnectorShapeKind.Rectangular or ConnectorShapeKind.Oval)
            return (Math.Round(conn.Width.ToMillimeters(), 2), Math.Round(conn.Height.ToMillimeters(), 2), null);

        return (null, null, null);
    }

    private static string ReadConnectorSystemClassification(Connector conn)
    {
        var sys = conn.MEPSystem;
        if (sys is not null)
        {
            var cls = sys.FindParameter(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM)?.AsString();
            if (!string.IsNullOrWhiteSpace(cls))
                return cls.Trim();
        }

        // Only family connectors carry their own system type; on ducts and pipes the property throws.
        if (conn.Owner is not FamilyInstance)
            return string.Empty;

        return conn.Domain switch
        {
            Domain.DomainHvac => FormatSystemTypeName(conn.DuctSystemType.ToString()),
            Domain.DomainPiping => FormatSystemTypeName(conn.PipeSystemType.ToString()),
            _ => string.Empty
        };
    }

    private static string FormatSystemTypeName(string enumName) => enumName switch
    {
        "SupplyAir" => "Supply Air",
        "ReturnAir" => "Return Air",
        "ExhaustAir" => "Exhaust Air",
        "SupplyHydronic" => "Hydronic Supply",
        "ReturnHydronic" => "Hydronic Return",
        "UndefinedSystemType" or "OtherAir" or "OtherPipe" or "Global" or "Fitting" => "Undefined",
        _ => enumName
    };

    private static ConnectorDomainKind MapDomain(Domain d) => d switch
    {
        Domain.DomainHvac => ConnectorDomainKind.Hvac,
        Domain.DomainPiping => ConnectorDomainKind.Piping,
        Domain.DomainElectrical => ConnectorDomainKind.Electrical,
        _ => ConnectorDomainKind.Other
    };

    private static ConnectorShapeKind MapShape(ConnectorProfileType p) => p switch
    {
        ConnectorProfileType.Round => ConnectorShapeKind.Round,
        ConnectorProfileType.Rectangular => ConnectorShapeKind.Rectangular,
        ConnectorProfileType.Oval => ConnectorShapeKind.Oval,
        _ => ConnectorShapeKind.Unknown
    };

    private static Vector3Mm ToVectorMm(XYZ pt) =>
        new(pt.X.ToMillimeters(), pt.Y.ToMillimeters(), pt.Z.ToMillimeters());

    private static Vector3Mm ToUnitVector(XYZ v) => new(v.X, v.Y, v.Z);
}
