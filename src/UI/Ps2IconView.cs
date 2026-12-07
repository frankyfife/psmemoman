using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using MemcardManager.Core;

namespace MemcardManager.UI;

/// <summary>
/// Interactive, live rendered view of a PS2 3D icon: plays the morph animation, spins slowly like the
/// PS2 browser, drag with the mouse to rotate, wheel to zoom, double-click to reset.
/// </summary>
public sealed class Ps2IconView : Control
{
    const double DefaultYaw = -0.35, DefaultPitch = 0.18, SpinSpeed = 0.7; // rad/s

    readonly Ps2IconModel _model;
    readonly IconSys? _sys;
    readonly IconRenderer.View _view = new() { FitSphere = true, Supersample = 2 };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 16 };
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly double _cycle;
    double _lastTick;
    Bitmap? _bmp;
    bool _dragging;
    Point _dragStart;
    double _dragYaw, _dragPitch;

    /// <summary>Slow automatic rotation (paused while dragging).</summary>
    public bool AutoSpin { get; set; } = true;

    public Ps2IconView(Ps2IconModel model, IconSys? sys)
    {
        _model = model;
        _sys = sys;
        _cycle = IconRenderer.CycleSeconds(model);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Back;
        Cursor = Cursors.SizeAll;
        ResetView();
        _timer.Tick += (_, _) => Advance();
        _timer.Start();
    }

    public void ResetView()
    {
        _view.Yaw = DefaultYaw;
        _view.Pitch = DefaultPitch;
        _view.Zoom = 1f;
        Invalidate();
    }

    void Advance()
    {
        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Min(0.1, now - _lastTick);
        _lastTick = now;
        if (AutoSpin && !_dragging) _view.Yaw += dt * SpinSpeed;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        int size = Math.Min(ClientSize.Width, ClientSize.Height);
        if (size < 8) return;
        double phase = 0;
        if (_model.Shapes > 1 && _cycle > 0)
            phase = (_clock.Elapsed.TotalSeconds / _cycle % 1.0) * _model.Shapes;
        int[] px;
        try { px = IconRenderer.RenderPs2Frame(_model, _sys, phase, size, _view); }
        catch { return; }
        if (_bmp == null || _bmp.Width != size)
        {
            _bmp?.Dispose();
            _bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        }
        var bd = _bmp.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < size; y++) Marshal.Copy(px, y * size, bd.Scan0 + y * bd.Stride, size);
        }
        finally { _bmp.UnlockBits(bd); }
        e.Graphics.DrawImageUnscaled(_bmp, (ClientSize.Width - size) / 2, (ClientSize.Height - size) / 2);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _dragStart = e.Location;
        _dragYaw = _view.Yaw;
        _dragPitch = _view.Pitch;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        double perPixel = Math.PI / Math.Max(1, Math.Min(ClientSize.Width, ClientSize.Height));
        _view.Yaw = _dragYaw - (e.X - _dragStart.X) * perPixel;
        _view.Pitch = Math.Clamp(_dragPitch + (e.Y - _dragStart.Y) * perPixel, -1.45, 1.45);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = false;
        Capture = false;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _view.Zoom = Math.Clamp(_view.Zoom * (e.Delta > 0 ? 1.1f : 1 / 1.1f), 0.5f, 3f);
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        ResetView();
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        Focus(); // so the mouse wheel reaches the view
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _bmp?.Dispose();
        }
        base.Dispose(disposing);
    }
}
