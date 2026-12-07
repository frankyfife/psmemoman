using System.Diagnostics;
using MemcardManager.Core;

namespace MemcardManager.UI;

/// <summary>A selectable comparison partner for a file (other card, backup, file on disk …).</summary>
public sealed record CompareSource(string Label, Func<byte[]?> Load);

/// <summary>
/// Edits single files inside one save of a card panel: built-in hex editor, external program ("open with")
/// with change detection, export/replace, comparison sources. All changes go through
/// <see cref="MemoryCard.Replace"/> – in memory until the card is saved (with backup).
/// </summary>
public sealed class SaveFileEditor
{
    readonly CardPanel _panel;

    public string SaveName { get; }
    public event Action? Changed;

    public SaveFileEditor(CardPanel panel, string saveName)
    {
        _panel = panel;
        SaveName = saveName;
    }

    public bool CanEdit => _panel.Card.CanWrite;
    public CardEntry? Entry => _panel.Card.Find(SaveName);
    public SaveGame? Current => Entry?.Save;
    public string CardName => _panel.Card.DisplayName;
    public AppSettings Settings => _panel.Host.Settings;

    public byte[]? GetFile(string file) => Current?.GetFileData(file);

    /// <summary>Puts new content of a file into the save (card in memory). Shows errors itself.</summary>
    public bool Apply(string file, byte[] data, IWin32Window owner)
    {
        var entry = Entry;
        if (entry == null)
        {
            MessageBox.Show(owner, L.T($"Der Save „{SaveName}“ ist nicht mehr auf der Karte.", $"The save \"{SaveName}\" is no longer on the card."),
                "PSMemoMan", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
        if (!CanEdit) return false;
        try
        {
            var updated = entry.Save.WithFile(file, data);
            _panel.Card.Replace(entry, updated);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, L.T("Änderung konnte nicht übernommen werden:\n", "The change could not be applied:\n") + ex.Message,
                "PSMemoMan", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        _panel.NotifySaveEdited(SaveName);
        _panel.Host.SetStatus(L.T($"„{SaveName}/{file}“ geändert", $"\"{SaveName}/{file}\" changed") +
                              (_panel.Card.IsModified && !Settings.AutoSave ? L.T(" – zum Übernehmen „Speichern“ klicken.", " – click \"Save\" to write the card.") : "."));
        Changed?.Invoke();
        return true;
    }

    // ------------------------------------------------------------------ export / replace

    static string SafeName(string file) => TextUtil.SafeFileName(file);

    public void ExportFile(string file, IWin32Window owner)
    {
        var data = GetFile(file);
        if (data == null) return;
        using var sfd = new SaveFileDialog
        {
            Title = L.T("Datei exportieren", "Export file"), FileName = SafeName(file), Filter = L.T("Alle Dateien", "All files") + "|*.*",
            InitialDirectory = Directory.Exists(Settings.LastExportDir) ? Settings.LastExportDir : ""
        };
        if (sfd.ShowDialog(owner) != DialogResult.OK) return;
        File.WriteAllBytes(sfd.FileName, data);
        Settings.LastExportDir = Path.GetDirectoryName(sfd.FileName) ?? "";
        _panel.Host.SetStatus(L.T("Exportiert: ", "Exported: ") + sfd.FileName);
    }

    public void ReplaceFromDisk(string file, IWin32Window owner)
    {
        if (!CanEdit) return;
        using var ofd = new OpenFileDialog
        {
            Title = L.T($"„{file}“ ersetzen durch …", $"Replace \"{file}\" with …"), Filter = L.T("Alle Dateien", "All files") + "|*.*",
            InitialDirectory = Directory.Exists(Settings.LastImportDir) ? Settings.LastImportDir : ""
        };
        if (ofd.ShowDialog(owner) != DialogResult.OK) return;
        var data = File.ReadAllBytes(ofd.FileName);
        var old = GetFile(file);
        string sizeNote = old != null && old.Length != data.Length
            ? L.T($"\n\nAchtung: andere Größe ({old.Length:#,0} → {data.Length:#,0} Bytes).", $"\n\nNote: different size ({old.Length:#,0} → {data.Length:#,0} bytes).")
            : "";
        var r = MessageBox.Show(owner, L.T($"„{file}“ im Save durch\n{ofd.FileName}\nersetzen?", $"Replace \"{file}\" in the save with\n{ofd.FileName}?") + sizeNote,
            L.T("Datei ersetzen", "Replace file"), MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (r == DialogResult.Yes) Apply(file, data, owner);
    }

    // ------------------------------------------------------------------ comparison sources

    /// <summary>Everything the file can be compared with: other open cards, backups of this card.</summary>
    public List<CompareSource> CompareSources(string file)
    {
        var list = new List<CompareSource>();
        foreach (var p in _panel.Host.Panels)
        {
            if (p == _panel) continue;
            var e = p.Card.Find(SaveName);
            var d = e?.Save.GetFileData(file);
            if (d != null)
            {
                var copy = d;
                list.Add(new CompareSource(L.T($"Slot {p.Slot}: {p.Card.DisplayName}", $"Slot {p.Slot}: {p.Card.DisplayName}"), () => copy));
            }
        }
        if (_panel.Card is not Ps2FolderCard)
        {
            foreach (var bak in CardIO.ListBackups(_panel.Card.FilePath).Take(15))
            {
                var path = bak.FullName;
                list.Add(new CompareSource(L.T("Backup ", "Backup ") + BackupLabel(bak), () =>
                {
                    var card = CardIO.TryOpenBytes(File.ReadAllBytes(path), path);
                    return card?.Find(SaveName)?.Save.GetFileData(file);
                }));
            }
        }
        return list;
    }

    static string BackupLabel(FileInfo f)
    {
        var m = System.Text.RegularExpressions.Regex.Match(f.Name, @"\.(\d{8})_(\d{6})_\d{3}\.bak$");
        if (m.Success && DateTime.TryParseExact(m.Groups[1].Value + m.Groups[2].Value, "yyyyMMddHHmmss",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var dt))
            return dt.ToString(Theme.DateFormatSec, System.Globalization.CultureInfo.InvariantCulture);
        return f.Name;
    }

    // ------------------------------------------------------------------ external programs

    static string TempDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "MemcardManager", "edit", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(d);
        return d;
    }

    static string? FindInstalled(params string[] relative)
    {
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            foreach (var rel in relative)
            {
                if (string.IsNullOrEmpty(root)) continue;
                string p = Path.Combine(root, rel);
                if (File.Exists(p)) return p;
            }
        return null;
    }

    /// <summary>Asks for a program (EXE), suggesting a known installation.</summary>
    static string? ChooseProgram(IWin32Window owner, string title, string? current, string? suggestion)
    {
        string start = File.Exists(current) ? current! : suggestion ?? "";
        using var ofd = new OpenFileDialog
        {
            Title = title, Filter = L.T("Programme", "Programs") + " (*.exe)|*.exe",
            InitialDirectory = start.Length > 0 ? Path.GetDirectoryName(start) : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            FileName = start.Length > 0 ? Path.GetFileName(start) : ""
        };
        return ofd.ShowDialog(owner) == DialogResult.OK ? ofd.FileName : null;
    }

    public string? ExternalEditorName => File.Exists(Settings.ExternalEditor) ? Path.GetFileNameWithoutExtension(Settings.ExternalEditor) : null;

    /// <summary>
    /// Opens the file in an external program (hex editor …). Every time the program saves the file,
    /// PSMemoMan offers to take the change into the save.
    /// </summary>
    public void OpenWith(string file, IWin32Window owner, bool chooseProgram)
    {
        var data = GetFile(file);
        if (data == null) return;
        string? exe = Settings.ExternalEditor;
        if (chooseProgram || !File.Exists(exe))
        {
            exe = ChooseProgram(owner, L.T("Programm zum Öffnen wählen (z. B. Hex-Editor)", "Choose a program to open with (e.g. hex editor)"),
                exe, FindInstalled(@"HxD\HxD.exe", @"010 Editor\010Editor.exe", @"ImHex\imhex.exe"));
            if (exe == null) return;
            Settings.ExternalEditor = exe;
            Settings.Save();
        }
        string dir = TempDir();
        string path = Path.Combine(dir, SafeName(file));
        File.WriteAllBytes(path, data);
        var session = new ExternalEdit(this, _panel, file, path, data);
        _panel.ExternalEdits.Add(session);
        try
        {
            Process.Start(new ProcessStartInfo(exe!) { ArgumentList = { path }, UseShellExecute = false });
            _panel.Host.SetStatus(L.T($"„{file}“ in {Path.GetFileNameWithoutExtension(exe)} geöffnet – nach dem Speichern dort wird die Übernahme angeboten.",
                                      $"\"{file}\" opened in {Path.GetFileNameWithoutExtension(exe)} – after saving there you will be asked to apply the change."));
        }
        catch (Exception ex)
        {
            session.Dispose();
            _panel.ExternalEdits.Remove(session);
            MessageBox.Show(owner, L.T("Programm konnte nicht gestartet werden:\n", "Could not start the program:\n") + ex.Message,
                "PSMemoMan", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>Opens both versions in an external compare tool (WinMerge …).</summary>
    public void CompareExternal(string file, byte[] left, string leftLabel, byte[] right, string rightLabel, IWin32Window owner)
    {
        string? exe = Settings.CompareTool;
        if (!File.Exists(exe))
        {
            exe = ChooseProgram(owner, L.T("Vergleichsprogramm wählen (z. B. WinMerge)", "Choose a compare tool (e.g. WinMerge)"),
                exe, FindInstalled(@"WinMerge\WinMergeU.exe", @"Beyond Compare 5\BCompare.exe", @"Beyond Compare 4\BCompare.exe", @"Meld\Meld.exe"));
            if (exe == null) return;
            Settings.CompareTool = exe;
            Settings.Save();
        }
        string dir = TempDir();
        string a = Path.Combine(dir, TextUtil.SafeFileName($"{file} [{leftLabel}]"));
        string b = Path.Combine(dir, TextUtil.SafeFileName($"{file} [{rightLabel}]"));
        File.WriteAllBytes(a, left);
        File.WriteAllBytes(b, right);
        try { Process.Start(new ProcessStartInfo(exe!) { ArgumentList = { a, b }, UseShellExecute = false }); }
        catch (Exception ex)
        {
            MessageBox.Show(owner, L.T("Programm konnte nicht gestartet werden:\n", "Could not start the program:\n") + ex.Message,
                "PSMemoMan", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    public void ResetCompareTool() { Settings.CompareTool = ""; Settings.Save(); }

    /// <summary>Watches a file opened in an external program and offers to apply each saved change.</summary>
    sealed class ExternalEdit : IDisposable
    {
        readonly SaveFileEditor _owner;
        readonly CardPanel _panel;
        readonly string _file, _path;
        byte[] _last;
        readonly FileSystemWatcher _watcher;
        readonly System.Windows.Forms.Timer _debounce = new() { Interval = 600 };
        bool _asking;

        public ExternalEdit(SaveFileEditor owner, CardPanel panel, string file, string path, byte[] data)
        {
            _owner = owner;
            _panel = panel;
            _file = file;
            _path = path;
            _last = data;
            _watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName
            };
            // editors often save via a temp file + rename: watch both
            _watcher.Changed += (_, _) => Poke();
            _watcher.Created += (_, _) => Poke();
            _watcher.Renamed += (_, _) => Poke();
            _watcher.EnableRaisingEvents = true;
            _debounce.Tick += (_, _) => { _debounce.Stop(); Check(); };
        }

        bool _disposed;

        void Poke()
        {
            // watcher events arrive on a thread-pool thread – the panel may be closing meanwhile
            if (_disposed || _panel.IsDisposed || !_panel.IsHandleCreated) return;
            try { _panel.BeginInvoke(() => { if (!_disposed) { _debounce.Stop(); _debounce.Start(); } }); }
            catch (InvalidOperationException) { /* window handle gone (includes ObjectDisposedException) */ }
        }

        void Check()
        {
            if (_asking) return;
            byte[]? now = null;
            for (int i = 0; i < 5 && now == null; i++)
            {
                try { now = File.ReadAllBytes(_path); }
                catch (IOException) { Thread.Sleep(150); }
                catch (UnauthorizedAccessException) { Thread.Sleep(150); }
            }
            if (now == null || now.AsSpan().SequenceEqual(_last)) return;
            _last = now;
            _asking = true;
            try
            {
                var owner = (IWin32Window?)Form.ActiveForm ?? _panel;
                var r = MessageBox.Show(owner,
                    L.T($"„{_file}“ wurde im externen Programm geändert ({now.Length:#,0} Bytes).\n\nÄnderung in den Save „{_owner.SaveName}“ übernehmen?",
                        $"\"{_file}\" was changed in the external program ({now.Length:#,0} bytes).\n\nApply the change to the save \"{_owner.SaveName}\"?"),
                    "PSMemoMan", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r == DialogResult.Yes) _owner.Apply(_file, now, owner);
            }
            finally { _asking = false; }
        }

        public void Dispose()
        {
            _disposed = true;
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _debounce.Dispose();
        }
    }
}
