using AcmvDoc.ClashCheck.Services;
using AcmvDoc.ClashCheck.UI;
using AcmvDoc.Core.ClashCheck;
using AcmvDoc.Core.Models;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace AcmvDoc.ClashCheck.Commands;

internal sealed class ClashResultsSession(Document document) : IExternalEventHandler
{
    private static ClashResultsSession? _current;
    private ExternalEvent? _event;
    private ClashResultsDialog? _window;
    private Action? _pending;
    private UIDocument? _active;

    public static void Close(Document? closing = null)
    {
        if (_current is { } session && (closing is null || session.DocumentMatches(closing)))
            session._window?.Close();
    }

    private bool DocumentMatches(Document doc) => document.Equals(doc);

    public void Show(ClashCheckReport report, ClashStatusStore store, string user, string folder,
        ClashCheckConfig config, IntPtr owner)
    {
        Close();
        _event = ExternalEvent.Create(this);
        try
        {
            _window = new ClashResultsDialog(report, store, user, folder, (region, a, b) =>
            {
                var (_, message) = ClashViewIsolator.IsolateAndZoom(_active!, region,
                    config.ClashViewName, config.SectionBoxPaddingMm, a, b);
                _window!.ShowMessage(message);
            }, updated => ClashStatusStorageService.Save(document, store, updated), Request);
            _window.FormClosed += (_, _) => Release();
            _window.ShowMessage("Report only — no model elements were moved. Double-click any row to zoom in 3D view " + config.ClashViewName + ".");
            _current = this;
            _window.Show(new Owner(owner));
        }
        catch
        {
            _window?.Dispose();
            Release();
            throw;
        }
    }

    private sealed class Owner(IntPtr handle) : IWin32Window
    {
        public IntPtr Handle => handle;
    }

    private void Release()
    {
        if (_current == this) _current = null;
        _pending = null;
        _event?.Dispose();
        _event = null;
        _window = null;
    }

    private void Request(Action action)
    {
        if (_window is null || _event is null || _pending != null) return;
        try
        {
            _pending = action;
            if (_event.Raise() != ExternalEventRequest.Accepted)
                throw new InvalidOperationException("Revit is busy. Try again.");
            _window.Enabled = false;
        }
        catch (Exception ex)
        {
            _pending = null;
            _window.ShowMessage(ex.Message);
        }
    }

    public string GetName() => "ACMV Clash Check results";

    public void Execute(UIApplication app)
    {
        if (_window is null || _pending is null || _current != this) return;
        try
        {
            _active = app.ActiveUIDocument;
            if (!document.IsValidObject || _active is null || !DocumentMatches(_active.Document))
                throw new InvalidOperationException("Switch back to the checked project first.");
            _pending();
        }
        catch (Exception ex)
        {
            _window?.ShowMessage(ex.Message);
        }
        finally
        {
            _active = null;
            _pending = null;
            if (_window != null) _window.Enabled = true;
        }
    }
}
