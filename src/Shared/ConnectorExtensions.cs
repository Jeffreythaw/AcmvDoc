using Autodesk.Revit.DB;

namespace AcmvDoc;

internal static class ConnectorExtensions
{
    /// <summary>
    /// True for end, curve and surface connectors, the types Revit groups as <see cref="ConnectorType.Physical"/>.
    /// Check this first: IsConnected, Origin and CoordinateSystem throw on logical and other non-physical connectors.
    /// </summary>
    public static bool IsPhysical(this Connector connector) =>
        (connector.ConnectorType & ConnectorType.Physical) != 0;
}
