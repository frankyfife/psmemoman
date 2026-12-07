using System.Buffers.Binary;
using System.Globalization;
using MemcardManager.Core;

namespace MemcardManager.UI;

/// <summary>
/// Built-in hex editor for one file of a save: overwrite editing, undo, go to, search (hex/text),
/// value inspector (read and write numbers at the cursor) and comparison with other versions of the file.
/// </summary>
public sealed class HexEditorForm : DarkForm
{
    readonly SaveFileEditor _ed;
    readonly string _file;
    readonly HexView _hex = new() { Dock = DockStyle.Fill };
    readonly ToolStrip _tools = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top };
    readonly ToolStripTextBox _goto = new() { AutoSize = false };
    readonly ToolStripTextBox _find = new() { AutoSize = false };
    readonly ToolStripComboBox _findMode = new() { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false };
    readonly ToolStripButton _undo, _prevDiff, _nextDiff;
    readonly ToolStripDropDownButton _compareBtn;
    readonly ToolStripLabel _diffLabel = new();
    readonly Label _status = new() { Dock = DockStyle.Bottom, AutoSize = false, ForeColor = Theme.Dim, TextAlign = ContentAlignment.MiddleLeft };
    readonly Button _apply;
    readonly Dictionary<string, TextBox> _fields = new();
    readonly Font _monoFont = new("Consolas", 10f);
    string _compareLabel = "";
    bool _updatingFields;

    public HexEditorForm(SaveFileEditor editor, string file)
    {
        _ed = editor;
        _file = file;
        Text = L.T("Hex-Editor – ", "Hex editor – ") + $"{editor.SaveName} / {file}";
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = true;
        MaximizeBox = true;
        KeyPreview = true;
        var data = editor.GetFile(file) ?? Array.Empty<byte>();
        _hex.SetData(data);
        _hex.ReadOnly = !editor.CanEdit;

        // ---- toolbar
        _tools.Renderer = Theme.ToolRenderer;
        _tools.BackColor = Theme.Header;
        _goto.Width = Dpi.S(90);
        _find.Width = Dpi.S(170);
        _findMode.Width = Dpi.S(70);
        foreach (var tb in new[] { _goto, _find }) { tb.BackColor = Theme.Row; tb.ForeColor = Theme.Text; tb.BorderStyle = BorderStyle.FixedSingle; }
        _findMode.Items.AddRange(new object[] { "Hex", L.T("Text", "Text") });
        _findMode.SelectedIndex = 0;
        _findMode.ComboBox.BackColor = Theme.Row;
        _findMode.ComboBox.ForeColor = Theme.Text;
        _goto.ToolTipText = L.T("Offset hex (z. B. 1A0) oder dezimal mit # (z. B. #416) – Strg+G", "Offset in hex (e.g. 1A0) or decimal with # (e.g. #416) – Ctrl+G");
        _find.ToolTipText = L.T("Hex-Bytes (z. B. 3C 00 FF) oder Text – Strg+F, weiter mit F3", "Hex bytes (e.g. 3C 00 FF) or text – Ctrl+F, next with F3");
        _goto.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { GoTo(); e.SuppressKeyPress = true; } };
        _find.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { FindNext(); e.SuppressKeyPress = true; } };
        _undo = new ToolStripButton(L.T("↶ Rückgängig", "↶ Undo"), null, (_, _) => _hex.Undo()) { ToolTipText = L.T("Strg+Z", "Ctrl+Z") };
        _compareBtn = new ToolStripDropDownButton(L.T("⇄ Vergleichen", "⇄ Compare"));
        _compareBtn.DropDownOpening += (_, _) => BuildCompareMenu();
        _compareBtn.DropDownItems.Add("…"); // placeholder so the arrow shows
        Theme.StyleMenu(_compareBtn.DropDown);
        _prevDiff = new ToolStripButton("▲", null, (_, _) => JumpDiff(false)) { ToolTipText = L.T("Vorheriger Unterschied", "Previous difference"), Enabled = false };
        _nextDiff = new ToolStripButton("▼", null, (_, _) => JumpDiff(true)) { ToolTipText = L.T("Nächster Unterschied", "Next difference"), Enabled = false };
        _diffLabel.ForeColor = Theme.Dim;
        _tools.Items.AddRange(new ToolStripItem[]
        {
            new ToolStripLabel(L.T("Gehe zu:", "Go to:")), _goto, new ToolStripButton("→", null, (_, _) => GoTo()),
            new ToolStripSeparator(),
            new ToolStripLabel(L.T("Suchen:", "Find:")), _find, _findMode, new ToolStripButton(L.T("Weiter", "Next"), null, (_, _) => FindNext()) { ToolTipText = "F3" },
            new ToolStripSeparator(), _undo,
            new ToolStripSeparator(), _compareBtn, _prevDiff, _nextDiff, BuildColorButton(), _diffLabel
        });

        // ---- value inspector
        var inspector = new TableLayoutPanel
        {
            Dock = DockStyle.Right, Width = Dpi.S(250), ColumnCount = 2, Padding = Dpi.S(new Padding(10, 8, 10, 8)), BackColor = Theme.Panel, AutoScroll = true
        };
        inspector.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(80)));
        inspector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inspector.Controls.Add(new Label { Text = L.T("Wert am Cursor", "Value at cursor"), Font = Theme.Bold, AutoSize = true, Margin = Dpi.S(new Padding(0, 0, 0, 6)) }, 0, 0);
        inspector.SetColumnSpan(inspector.Controls[0], 2);
        string[] keys = { "Offset", "UInt8", "Int8", "UInt16", "Int16", "UInt32", "Int32", "Float", L.T("Vergleich", "Compare") };
        for (int i = 0; i < keys.Length; i++)
        {
            var lbl = new Label { Text = keys[i], AutoSize = true, ForeColor = Theme.Dim, Anchor = AnchorStyles.Left, Margin = Dpi.S(new Padding(0, 5, 0, 0)) };
            var tb = new TextBox
            {
                BackColor = Theme.Row, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Fill,
                Font = _monoFont, ReadOnly = keys[i] is "Offset" || i == keys.Length - 1 || !editor.CanEdit
            };
            string key = keys[i];
            tb.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { WriteValue(key, tb.Text); e.SuppressKeyPress = true; } };
            _fields[key] = tb;
            inspector.Controls.Add(lbl, 0, i + 1);
            inspector.Controls.Add(tb, 1, i + 1);
        }
        var inspHint = new Label
        {
            AutoSize = true, MaximumSize = new Size(Dpi.S(225), 0), ForeColor = Theme.Dim, Font = Theme.Small, Margin = Dpi.S(new Padding(0, 10, 0, 0)),
            Text = L.T("Zahlen sind Little Endian (wie auf der PS2). Wert eintippen + Enter schreibt ihn ab dem Cursor.\n\n" +
                       "Tipp: Zwei Spielstände vergleichen (z. B. vor und nach dem Kauf), um die Stelle eines Werts zu finden. " +
                       "Viele Spiele prüfen eine Prüfsumme – geänderte Saves können als „beschädigt“ abgelehnt werden.",
                       "Numbers are little endian (as on the PS2). Type a value + Enter to write it at the cursor.\n\n" +
                       "Tip: compare two saves (e.g. before and after a purchase) to find where a value is stored. " +
                       "Many games check a checksum – edited saves may be rejected as \"corrupted\".")
        };
        inspector.Controls.Add(inspHint, 0, keys.Length + 1);
        inspector.SetColumnSpan(inspHint, 2);

        // ---- bottom buttons
        _apply = MakeButton(L.T("In den Save übernehmen", "Apply to save"));
        _apply.Click += (_, _) => ApplyChanges();
        var close = MakeButton(L.T("Schließen", "Close"), DialogResult.Cancel);
        _status.Height = Theme.Normal.Height + Dpi.S(10);
        _status.Padding = Dpi.S(new Padding(10, 0, 0, 0));
        _status.BackColor = Theme.Panel;

        var hexHost = new Panel { Dock = DockStyle.Fill, Padding = Dpi.S(new Padding(6)), BackColor = Theme.Row };
        hexHost.Controls.Add(_hex);
        Controls.Add(hexHost);
        Controls.Add(inspector);
        Controls.Add(_status);
        Controls.Add(_tools);
        Controls.Add(ButtonRow(_apply, close));
        CancelButton = close;

        _hex.CursorMoved += (_, _) => UpdateInspector();
        _hex.DataChanged += (_, _) => { UpdateInspector(); UpdateState(); };
        ClientSize = new Size(Math.Min(Screen.FromControl(this).WorkingArea.Width - Dpi.S(40), _hex.PreferredContentWidth + Dpi.S(12) + inspector.Width), Dpi.S(620));
        MinimumSize = Dpi.S(new Size(640, 380));
        UpdateInspector();
        UpdateState();
        FormClosing += OnClosingAsk;
        FormClosed += (_, _) => _monoFont.Dispose();
        Shown += (_, _) => _hex.Focus();
    }

    // ------------------------------------------------------------------ difference colour

    readonly List<Image> _swatches = new();

    Image Swatch(Color c)
    {
        var bmp = new Bitmap(Dpi.S(16), Dpi.S(16));
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(c);
            using var p = new Pen(Theme.Border);
            g.DrawRectangle(p, 0, 0, bmp.Width - 1, bmp.Height - 1);
        }
        _swatches.Add(bmp);
        return bmp;
    }

    /// <summary>Toolbar menu to choose the marker colour for differences; the choice is saved in the settings.</summary>
    ToolStripDropDownButton BuildColorButton()
    {
        var saved = _ed.Settings.HexDiffColor;
        _hex.DiffColor = saved != 0 ? Color.FromArgb(saved) : HexView.DefaultDiffColor;
        var btn = new ToolStripDropDownButton(L.T("Farbe", "Colour"), Swatch(_hex.DiffColor))
        {
            ToolTipText = L.T("Farbe für Unterschiede beim Vergleich", "Colour for differences when comparing")
        };
        void Use(Color c, bool isDefault)
        {
            _hex.DiffColor = c;
            _ed.Settings.HexDiffColor = isDefault ? 0 : c.ToArgb();
            _ed.Settings.Save();
            btn.Image = Swatch(c);
        }
        var presets = new (string De, string En, Color C)[]
        {
            ("Orange (Standard)", "Orange (default)", HexView.DefaultDiffColor),
            ("Rot", "Red", Color.FromArgb(230, 60, 60)),
            ("Gelb", "Yellow", Color.FromArgb(250, 220, 40)),
            ("Grün", "Green", Color.FromArgb(60, 200, 90)),
            ("Cyan", "Cyan", Color.FromArgb(40, 200, 230)),
            ("Magenta", "Magenta", Color.FromArgb(230, 70, 220)),
            ("Weiß", "White", Color.White),
        };
        foreach (var (de, en, c) in presets)
        {
            var col = c;
            bool def = col == HexView.DefaultDiffColor;
            btn.DropDownItems.Add(new ToolStripMenuItem(L.T(de, en), Swatch(col), (_, _) => Use(col, def)));
        }
        btn.DropDownItems.Add(new ToolStripSeparator());
        btn.DropDownItems.Add(new ToolStripMenuItem(L.T("Eigene Farbe …", "Custom colour …"), null, (_, _) =>
        {
            using var cd = new ColorDialog { Color = _hex.DiffColor, FullOpen = true };
            if (cd.ShowDialog(this) == DialogResult.OK) Use(cd.Color, false);
        }));
        Theme.StyleMenu(btn.DropDown);
        FormClosed += (_, _) => { foreach (var s in _swatches) s.Dispose(); };
        return btn;
    }

    // ------------------------------------------------------------------ state / inspector

    void UpdateState()
    {
        int changed = _hex.ChangedBytes;
        _apply.Enabled = _ed.CanEdit && changed > 0;
        _undo.Enabled = _hex.CanUndo;
        string mode = _ed.CanEdit ? "" : L.T("  ·  NUR LESEN", "  ·  READ ONLY");
        _status.Text = L.T($"{_hex.Data.Length:#,0} Bytes · Cursor 0x{_hex.CursorOffset:X} ({_hex.CursorOffset}) · {changed} Byte(s) geändert",
                           $"{_hex.Data.Length:#,0} bytes · cursor 0x{_hex.CursorOffset:X} ({_hex.CursorOffset}) · {changed} byte(s) changed") + mode;
        Text = L.T("Hex-Editor – ", "Hex editor – ") + $"{_ed.SaveName} / {_file}" + (changed > 0 ? " *" : "");
        if (_hex.CompareData != null)
        {
            int diffs = _hex.DifferenceCount();
            _diffLabel.Text = L.T($"{diffs} Unterschied(e) zu {_compareLabel}", $"{diffs} difference(s) to {_compareLabel}");
            _prevDiff.Enabled = _nextDiff.Enabled = diffs > 0;
        }
        else
        {
            _diffLabel.Text = "";
            _prevDiff.Enabled = _nextDiff.Enabled = false;
        }
    }

    void UpdateInspector()
    {
        _updatingFields = true;
        var d = _hex.Data;
        int o = _hex.CursorOffset;
        string Get(int size, Func<ReadOnlySpan<byte>, string> f) => o + size <= d.Length ? f(d.AsSpan(o, size)) : "–";
        var inv = CultureInfo.InvariantCulture;
        _fields["Offset"].Text = d.Length == 0 ? "–" : $"0x{o:X} / {o}";
        _fields["UInt8"].Text = Get(1, s => s[0].ToString(inv));
        _fields["Int8"].Text = Get(1, s => ((sbyte)s[0]).ToString(inv));
        _fields["UInt16"].Text = Get(2, s => BinaryPrimitives.ReadUInt16LittleEndian(s).ToString(inv));
        _fields["Int16"].Text = Get(2, s => BinaryPrimitives.ReadInt16LittleEndian(s).ToString(inv));
        _fields["UInt32"].Text = Get(4, s => BinaryPrimitives.ReadUInt32LittleEndian(s).ToString(inv));
        _fields["Int32"].Text = Get(4, s => BinaryPrimitives.ReadInt32LittleEndian(s).ToString(inv));
        _fields["Float"].Text = Get(4, s => BinaryPrimitives.ReadSingleLittleEndian(s).ToString("R", inv));
        var cmp = _hex.CompareData;
        _fields[L.T("Vergleich", "Compare")].Text = cmp == null ? "–" : o < cmp.Length ? $"{cmp[o]:X2}  ({cmp[o]})" : L.T("(fehlt)", "(missing)");
        _updatingFields = false;
        UpdateState();
    }

    void WriteValue(string key, string text)
    {
        if (_updatingFields || !_ed.CanEdit) return;
        var inv = CultureInfo.InvariantCulture;
        text = text.Trim();
        byte[]? bytes = null;
        try
        {
            switch (key)
            {
                case "UInt8": bytes = new[] { byte.Parse(text, inv) }; break;
                case "Int8": bytes = new[] { unchecked((byte)sbyte.Parse(text, inv)) }; break;
                case "UInt16": bytes = new byte[2]; BinaryPrimitives.WriteUInt16LittleEndian(bytes, ushort.Parse(text, inv)); break;
                case "Int16": bytes = new byte[2]; BinaryPrimitives.WriteInt16LittleEndian(bytes, short.Parse(text, inv)); break;
                case "UInt32": bytes = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(bytes, uint.Parse(text, inv)); break;
                case "Int32": bytes = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(bytes, int.Parse(text, inv)); break;
                case "Float": bytes = new byte[4]; BinaryPrimitives.WriteSingleLittleEndian(bytes, float.Parse(text.Replace(',', '.'), inv)); break;
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            MessageBox.Show(this, L.T($"„{text}“ ist kein gültiger {key}-Wert.", $"\"{text}\" is not a valid {key} value."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            UpdateInspector();
            return;
        }
        if (bytes == null) return;
        if (_hex.CursorOffset + bytes.Length > _hex.Data.Length)
        {
            MessageBox.Show(this, L.T("Der Wert passt nicht mehr in die Datei (zu nah am Ende).", "The value does not fit (too close to the end of the file)."), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _hex.SetBytes(_hex.CursorOffset, bytes);
        _hex.Highlight(_hex.CursorOffset, bytes.Length);
        _hex.Focus();
    }

    // ------------------------------------------------------------------ go to / find

    void GoTo()
    {
        string t = _goto.Text.Trim();
        if (t.Length == 0) return;
        bool dec = t.StartsWith('#');
        if (dec) t = t[1..];
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) t = t[2..];
        if (!long.TryParse(t, dec ? NumberStyles.Integer : NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long off) || off < 0 || off >= _hex.Data.Length)
        {
            MessageBox.Show(this, L.T("Ungültiger Offset.", "Invalid offset."), Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _hex.CursorOffset = (int)off;
        _hex.Focus();
    }

    byte[]? FindPattern()
    {
        string t = _find.Text;
        if (t.Length == 0) return null;
        if (_findMode.SelectedIndex == 1) return System.Text.Encoding.Latin1.GetBytes(t);
        string hex = new string(t.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length == 0 || hex.Length % 2 != 0) return null;
        return Convert.FromHexString(hex);
    }

    void FindNext()
    {
        var p = FindPattern();
        if (p == null)
        {
            MessageBox.Show(this, L.T("Bitte Hex-Bytes (z. B. „3C 00 FF“) oder Text eingeben.", "Please enter hex bytes (e.g. \"3C 00 FF\") or text."), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        int at = _hex.Find(p, _hex.CursorOffset + 1);
        if (at < 0)
        {
            _status.Text = L.T("Nicht gefunden.", "Not found.");
            return;
        }
        _hex.CursorOffset = at;
        _hex.Highlight(at, p.Length);
        _hex.Focus();
    }

    // ------------------------------------------------------------------ compare

    void BuildCompareMenu()
    {
        // the menu is rebuilt on every opening: release the old items
        foreach (var old in _compareBtn.DropDownItems.Cast<ToolStripItem>().ToList()) old.Dispose();
        _compareBtn.DropDownItems.Clear();
        var sources = _ed.CompareSources(_file);
        _compareBtn.DropDownItems.Add(new ToolStripMenuItem(L.T("Mit Datei vom Datenträger …", "With a file from disk …"), null, (_, _) => CompareWithDisk()));
        if (sources.Count > 0) _compareBtn.DropDownItems.Add(new ToolStripSeparator());
        foreach (var s in sources)
        {
            var src = s;
            _compareBtn.DropDownItems.Add(new ToolStripMenuItem(src.Label, null, (_, _) => CompareWith(src.Label, src.Load())));
        }
        if (sources.Count == 0)
            _compareBtn.DropDownItems.Add(new ToolStripMenuItem(L.T("(keine andere Karte / kein Backup mit diesem Save)", "(no other card / backup with this save)")) { Enabled = false });
        _compareBtn.DropDownItems.Add(new ToolStripSeparator());
        var ext = new ToolStripMenuItem(L.T("Aktuellen Vergleich in externem Programm öffnen (WinMerge …)", "Open current comparison in external tool (WinMerge …)"), null,
            (_, _) => _ed.CompareExternal(_file, _hex.CompareData!, _compareLabel, _hex.Data, L.T("aktuell", "current"), this)) { Enabled = _hex.CompareData != null };
        _compareBtn.DropDownItems.Add(ext);
        _compareBtn.DropDownItems.Add(new ToolStripMenuItem(L.T("Vergleichsprogramm neu wählen", "Choose compare tool again"), null, (_, _) => _ed.ResetCompareTool()));
        _compareBtn.DropDownItems.Add(new ToolStripMenuItem(L.T("Vergleich beenden", "End comparison"), null, (_, _) => CompareWith("", null)) { Enabled = _hex.CompareData != null });
    }

    void CompareWithDisk()
    {
        using var ofd = new OpenFileDialog { Title = L.T("Vergleichsdatei wählen", "Choose file to compare with"), Filter = L.T("Alle Dateien", "All files") + "|*.*" };
        if (ofd.ShowDialog(this) != DialogResult.OK) return;
        CompareWith(Path.GetFileName(ofd.FileName), File.ReadAllBytes(ofd.FileName));
    }

    void CompareWith(string label, byte[]? data)
    {
        if (data == null && label.Length > 0)
        {
            MessageBox.Show(this, L.T("Die Datei ist in dieser Quelle nicht vorhanden.", "The file is not present in this source."), Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _compareLabel = label;
        _hex.SetCompare(data);
        UpdateInspector();
        if (data != null)
        {
            if (data.Length != _hex.Data.Length)
                _status.Text = L.T($"Hinweis: Vergleichsdatei hat {data.Length:#,0} Bytes, diese {_hex.Data.Length:#,0}.",
                                   $"Note: compared file has {data.Length:#,0} bytes, this one {_hex.Data.Length:#,0}.");
            JumpDiff(true);
        }
    }

    void JumpDiff(bool forward)
    {
        int at = _hex.NextDifference(_hex.CursorOffset, forward);
        if (at < 0) return;
        _hex.CursorOffset = at;
        _hex.Highlight(-1, 0);
        _hex.Focus();
    }

    // ------------------------------------------------------------------ apply / close

    void ApplyChanges()
    {
        if (!_hex.IsModified) return;
        if (_ed.Apply(_file, _hex.Data, this))
        {
            int cursor = _hex.CursorOffset;
            var cmp = _hex.CompareData;
            _hex.SetData(_hex.Data); // new baseline = applied state
            _hex.SetCompare(cmp);
            _hex.CursorOffset = cursor;
            UpdateState();
            _status.Text = L.T("In den Save übernommen – zum Schreiben der Karte dort „Speichern“ klicken.",
                               "Applied to the save – click \"Save\" on the card to write the file.");
        }
    }

    void OnClosingAsk(object? sender, FormClosingEventArgs e)
    {
        if (!_hex.IsModified || !_ed.CanEdit) return;
        var r = MessageBox.Show(this, L.T("Die Änderungen wurden noch nicht in den Save übernommen. Jetzt übernehmen?",
                                          "The changes have not been applied to the save yet. Apply now?"),
            Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
        if (r == DialogResult.Cancel) { e.Cancel = true; return; }
        if (r == DialogResult.Yes)
        {
            ApplyChanges();
            if (_hex.IsModified) e.Cancel = true; // apply failed
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.G: _goto.Focus(); _goto.SelectAll(); return true;
            case Keys.Control | Keys.F: _find.Focus(); _find.SelectAll(); return true;
            case Keys.F3: FindNext(); return true;
            case Keys.Control | Keys.S: ApplyChanges(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
