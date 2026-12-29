// Just enough of the Revit-side types for the dialogs to compile and open without Revit.
using AcmvDoc.Core.Schematic;

namespace Autodesk.Revit.DB
{
    public sealed record ElementId(long Value);
}

namespace AcmvDoc.Schematic.Services
{
    public sealed record MepSystemOption(Autodesk.Revit.DB.ElementId SystemId, MepSystemDescriptor Descriptor, int ElementCount)
    {
        public string DisplayLabel => $"[{Descriptor.Medium}] {Descriptor.SystemName} - {Descriptor.SystemClassification} ({ElementCount} elements)";
    }

    public sealed record ElectricalPanelOption(Autodesk.Revit.DB.ElementId PanelId, string DisplayLabel);
}

namespace AcmvDoc.ClashCheck.Services
{
    public sealed record LinkSelectionItem(string LinkUniqueId, string FileName, DateTimeOffset? LastModifiedUtc, bool IsLoaded);
}

namespace AcmvDoc.ModelCheck.Services
{
    public sealed record ModelCheckLinkItem(string LinkUniqueId, string FileName, bool IsLoaded);

    public sealed record PlanViewChoice(long ViewId, string ViewName, string ViewTypeName);
}
