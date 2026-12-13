using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

internal sealed class CapturedWindow
{
    public IntPtr Handle { get; set; }
    public string Title { get; set; } = "";
    public string ProcessName { get; set; } = "";
    public DateTime NextReminder { get; set; }
    public int FrequencySeconds { get; set; } = 30;
}

public sealed class MainForm : Form
{
    private readonly List<CapturedWindow> captured = new();
    private readonly List<string> scripts = new();
    private readonly ListBox scriptList = new();
    private readonly TextBox scriptPreview = new();
    private readonly Label statusLabel = new();
    private readonly Label logLabel = new();
    private readonly System.Windows.Forms.Timer reminderTimer = new();
    private WindowManagerForm? managerForm;
    private bool started;
    private bool paused;

    public MainForm()
    {
        Text = "多窗口管理器";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1050, 720);
        MinimumSize = new Size(850, 580);
        Font = new Font("Microsoft YaHei UI", 9F);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 48,
            Padding = new Padding(8, 7, 4, 2),
            WrapContents = false
        };
        var manageButton = MakeButton("窗口管理页面", 125);
        manageButton.Click += (_, _) => OpenManager();
        var startButton = MakeButton("开始", 75);
        startButton.Click += (_, _) => StartWork();
        var pauseButton = MakeButton("暂停", 75);
        pauseButton.Click += (_, _) => PauseWork();
        var stopButton = MakeButton("停止", 75);
        stopButton.Click += (_, _) => StopWork();
        var importButton = MakeButton("导入 TXT", 90);
        importButton.Click += (_, _) => ImportScripts();
        toolbar.Controls.AddRange(new Control[] { manageButton, startButton, pauseButton, stopButton, importButton });

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterDistance = 680,
            FixedPanel = FixedPanel.Panel2
        };
        split.Panel1.Padding = new Padding(12);
        split.Panel2.Padding = new Padding(8);
        var info = new Label
        {
            Dock = DockStyle.Fill,
            Text = "窗口管理已独立为单独页面。\r\n\r\n点击上方「窗口管理页面」打开。\r\n\r\n抓取后这里只保存窗口信息，不显示聊天软件画面，也不会把聊天窗口嵌入本程序。\r\n\r\n可在独立页面调整真实窗口的位置和尺寸。",
            Font = new Font(Font.FontFamily, 12F),
            TextAlign = ContentAlignment.MiddleCenter
        };
        split.Panel1.Controls.Add(info);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        right.Controls.Add(new Label { Text = "话术列表（紧凑）", Dock = DockStyle.Fill, Font = new Font(Font, FontStyle.Bold) }, 0, 0);
        scriptList.Dock = DockStyle.Fill;
        scriptList.IntegralHeight = false;
        scriptList.SelectedIndexChanged += (_, _) =>
        {
            int index = scriptList.SelectedIndex;
            if (index >= 0 && index < scripts.Count) scriptPreview.Text = scripts[index];
        };
        right.Controls.Add(scriptList, 0, 1);
        var previewGroup = new GroupBox { Text = "话术预览 / 复制", Dock = DockStyle.Fill, Padding = new Padding(6) };
        var previewLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        previewLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        previewLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        scriptPreview.Dock = DockStyle.Fill;
        scriptPreview.Multiline = true;
        scriptPreview.ReadOnly = true;
        scriptPreview.ScrollBars = ScrollBars.Vertical;
        previewLayout.Controls.Add(scriptPreview, 0, 0);
        var copyRow = new FlowLayoutPanel { Dock = DockStyle.Fill };
        var copyButton = MakeButton("复制话术", 90);
        copyButton.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(scriptPreview.Text))
            {
                Clipboard.SetText(scriptPreview.Text);
                Log("话术已复制，可手动粘贴发送。");
            }
        };
        copyRow.Controls.Add(copyButton);
        previewLayout.Controls.Add(copyRow, 0, 1);
        previewGroup.Controls.Add(previewLayout);
        right.Controls.Add(previewGroup, 0, 2);
        split.Panel2.Controls.Add(right);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8, 4, 8, 4) };
        statusLabel.Dock = DockStyle.Top;
        statusLabel.Height = 20;
        statusLabel.Text = "就绪。窗口抓取和位置管理请打开独立窗口管理页面。";
        logLabel.Dock = DockStyle.Bottom;
        logLabel.Height = 20;
        logLabel.ForeColor = Color.DimGray;
        logLabel.Text = "操作记录：尚无操作";
        bottom.Controls.Add(statusLabel);
        bottom.Controls.Add(logLabel);

        Controls.Add(split);
        Controls.Add(bottom);
        Controls.Add(toolbar);

        reminderTimer.Interval = 1000;
        reminderTimer.Tick += (_, _) => RefreshReminders();
        reminderTimer.Start();
    }

    private static Button MakeButton(string text, int width) => new()
    {
        Text = text,
        Width = width,
        Height = 30,
        Margin = new Padding(3)
    };

    private void OpenManager()
    {
        if (managerForm == null || managerForm.IsDisposed)
        {
            managerForm = new WindowManagerForm(captured, Log);
            managerForm.FormClosed += (_, _) => managerForm = null;
            managerForm.Show(this);
        }
        else
        {
            managerForm.RefreshWindowList();
            managerForm.Show();
            managerForm.BringToFront();
        }
    }

    private void StartWork()
    {
        if (captured.Count == 0)
        {
            Log("尚未抓取窗口，请先打开窗口管理页面并抓取窗口。");
            return;
        }
        started = true;
        paused = false;
        foreach (CapturedWindow item in captured)
            item.NextReminder = DateTime.Now.AddSeconds(Math.Max(5, item.FrequencySeconds));
        statusLabel.Text = $"运行中：正在管理 {captured.Count} 个窗口。发送操作仍由你手动完成。";
        Log("已开始多窗口管理。");
    }

    private void PauseWork()
    {
        if (!started) { Log("当前没有正在运行的任务。"); return; }
        paused = true;
        statusLabel.Text = "已暂停。不会自动发送消息。";
        Log("已暂停管理任务。");
    }

    private void StopWork()
    {
        started = false;
        paused = false;
        statusLabel.Text = "已停止管理任务。抓取记录仍保留。";
        Log("已停止管理任务。");
    }

    private void RefreshReminders()
    {
        if (!started || paused) return;
        DateTime now = DateTime.Now;
        foreach (CapturedWindow item in captured)
        {
            if (item.NextReminder == DateTime.MinValue) continue;
            if (item.NextReminder <= now)
            {
                Log($"{item.Title}：已到人工操作提醒时间，请确认后再进行下一步。");
                item.NextReminder = now.AddSeconds(Math.Max(5, item.FrequencySeconds));
            }
        }
    }

    private void ImportScripts()
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "TXT 文件 (*.txt)|*.txt",
            Multiselect = true,
            Title = "选择话术 TXT 文件"
        };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        int added = 0;
        foreach (string file in dialog.FileNames)
        {
            string content = File.ReadAllText(file, Encoding.UTF8);
            var blocks = content.Replace("\r\n", "\n")
                .Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            if (blocks.Count <= 1)
                blocks = content.Replace("\r\n", "\n").Split('\n')
                    .Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            scripts.AddRange(blocks);
            added += blocks.Count;
        }
        scriptList.Items.Clear();
        for (int i = 0; i < scripts.Count; i++) scriptList.Items.Add($"话术 {i + 1}");
        Log($"TXT 导入完成：新增 {added} 条话术，共 {scripts.Count} 条。");
    }

    private void Log(string message)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(new Action(() => Log(message))); return; }
        logLabel.Text = "操作记录：" + message;
        if (!started) statusLabel.Text = message;
    }
}

internal sealed class WindowManagerForm : Form
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int GA_ROOT = 2;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int SW_RESTORE = 9;

    private readonly List<CapturedWindow> captured;
    private readonly Action<string> log;
    private readonly FlowLayoutPanel rows = new();
    private readonly Label status = new();
    private readonly System.Windows.Forms.Timer refreshTimer = new();
    private LowLevelMouseProc? hookCallback;
    private IntPtr mouseHook = IntPtr.Zero;
    private bool capturePending;

    public WindowManagerForm(List<CapturedWindow> capturedWindows, Action<string> logger)
    {
        captured = capturedWindows;
        log = logger;
        Text = "窗口管理页面";
        StartPosition = FormStartPosition.CenterParent;
        Size = new Size(950, 650);
        MinimumSize = new Size(760, 480);
        Font = new Font("Microsoft YaHei UI", 9F);

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(8, 7, 4, 2), WrapContents = false };
        var grab = MakeButton("抓取窗口", 105);
        grab.Click += (_, _) => BeginCapture();
        var refresh = MakeButton("刷新列表", 90);
        refresh.Click += (_, _) => RefreshWindowList();
        toolbar.Controls.AddRange(new Control[] { grab, refresh });

        rows.Dock = DockStyle.Fill;
        rows.AutoScroll = true;
        rows.FlowDirection = FlowDirection.TopDown;
        rows.WrapContents = false;
        rows.Padding = new Padding(8);
        status.Dock = DockStyle.Bottom;
        status.Height = 30;
        status.Text = "点击「抓取窗口」，再单击桌面上要管理的聊天窗口；按 Esc 可取消。";
        Controls.Add(rows);
        Controls.Add(status);
        Controls.Add(toolbar);

        refreshTimer.Interval = 800;
        refreshTimer.Tick += (_, _) => UpdateCoordinates();
        refreshTimer.Start();
        FormClosing += (_, _) => CancelCapture(false);
        RefreshWindowList();
    }

    private static Button MakeButton(string text, int width) => new() { Text = text, Width = width, Height = 30, Margin = new Padding(3) };

    private void BeginCapture()
    {
        if (capturePending) return;
        capturePending = true;
        Cursor = Cursors.Cross;
        status.Text = "抓取模式：单击桌面上的目标窗口；按 Esc 取消。";
        hookCallback = MouseHookHandler;
        using Process process = Process.GetCurrentProcess();
        using ProcessModule? module = process.MainModule;
        mouseHook = SetWindowsHookEx(WH_MOUSE_LL, hookCallback, GetModuleHandle(module?.ModuleName), 0);
        if (mouseHook == IntPtr.Zero)
        {
            capturePending = false;
            Cursor = Cursors.Default;
            status.Text = "无法启动鼠标选择，请检查系统权限。";
            log("抓取失败：无法安装鼠标选择钩子。");
            return;
        }
        KeyPreview = true;
        KeyDown += CaptureEscapeKeyDown;
    }

    private void CaptureEscapeKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape && capturePending)
        {
            CancelCapture();
            e.Handled = true;
        }
    }

    private void CancelCapture(bool showStatus = true)
    {
        capturePending = false;
        Cursor = Cursors.Default;
        IntPtr arrow = LoadCursor(IntPtr.Zero, new IntPtr(32512)); // IDC_ARROW
        if (arrow != IntPtr.Zero) SetCursor(arrow);
        if (mouseHook != IntPtr.Zero) UnhookWindowsHookEx(mouseHook);
        mouseHook = IntPtr.Zero;
        KeyDown -= CaptureEscapeKeyDown;
        if (showStatus && !IsDisposed) status.Text = "已取消抓取。";
    }

    private IntPtr MouseHookHandler(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && capturePending && wParam == (IntPtr)WM_MOUSEMOVE)
        {
            IntPtr cross = LoadCursor(IntPtr.Zero, new IntPtr(32515)); // IDC_CROSS
            if (cross != IntPtr.Zero) SetCursor(cross);
        }
        if (code >= 0 && wParam == (IntPtr)WM_LBUTTONDOWN && capturePending)
        {
            MSLLHOOKSTRUCT info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            int x = info.pt.X;
            int y = info.pt.Y;
            BeginInvoke(new Action(() => CaptureAtPoint(x, y)));
            CancelCapture(false);
            return CallNextHookEx(mouseHook, code, wParam, lParam);
        }
        return CallNextHookEx(mouseHook, code, wParam, lParam);
    }

    private void CaptureAtPoint(int x, int y)
    {
        POINT point = new() { X = x, Y = y };
        IntPtr hit = WindowFromPoint(point);
        if (hit == IntPtr.Zero) { status.Text = "没有识别到窗口，请重试。"; return; }
        IntPtr target = GetAncestor(hit, GA_ROOT);
        if (target == IntPtr.Zero) target = hit;
        if (target == Handle || IsChild(Handle, target) || target == Owner?.Handle)
        {
            status.Text = "请点击管理器以外的聊天窗口。";
            return;
        }
        if (!IsWindow(target) || !IsWindowVisible(target))
        {
            status.Text = "目标不是可见的有效窗口，请重试。";
            return;
        }
        if (captured.Any(c => c.Handle == target))
        {
            status.Text = "这个窗口已经在列表中。";
            return;
        }
        string title = ReadWindowTitle(target);
        GetWindowThreadProcessId(target, out uint pid);
        string processName = "未知进程";
        try { processName = Process.GetProcessById((int)pid).ProcessName; } catch { }
        captured.Add(new CapturedWindow { Handle = target, Title = title, ProcessName = processName });
        RefreshWindowList();
        status.Text = $"已添加：{title}。窗口仍保持独立显示。";
        log($"已抓取窗口：{title}（{processName}）。未嵌入、未修改窗口样式。");
    }

    public void RefreshWindowList()
    {
        if (IsDisposed) return;
        rows.SuspendLayout();
        rows.Controls.Clear();
        foreach (CapturedWindow item in captured.ToArray())
            rows.Controls.Add(CreateRow(item));
        rows.ResumeLayout();
    }

    private Control CreateRow(CapturedWindow item)
    {
        var card = new Panel { Width = Math.Max(680, ClientSize.Width - 55), Height = 112, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(4), Padding = new Padding(7) };
        var name = new Label { Text = $"{item.Title}  [{item.ProcessName}]", Left = 8, Top = 7, Width = card.Width - 25, Height = 22, AutoEllipsis = true, Font = new Font(Font, FontStyle.Bold) };
        var x = new NumericUpDown { Left = 8, Top = 39, Width = 85, Minimum = -30000, Maximum = 30000, ThousandsSeparator = false };
        var y = new NumericUpDown { Left = 102, Top = 39, Width = 85, Minimum = -30000, Maximum = 30000 };
        var w = new NumericUpDown { Left = 196, Top = 39, Width = 85, Minimum = 100, Maximum = 30000 };
        var h = new NumericUpDown { Left = 290, Top = 39, Width = 85, Minimum = 80, Maximum = 30000 };
        AddField(card, "X", x, 8);
        AddField(card, "Y", y, 102);
        AddField(card, "宽", w, 196);
        AddField(card, "高", h, 290);
        var apply = MakeButton("应用位置/尺寸", 115);
        apply.Left = 390;
        apply.Top = 39;
        apply.Click += (_, _) =>
        {
            if (!IsWindow(item.Handle)) { status.Text = "目标窗口已关闭，无法调整。"; return; }
            bool ok = SetWindowPos(item.Handle, IntPtr.Zero, (int)x.Value, (int)y.Value, (int)w.Value, (int)h.Value, SWP_NOZORDER | SWP_NOACTIVATE);
            status.Text = ok ? $"已调整 {item.Title} 的位置和尺寸。" : "调整失败，请检查窗口权限。";
        };
        var remove = MakeButton("删除记录", 85);
        remove.Left = 515;
        remove.Top = 39;
        remove.Click += (_, _) =>
        {
            captured.Remove(item);
            RefreshWindowList();
            log($"已从管理列表删除：{item.Title}。没有关闭目标软件。");
        };
        var coords = new Label { Left = 8, Top = 76, Width = card.Width - 20, Height = 22, ForeColor = Color.DarkSlateBlue, Text = GetBoundsText(item.Handle) };
        card.Controls.AddRange(new Control[] { name, x, y, w, h, apply, remove, coords });
        if (GetWindowRect(item.Handle, out RECT rect))
        {
            x.Value = Clamp(rect.Left, x.Minimum, x.Maximum);
            y.Value = Clamp(rect.Top, y.Minimum, y.Maximum);
            w.Value = Clamp(rect.Right - rect.Left, w.Minimum, w.Maximum);
            h.Value = Clamp(rect.Bottom - rect.Top, h.Minimum, h.Maximum);
        }
        return card;
    }

    private static decimal Clamp(int value, decimal min, decimal max) => Math.Min(max, Math.Max(min, value));

    private static void AddField(Control parent, string label, Control input, int left)
    {
        parent.Controls.Add(new Label { Text = label, Left = left, Top = 23, Width = 82, Height = 16, ForeColor = Color.DimGray });
        parent.Controls.Add(input);
    }

    private void UpdateCoordinates()
    {
        foreach (Control control in rows.Controls)
        {
            if (control is not Panel card || card.Controls.Count == 0) continue;
            // 每次刷新时更新底部的真实屏幕坐标文字；输入框数值不会被自动覆盖。
            var name = card.Controls.OfType<Label>().FirstOrDefault(l => l.Top == 7);
            if (name == null) continue;
            string title = name.Text.Split(new[] { "  [" }, StringSplitOptions.None)[0];
            CapturedWindow? item = captured.FirstOrDefault(c => c.Title == title);
            var coords = card.Controls.OfType<Label>().FirstOrDefault(l => l.Top == 76);
            if (coords != null && item != null) coords.Text = GetBoundsText(item.Handle);
        }
    }

    private static string GetBoundsText(IntPtr hwnd)
    {
        if (!IsWindow(hwnd)) return "窗口已关闭";
        if (!GetWindowRect(hwnd, out RECT r)) return "无法读取窗口坐标";
        return $"当前屏幕坐标：X={r.Left}, Y={r.Top}  |  尺寸：{r.Right - r.Left} × {r.Bottom - r.Top}";
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        CancelCapture(false);
        refreshTimer.Stop();
        base.OnFormClosed(e);
    }

    private static string ReadWindowTitle(IntPtr hwnd)
    {
        int length = GetWindowTextLength(hwnd);
        if (length <= 0) return "未命名窗口";
        var builder = new StringBuilder(length + 1);
        GetWindowText(hwnd, builder, builder.Capacity);
        string title = builder.ToString().Trim();
        return string.IsNullOrWhiteSpace(title) ? "未命名窗口" : title;
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData; public uint flags; public uint time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left; public int Top; public int Right; public int Bottom; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc callback, IntPtr hMod, uint threadId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)] private static extern IntPtr GetModuleHandle(string? moduleName);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern IntPtr LoadCursor(IntPtr instance, IntPtr cursorName);
    [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
