using MemcardManager.Core;

namespace MemcardManager.UI;

/// <summary>
/// Owner drawn hex view/editor (overwrite mode): offset · 16 hex bytes · ASCII.
/// Bytes changed against the original are highlighted, as are bytes that differ from a comparison buffer.
/// </summary>
public sealed class HexView : Control
{
    public const int BytesPerRow = 16;

    byte[] _data = Array.Empty<byte>();
    byte[] _original = Array.Empty<byte>();
    byte[]? _compare;
    readonly Stack<(int Offset, byte Old)> _undo = new();
    readonly VScrollBar _scroll = new() { Dock = DockStyle.Right };
    readonly Font _font = new("Consolas", 10.5f);
    int _cursor, _top, _hlOff = -1, _hlLen;
    bool _lowNibble, _asciiPane;
    int _cw, _lh; // char width, line height

    public event EventHandler? CursorMoved;
    public event EventHandler? DataChanged;

    public bool ReadOnly { get; set; }
    public byte[] Data => _data;
    public bool IsModified => !_data.AsSpan().SequenceEqual(_original);
    public int ChangedBytes { get { int n = 0; for (int i = 0; i < _data.Length; i++) if (_data[i] != _original[i]) n++; return n; } }
    public bool CanUndo => _undo.Count > 0;

    public HexView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                 ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Row;
        ForeColor = Theme.Text;
        Controls.Add(_scroll);
        Theme.DarkScrollbars(_scroll);
        _scroll.ValueChanged += (_, _) => { _top = _scroll.Value; Invalidate(); };
        var sz = TextRenderer.MeasureText("0000000000", _font, Size.Empty, TextFormatFlags.NoPadding);
        _cw = Math.Max(1, sz.Width / 10);
        _lh = sz.Height + Dpi.S(3);
        Cursor = Cursors.IBeam;
    }

    public void SetData(byte[] data)
    {
        _data = (byte[])data.Clone();
        _original = (byte[])data.Clone();
        _undo.Clear();
        _cursor = 0;
        _lowNibble = false;
        UpdateScroll();
        Invalidate();
        CursorMoved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Comparison buffer (null = off). Differing bytes are marked.</summary>
    public void SetCompare(byte[]? other)
    {
        _compare = other;
        Invalidate();
    }

    public byte[]? CompareData => _compare;

    /// <summary>Default marker for bytes that differ from the comparison: bright orange, clearly visible on dark rows.</summary>
    public static readonly Color DefaultDiffColor = Color.FromArgb(255, 150, 40);
    Color _diffColor = DefaultDiffColor, _diffText = Color.Black;

    /// <summary>Opaque fill for differing bytes; the text on it switches to black or white for contrast.</summary>
    public Color DiffColor
    {
        get => _diffColor;
        set
        {
            _diffColor = Color.FromArgb(255, value);
            double lum = (0.299 * value.R + 0.587 * value.G + 0.114 * value.B) / 255.0;
            _diffText = lum > 0.55 ? Color.Black : Color.White;
            Invalidate();
        }
    }

    public int Rows => Math.Max(1, Bin.DivUp(_data.Length, BytesPerRow));
    int VisibleRows => Math.Max(1, ClientSize.Height / _lh);

    public int CursorOffset
    {
        get => _cursor;
        set
        {
            _cursor = Math.Clamp(value, 0, Math.Max(0, _data.Length - 1));
            _lowNibble = false;
            EnsureVisible();
            Invalidate();
            CursorMoved?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Highlight(int offset, int length)
    {
        _hlOff = offset;
        _hlLen = length;
        Invalidate();
    }

    void UpdateScroll()
    {
        _scroll.Minimum = 0;
        _scroll.Maximum = Math.Max(0, Rows - 1);
        _scroll.LargeChange = VisibleRows;
        _scroll.SmallChange = 1;
        _scroll.Enabled = Rows > VisibleRows;
        int max = Math.Max(0, Rows - VisibleRows);
        if (_top > max) _top = max;
        if (_scroll.Value != _top) _scroll.Value = Math.Clamp(_top, _scroll.Minimum, Math.Max(_scroll.Minimum, _scroll.Maximum));
    }

    void EnsureVisible()
    {
        int row = _cursor / BytesPerRow;
        if (row < _top) _top = row;
        else if (row >= _top + VisibleRows) _top = row - VisibleRows + 1;
        _top = Math.Clamp(_top, 0, Math.Max(0, Rows - VisibleRows));
        UpdateScroll();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateScroll();
    }

    // layout (in characters): "00000000  " + 16 * "00 " + 1 extra gap + "  " + 16 ascii
    int HexX(int col) => Dpi.S(8) + _cw * (10 + col * 3 + (col >= 8 ? 1 : 0));
    int AsciiX(int col) => Dpi.S(8) + _cw * (10 + BytesPerRow * 3 + 1 + 2) + _cw * col;

    /// <summary>Width needed to show a full row without clipping.</summary>
    public int PreferredContentWidth => AsciiX(BytesPerRow) + Dpi.S(12) + SystemInformation.VerticalScrollBarWidth;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Theme.Row);
        if (_data.Length == 0)
        {
            TextRenderer.DrawText(g, L.T("(leere Datei)", "(empty file)"), Theme.Normal, ClientRectangle, Theme.Dim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        using var curBrush = new SolidBrush(Focused ? Theme.SelectedFocus : Theme.Selected);
        using var curPen = new Pen(Theme.Accent);
        using var hlBrush = new SolidBrush(Color.FromArgb(90, 76, 141, 255));
        using var diffBrush = new SolidBrush(_diffColor);
        int rows = Math.Min(VisibleRows + 1, Rows - _top);
        for (int r = 0; r < rows; r++)
        {
            int row = _top + r;
            int y = r * _lh + Dpi.S(2);
            int baseOff = row * BytesPerRow;
            if (row % 2 == 1)
            {
                using var alt = new SolidBrush(Theme.RowAlt);
                g.FillRectangle(alt, 0, y - Dpi.S(1), ClientSize.Width, _lh);
            }
            TextRenderer.DrawText(g, baseOff.ToString("X8"), _font, new Point(Dpi.S(8), y), Theme.Dim, flags);
            for (int c = 0; c < BytesPerRow; c++)
            {
                int off = baseOff + c;
                if (off >= _data.Length) break;
                byte v = _data[off];
                var hexRect = new Rectangle(HexX(c) - Dpi.S(1), y - Dpi.S(1), _cw * 2 + Dpi.S(2), _lh);
                var ascRect = new Rectangle(AsciiX(c), y - Dpi.S(1), _cw, _lh);
                bool diff = _compare != null && (off >= _compare.Length || _compare[off] != v);
                if (diff) { g.FillRectangle(diffBrush, hexRect); g.FillRectangle(diffBrush, ascRect); }
                if (_hlOff >= 0 && off >= _hlOff && off < _hlOff + _hlLen) { g.FillRectangle(hlBrush, hexRect); g.FillRectangle(hlBrush, ascRect); }
                if (off == _cursor)
                {
                    if (_asciiPane) { g.FillRectangle(curBrush, ascRect); g.DrawRectangle(curPen, hexRect); }
                    else { g.FillRectangle(curBrush, hexRect); g.DrawRectangle(curPen, ascRect); }
                }
                bool changed = v != _original[off];
                Color col = changed ? Theme.Warn : v == 0 ? Theme.Dim : Theme.Text;
                // on the (opaque) difference marker the text uses black or white, whichever reads better
                bool onDiff = diff && off != _cursor;
                Color hexCol = onDiff ? _diffText : col;
                TextRenderer.DrawText(g, v.ToString("X2"), _font, new Point(HexX(c), y), hexCol, flags);
                if (onDiff && changed)
                {
                    using var u = new Pen(_diffText, Math.Max(1, Dpi.S(1)));
                    g.DrawLine(u, HexX(c), y + _lh - Dpi.S(5), HexX(c) + _cw * 2, y + _lh - Dpi.S(5)); // own edit inside a difference
                }
                char ch = v >= 0x20 && v < 0x7F ? (char)v : '·';
                bool ascOnDiff = diff && !(off == _cursor && _asciiPane);
                TextRenderer.DrawText(g, ch.ToString(), _font, new Point(AsciiX(c), y),
                    ascOnDiff ? _diffText : v >= 0x20 && v < 0x7F ? col : Theme.Dim, flags);
            }
            // nibble marker under the hex cell being typed into
            if (!_asciiPane && _cursor / BytesPerRow == row && Focused)
            {
                int c = _cursor % BytesPerRow;
                int x = HexX(c) + (_lowNibble ? _cw : 0);
                g.FillRectangle(Brushes.White, x, y + _lh - Dpi.S(4), _cw, Dpi.S(2));
            }
        }
    }

    // ------------------------------------------------------------------ editing

    public void SetByte(int off, byte v) => SetBytes(off, new[] { v });

    public void SetBytes(int off, ReadOnlySpan<byte> values)
    {
        if (ReadOnly) return;
        bool any = false;
        for (int i = 0; i < values.Length && off + i < _data.Length; i++)
        {
            if (_data[off + i] == values[i]) continue;
            _undo.Push((off + i, _data[off + i]));
            _data[off + i] = values[i];
            any = true;
        }
        if (!any) return;
        Invalidate();
        DataChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var (off, old) = _undo.Pop();
        _data[off] = old;
        _cursor = off;
        _lowNibble = false;
        EnsureVisible();
        Invalidate();
        DataChanged?.Invoke(this, EventArgs.Empty);
        CursorMoved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Next offset ≥ start where the pattern occurs (wraps around), or -1.</summary>
    public int Find(byte[] pattern, int start)
    {
        if (pattern.Length == 0 || pattern.Length > _data.Length) return -1;
        var span = _data.AsSpan();
        int i = start < span.Length ? span[start..].IndexOf(pattern) : -1;
        if (i >= 0) return start + i;
        i = span.IndexOf(pattern);
        return i;
    }

    /// <summary>Next/previous offset that differs from the comparison buffer, or -1.</summary>
    public int NextDifference(int from, bool forward)
    {
        if (_compare == null) return -1;
        int n = Math.Max(_data.Length, _compare.Length);
        for (int k = 1; k <= n; k++)
        {
            int i = ((forward ? from + k : from - k) % n + n) % n;
            if (i >= _data.Length) continue;
            if (i >= _compare.Length || _compare[i] != _data[i]) return i;
        }
        return -1;
    }

    public int DifferenceCount()
    {
        if (_compare == null) return 0;
        int n = 0;
        for (int i = 0; i < _data.Length; i++) if (i >= _compare.Length || _compare[i] != _data[i]) n++;
        return n + Math.Max(0, _compare.Length - _data.Length);
    }

    // ------------------------------------------------------------------ input

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right or Keys.Home or Keys.End
            or Keys.PageUp or Keys.PageDown or Keys.Tab || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_data.Length == 0) return;
        int page = VisibleRows * BytesPerRow;
        int c = _cursor;
        switch (e.KeyCode)
        {
            case Keys.Left: c--; break;
            case Keys.Right: c++; break;
            case Keys.Up: c -= BytesPerRow; break;
            case Keys.Down: c += BytesPerRow; break;
            case Keys.PageUp: c -= page; break;
            case Keys.PageDown: c += page; break;
            case Keys.Home: c = e.Control ? 0 : c - c % BytesPerRow; break;
            case Keys.End: c = e.Control ? _data.Length - 1 : Math.Min(_data.Length - 1, c - c % BytesPerRow + BytesPerRow - 1); break;
            case Keys.Tab: _asciiPane = !_asciiPane; _lowNibble = false; Invalidate(); e.Handled = true; return;
            case Keys.Z when e.Control: Undo(); e.Handled = true; return;
            default: return;
        }
        CursorOffset = c;
        e.Handled = true;
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (ReadOnly || _data.Length == 0 || char.IsControl(e.KeyChar)) return;
        if (_asciiPane)
        {
            if (e.KeyChar < 0x20 || e.KeyChar > 0x7E) return;
            SetByte(_cursor, (byte)e.KeyChar);
            if (_cursor < _data.Length - 1) CursorOffset = _cursor + 1;
            e.Handled = true;
            return;
        }
        int nib = Uri.IsHexDigit(e.KeyChar) ? Convert.ToInt32(e.KeyChar.ToString(), 16) : -1;
        if (nib < 0) return;
        byte old = _data[_cursor];
        byte nv = _lowNibble ? (byte)((old & 0xF0) | nib) : (byte)((nib << 4) | (old & 0x0F));
        SetByte(_cursor, nv);
        if (!_lowNibble) { _lowNibble = true; Invalidate(); }
        else if (_cursor < _data.Length - 1) CursorOffset = _cursor + 1;
        else { _lowNibble = false; Invalidate(); }
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (_data.Length == 0) return;
        int row = _top + Math.Max(0, (e.Y - Dpi.S(2)) / _lh);
        for (int c = 0; c < BytesPerRow; c++)
        {
            bool inHex = e.X >= HexX(c) - _cw / 2 && e.X < HexX(c) + _cw * 2 + _cw / 2;
            bool inAsc = e.X >= AsciiX(c) && e.X < AsciiX(c) + _cw;
            if (!inHex && !inAsc) continue;
            int off = row * BytesPerRow + c;
            if (off >= _data.Length) return;
            _asciiPane = inAsc;
            CursorOffset = off;
            return;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _top = Math.Clamp(_top - Math.Sign(e.Delta) * 3, 0, Math.Max(0, Rows - VisibleRows));
        UpdateScroll();
        Invalidate();
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _font.Dispose();
        base.Dispose(disposing);
    }
}
