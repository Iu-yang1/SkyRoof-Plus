using System;
using System.Windows.Forms;

namespace SkyRoof.SSTV;

public sealed partial class SstvTxToneReference
{
    private int? dragStartX;
    private ToolTip? tuningTip;

    public event Action<int>? TuneDeltaRequested;

    public void EnableTuning(string hint)
    {
        Cursor = Cursors.SizeWE;
        TabStop = true;
        AccessibleDescription = hint;
        tuningTip ??= new ToolTip();
        tuningTip.SetToolTip(this, hint);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (TuneDeltaRequested is null || e.Button != MouseButtons.Left) return;
        Focus();
        dragStartX = e.X;
        Capture = true;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (dragStartX is not int start || e.Button != MouseButtons.Left) return;
        dragStartX = null;
        Capture = false;
        int hz = SstvToneSpectrum.DragCorrectionHz(e.X - start, ClientSize.Width - 10);
        if (hz != 0) TuneDeltaRequested?.Invoke(hz);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) dragStartX = null;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Delta != 0)
            TuneDeltaRequested?.Invoke(Math.Sign(e.Delta) * ((ModifierKeys & Keys.Shift) != 0 ? 1 : 5));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tuningTip?.Dispose();
        base.Dispose(disposing);
    }
}
