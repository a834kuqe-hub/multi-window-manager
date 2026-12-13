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
    public IntPtr Handle { get; init; }
    public IntPtr OriginalParent { get; init; }
    public IntPtr OriginalStyle { get; init; }
    public IntPtr OriginalExStyle { get; init; }
    public Rectangle OriginalBounds { get; init; }
    public string Title { get; init; } = "";
    public string ProcessName { get; init; } = "";
    public Panel Card { get; init; } = null!;
    public Panel Host { get; init; } = null!;
    public Label CoordinateLabel { get; init; } = null!;
    public TextBox XBox { get; init; } = null!;
    public TextBox YBox { get; init; } = null!;
    public NumericUpDown FrequencySeconds { get; init; } = null!;
    public Label CountdownLabel { get; init; } = null!;
    public DateTime NextReminder { get; set; }
}

public sealed class MainForm : Form
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const long WS_CHILD = 0x40000000L;
    private const long WS_POPUP = unchecked((long)0x80000000);
    private const long WS_CAPTION = 0x00C00000L;
    private const long WS_THICKFRAME = 0x00040000L;
    private const long WS_MINIMIZEBOX = 0x00020000L;
    private const long WS_MAXIMIZEBOX = 0x00010000L;
    private const long WS_SYSMENU = 0x00080000L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const long WS_EX_WINDOWEDGE = 0x00000100L;
    private const int SW_RESTORE = 9;
    private const int GA_ROOT = 2;

    private readonly FlowLayoutPanel windowArea = new();
    private readonly ListBox scriptList = new();
    private readonly TextBox scriptPreview = new();
    private readonly Label statusLabel = new();
    private readonly Label logLabel = new();
    private readonly System.Windows.Forms.Timer coordinateTimer = new();
    private readonly System.Windows.Forms.Timer frequencyTimer = new();
    private readonly List<CapturedWindow> captured = new();
    private readonly List<string> scripts = new();
    private LowLevelMouseProc? mouseHookCallback;
    private IntPtr mouseHook = IntPtr.Zero;
    private bool capturePending;
    private bool started;
    private bool paused;

    public MainForm()
    {
        Text = "多窗口管理器";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1360, 850);
        MinimumSize = new Size(1050, 650);
        Font = new Font("Microsoft YaHei UI", 9F);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 48,
            Padding = new Padding(8, 7, 4, 2),
            WrapContents = false
        };
        var grabButton = MakeButton("抓取窗口", 105);
        grabButton.Click += (_, _) => BeginCapture();
        var startButton = MakeButton("开始", 75);
        startButton.Click += (_, _) => StartWork();
        var pauseButton = MakeButton("暂停", 75);
        pauseButton.Click += (_, _) => PauseWork();
        var stopButton = MakeButton("停止", 75);
        stopButton.Click += (_, _) => StopWork();
        var importButton = MakeButton("导入 TXT", 90);
        importButton.Click += (_, _) => ImportScripts();
        var detachButton = MakeButton("释放全部窗口", 110);
        detachButton.Click += (_, _) => DetachAll();
        toolbar.Controls.AddRange(new Control[] { grabButton, startButton, pauseButton, stopButton, importButton, detachButton });

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Vertical,
            SplitterDistance = 1030,
            FixedPanel = FixedPanel.Panel2
        };
        split.Panel1.Padding = new Padding(8);
        split.Panel2.Padding = new Padding(8);

        var heading = new Label
        {
            Text = "已抓取的真实窗口（点击“抓取窗口”后，再点击桌面上的目标窗口）",
            Dock = DockStyle.Top,
            Height = 30,
            Font = new Font(Font, FontStyle.Bold)
        };
        windowArea.Dock = DockStyle.Fill;
        windowArea.AutoScroll = true;
        windowArea.WrapContents = true;
        windowArea.FlowDirection = FlowDirection.LeftToRight;
        windowArea.Padding = new Padding(4);
        split.Panel1.Controls.Add(windowArea);
        split.Panel1.Controls.Add(heading);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        var scriptHeading = new Label { Text = "话术列表（紧凑）", Dock = DockStyle.Fill, Font = new Font(Font, FontStyle.Bold) };
        scriptList.Dock = DockStyle.Fill;
        scriptList.IntegralHeight = false;
        scriptList.SelectedIndexChanged += (_, _) =>
        {
            int index = scriptList.SelectedIndex;
            if (index >= 0 && index < scripts.Count) scriptPreview.Text = scripts[index];
        };
        var previewGroup = new GroupBox { Text = "话术预览 / 复制", Dock = DockStyle.Fill, Padding = new Padding(6) };
        scriptPreview.Dock = DockStyle.Fill;
        scriptPreview.Multiline = true;
        scriptPreview.ReadOnly = true;
        scriptPreview.ScrollBars = ScrollBars.Vertical;
        var copyButton = MakeButton("复制话术", 90);
        copyButton.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(scriptPreview.Text))
            {
                Clipboard.SetText(scriptPreview.Text);
                Log("话术已复制，可手动粘贴发送。");
            }
        };
        var previewLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        previewLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        previewLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
        previewLayout.Controls.Add(scriptPreview, 0, 0);
        var copyRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        copyRow.Controls.Add(copyButton);
        previewLayout.Controls.Add(copyRow, 0, 1);
        previewGroup.Controls.Add(previewLayout);
        right.Controls.Add(scriptHeading, 0, 0);
        right.Controls.Add(scriptList, 0, 1);
        right.Controls.Add(previewGroup, 0, 2);
        split.Panel2.Controls.Add(right);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8, 4, 8, 4) };
        statusLabel.Dock = DockStyle.Top;
        statusLabel.Height = 20;
        statusLabel.Text = "就绪：点击“抓取窗口”，然后点击桌面上的聊天窗口。";
        logLabel.Dock = DockStyle.Bottom;
        logLabel.Height = 20;
        logLabel.ForeColor = Color.DimGray;
        logLabel.Text = "操作记录：尚无操作";
        bottom.Controls.Add(statusLabel);
        bottom.Controls.Add(logLabel);

        Controls.Add(split);
        Controls.Add(bottom);
        Controls.Add(toolbar);

        coordinateTimer.Interval = 700;
        coordinateTimer.Tick += (_, _) => RefreshCoordinates();
        coordinateTimer.Start();
        frequencyTimer.Interval = 1000;
        frequencyTimer.Tick += (_, _) => RefreshFrequencyReminders();
        frequencyTimer.Start();
        FormClosing += (_, _) =>
        {
            if (capturePending) CancelCapture();
            RestoreAllWindows();
        };
    }

    private static Button MakeButton(string text, int width) => new()
    {
        Text = text,
        Width = width,
        Height = 30,
        Margin = new Padding(3)
    };

    private void BeginCapture()
    {
        if (capturePending) return;
        capturePending = true;
        Cursor = Cursors.Cross;
        statusLabel.Text = "抓取模式：请将鼠标移到要抓取的聊天窗口上，单击一次。按 Esc 取消。";
        Log("已进入抓取模式，等待鼠标选择目标窗口。");
        mouseHookCallback = MouseHookHandler;
        using Process process = Process.GetCurrentProcess();
        using ProcessModule module = process.MainModule!;
        mouseHook = SetWindowsHookEx(WH_MOUSE_LL, mouseHookCallback,
            GetModuleHandle(module.ModuleName), 0);
        if (mouseHook == IntPtr.Zero)
        {
            capturePending = false;
            Cursor = Cursors.Default;
            statusLabel.Text = "无法启动鼠标抓取钩子，请检查系统权限。";
            Log("抓取失败：无法安装鼠标钩子。");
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

    private void CancelCapture()
    {
        capturePending = false;
        Cursor = Cursors.Default;
        if (mouseHook != IntPtr.Zero) UnhookWindowsHookEx(mouseHook);
        mouseHook = IntPtr.Zero;
        KeyDown -= CaptureEscapeKeyDown;
        statusLabel.Text = "已取消抓取。";
        Log("用户取消了窗口抓取。");
    }

    private IntPtr MouseHookHandler(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && wParam == (IntPtr)WM_LBUTTONDOWN && capturePending)
        {
            MSLLHOOKSTRUCT info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            BeginInvoke(new Action(() => CaptureAtPoint(info.pt.X, info.pt.Y)));
            CancelCapture();
            return (IntPtr)1;
        }
        return CallNextHookEx(mouseHook, code, wParam, lParam);
    }

    private void CaptureAtPoint(int x, int y)
    {
        POINT point = new() { X = x, Y = y };
        IntPtr hit = WindowFromPoint(point);
        if (hit == IntPtr.Zero)
        {
            Log("没有识别到窗口，请重新抓取。");
            return;
        }
        IntPtr target = GetAncestor(hit, GA_ROOT);
        if (target == IntPtr.Zero) target = hit;
        if (target == Handle || IsChild(Handle, target))
        {
            Log("你点击的是管理器自身，请重新点击外部聊天窗口。");
            return;
        }
        if (captured.Any(c => c.Handle == target))
        {
            Log("这个窗口已经抓取过了。");
            return;
        }
        if (!IsWindow(target) || !IsWindowVisible(target))
        {
            Log("目标不是可见的有效窗口，请重新抓取。");
            return;
        }
        EmbedWindow(target);
    }

    private void EmbedWindow(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out RECT rect))
        {
            Log("无法读取目标窗口位置，抓取失败。");
            return;
        }
        string title = ReadWindowTitle(hwnd);
        GetWindowThreadProcessId(hwnd, out uint pid);
        string processName = "未知进程";
        try { processName = Process.GetProcessById((int)pid).ProcessName; } catch { }

        IntPtr originalParent = GetParent(hwnd);
        IntPtr originalStyle = GetWindowLongPtr(hwnd, GWL_STYLE);
        IntPtr originalExStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
        var card = new Panel
        {
            Width = 485,
            Height = 355,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(6),
            BackColor = SystemColors.Control
        };
        var header = new Panel { Dock = DockStyle.Top, Height = 62, Padding = new Padding(5) };
        var titleLabel = new Label
        {
            Text = $"{title}  [{processName}]",
            Dock = DockStyle.Top,
            Height = 20,
            AutoEllipsis = true,
            Font = new Font(Font, FontStyle.Bold)
        };
        var coordinateLabel = new Label { Dock = DockStyle.Bottom, Height = 18, ForeColor = Color.DarkSlateBlue };
        var xBox = new TextBox { Width = 58, Height = 23 };
        var yBox = new TextBox { Width = 58, Height = 23 };
        var applyButton = MakeButton("应用 XY", 76);
        var frequencySeconds = new NumericUpDown { Minimum = 5, Maximum = 3600, Value = 30, Width = 66, Increment = 5 };
        var countdownLabel = new Label { AutoSize = true, Padding = new Padding(2, 5, 0, 0), ForeColor = Color.DarkGreen, Text = "间隔提醒：未开始" };
        var frequencyRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 28, WrapContents = false };
        frequencyRow.Controls.Add(new Label { Text = "操作间隔(秒)", AutoSize = true, Padding = new Padding(0, 5, 0, 0) });
        frequencyRow.Controls.Add(frequencySeconds);
        frequencyRow.Controls.Add(countdownLabel);
        var coordinateRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 28, WrapContents = false };
        coordinateRow.Controls.Add(new Label { Text = "X", AutoSize = true, Padding = new Padding(0, 5, 0, 0) });
        coordinateRow.Controls.Add(xBox);
        coordinateRow.Controls.Add(new Label { Text = "Y", AutoSize = true, Padding = new Padding(0, 5, 0, 0) });
        coordinateRow.Controls.Add(yBox);
        coordinateRow.Controls.Add(applyButton);
        header.Controls.Add(titleLabel);
        header.Controls.Add(coordinateLabel);
        header.Controls.Add(coordinateRow);
        header.Controls.Add(frequencyRow);
        header.Height = 90;
        card.Height = 385;
        var host = new Panel { Dock = DockStyle.Fill, BackColor = Color.Black, BorderStyle = BorderStyle.FixedSingle };
        card.Controls.Add(host);
        card.Controls.Add(header);

        var item = new CapturedWindow
        {
            Handle = hwnd,
            OriginalParent = originalParent,
            OriginalStyle = originalStyle,
            OriginalExStyle = originalExStyle,
            OriginalBounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom),
            Title = title,
            ProcessName = processName,
            Card = card,
            Host = host,
            CoordinateLabel = coordinateLabel,
            XBox = xBox,
            YBox = yBox,
            FrequencySeconds = frequencySeconds,
            CountdownLabel = countdownLabel
        };
        applyButton.Click += (_, _) => ApplyXY(item);
        card.Disposed += (_, _) => { };
        windowArea.Controls.Add(card);
        captured.Add(item);

        long style = originalStyle.ToInt64();
        style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
        style |= WS_CHILD;
        SetWindowLongPtr(hwnd, GWL_STYLE, new IntPtr(style));
        long exStyle = originalExStyle.ToInt64();
        exStyle &= ~(WS_EX_APPWINDOW | WS_EX_WINDOWEDGE);
        SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
        Marshal.SetLastPInvokeError(0);
        IntPtr previousParent = SetParent(hwnd, host.Handle);
        int parentError = Marshal.GetLastWin32Error();
        if (previousParent == IntPtr.Zero && parentError != 0)
        {
            SetWindowLongPtr(hwnd, GWL_STYLE, originalStyle);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, originalExStyle);
            windowArea.Controls.Remove(card);
            card.Dispose();
            MessageBox.Show($"Windows 未能将此软件窗口嵌入管理器。错误代码：{parentError}。该软件可能不支持嵌入。",
                "抓取失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Log("窗口嵌入失败；目标软件可能不支持作为子窗口运行。");
            return;
        }
        ShowWindow(hwnd, SW_RESTORE);
        ResizeEmbeddedWindow(item);
        host.Resize += (_, _) => ResizeEmbeddedWindow(item);
        host.HandleCreated += (_, _) => ResizeEmbeddedWindow(item);
        xBox.Text = rect.Left.ToString();
        yBox.Text = rect.Top.ToString();
        RefreshCoordinates();
        Log($"已将真实窗口抓取到管理器：{title}。如果目标软件不支持嵌入，可能显示异常，可点击“释放全部窗口”恢复。");
    }

    private void ResizeEmbeddedWindow(CapturedWindow item)
    {
        if (!IsWindow(item.Handle) || item.Host.IsDisposed || !item.Host.IsHandleCreated) return;
        SetWindowPos(item.Handle, IntPtr.Zero, 0, 0,
            Math.Max(100, item.Host.ClientSize.Width), Math.Max(80, item.Host.ClientSize.Height),
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private void ApplyXY(CapturedWindow item)
    {
        if (!int.TryParse(item.XBox.Text, out int x) || !int.TryParse(item.YBox.Text, out int y))
        {
            MessageBox.Show("请输入有效的整数 X、Y 坐标。", "坐标错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        // 嵌入状态下，XY 表示窗口在管理器客户区内的位置；通常设为 0,0 以填满卡片。
        SetWindowPos(item.Handle, IntPtr.Zero, x, y,
            Math.Max(100, item.Host.ClientSize.Width - x), Math.Max(80, item.Host.ClientSize.Height - y),
            SWP_NOZORDER | SWP_NOACTIVATE);
        Log($"已调整 {item.Title} 的嵌入坐标：X={x}, Y={y}。");
    }

    private void RefreshCoordinates()
    {
        foreach (CapturedWindow item in captured.ToArray())
        {
            if (!IsWindow(item.Handle))
            {
                item.CoordinateLabel.Text = "窗口已关闭";
                continue;
            }
            if (GetWindowRect(item.Handle, out RECT r))
            {
                item.CoordinateLabel.Text = $"当前屏幕坐标：X={r.Left}, Y={r.Top}  |  尺寸：{r.Right - r.Left} × {r.Bottom - r.Top}";
            }
        }
    }

    private void StartWork()
    {
        if (captured.Count == 0)
        {
            Log("尚未抓取窗口，请先点击“抓取窗口”。");
            return;
        }
        started = true;
        paused = false;
        foreach (CapturedWindow item in captured)
        {
            item.NextReminder = DateTime.Now.AddSeconds((double)item.FrequencySeconds.Value);
            item.CountdownLabel.Text = "下一次提醒：" + item.NextReminder.ToString("HH:mm:ss");
        }
        statusLabel.Text = $"运行中：正在管理 {captured.Count} 个已抓取窗口。发送操作仍由你手动完成。";
        Log("已开始多窗口管理。");
    }

    private void PauseWork()
    {
        if (!started) { Log("当前没有正在运行的任务。"); return; }
        paused = true;
        foreach (CapturedWindow item in captured) item.CountdownLabel.Text = "已暂停";
        statusLabel.Text = "已暂停。抓取的窗口保持显示，不会自动发送消息。";
        Log("已暂停管理任务。");
    }

    private void StopWork()
    {
        started = false;
        paused = false;
        foreach (CapturedWindow item in captured) item.CountdownLabel.Text = "已停止";
        statusLabel.Text = "已停止管理任务。抓取的窗口仍保留在管理器内。";
        Log("已停止管理任务；如需恢复桌面窗口，请点击“释放全部窗口”。");
    }

    private void RefreshFrequencyReminders()
    {
        if (!started || paused) return;
        DateTime now = DateTime.Now;
        foreach (CapturedWindow item in captured)
        {
            if (item.NextReminder == DateTime.MinValue) continue;
            TimeSpan remaining = item.NextReminder - now;
            if (remaining <= TimeSpan.Zero)
            {
                Log($"{item.Title}：已到人工操作提醒时间，请确认后再进行下一步。");
                item.NextReminder = now.AddSeconds((double)item.FrequencySeconds.Value);
            }
            int seconds = Math.Max(0, (int)Math.Ceiling((item.NextReminder - now).TotalSeconds));
            item.CountdownLabel.Text = $"下次提醒：{seconds}s";
        }
    }

    private void DetachAll()
    {
        StopWork();
        RestoreAllWindows();
        windowArea.Controls.Clear();
        captured.Clear();
        statusLabel.Text = "已释放全部窗口，真实窗口已恢复到桌面。";
        Log("已释放全部抓取窗口。");
    }

    private void RestoreAllWindows()
    {
        foreach (CapturedWindow item in captured.ToArray()) RestoreWindow(item);
    }

    private void RestoreWindow(CapturedWindow item)
    {
        if (!IsWindow(item.Handle)) return;
        SetParent(item.Handle, item.OriginalParent);
        SetWindowLongPtr(item.Handle, GWL_STYLE, item.OriginalStyle);
        SetWindowLongPtr(item.Handle, GWL_EXSTYLE, item.OriginalExStyle);
        SetWindowPos(item.Handle, IntPtr.Zero, item.OriginalBounds.Left, item.OriginalBounds.Top,
            item.OriginalBounds.Width, item.OriginalBounds.Height, SWP_NOZORDER | SWP_NOACTIVATE);
        ShowWindow(item.Handle, SW_RESTORE);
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
            string content = File.ReadAllText(file, Encoding.UTF8).Trim();
            if (string.IsNullOrWhiteSpace(content)) continue;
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
        logLabel.Text = "操作记录：" + message;
        if (!capturePending && !started) statusLabel.Text = message;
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
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr child);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetParent(IntPtr child, IntPtr newParent);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
}
