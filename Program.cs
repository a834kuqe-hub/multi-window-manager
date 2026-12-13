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
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

internal sealed class WindowItem
{
    public IntPtr Handle { get; init; }
    public string Title { get; init; } = "";
    public string ProcessName { get; init; } = "";
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
}

public sealed class MainForm : Form
{
    private readonly ListView windowList = new();
    private readonly TextBox xBox = new();
    private readonly TextBox yBox = new();
    private readonly TextBox widthBox = new();
    private readonly TextBox heightBox = new();
    private readonly ListBox scriptList = new();
    private readonly TextBox scriptPreview = new();
    private readonly Label status = new();
    private readonly System.Windows.Forms.Timer refreshTimer = new();
    private readonly Dictionary<IntPtr, WindowItem> currentWindows = new();
    private readonly List<string> scripts = new();
    private bool refreshing;

    public MainForm()
    {
        Text = "多窗口管理器 - 真实窗口抓取与 XY 坐标控制";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1200, 760);
        MinimumSize = new Size(950, 600);
        Font = new Font("Microsoft YaHei UI", 9F);

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(8, 7, 4, 2), WrapContents = false };
        var scanButton = MakeButton("扫描 / 刷新窗口", 125);
        scanButton.Click += (_, _) => ScanWindows();
        var arrangeButton = MakeButton("网格排列", 90);
        arrangeButton.Click += (_, _) => ArrangeSelectedOrAll();
        var activateButton = MakeButton("激活窗口", 85);
        activateButton.Click += (_, _) => ActivateSelected();
        var importButton = MakeButton("导入 TXT", 85);
        importButton.Click += (_, _) => ImportScripts();
        toolbar.Controls.AddRange(new Control[] { scanButton, arrangeButton, activateButton, importButton });

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterDistance = 850, FixedPanel = FixedPanel.Panel2 };
        split.Panel1.Padding = new Padding(8);
        split.Panel2.Padding = new Padding(8);

        var windowHeading = new Label { Text = "电脑中已打开的真实窗口（双击可激活）", Dock = DockStyle.Top, Height = 28, Font = new Font(Font, FontStyle.Bold) };
        ConfigureWindowList();
        var windowPanel = new Panel { Dock = DockStyle.Fill };
        windowPanel.Controls.Add(windowList);
        windowPanel.Controls.Add(windowHeading);
        windowList.Dock = DockStyle.Fill;
        split.Panel1.Controls.Add(windowPanel);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 155));
        right.Controls.Add(BuildCoordinatePanel(), 0, 0);
        right.Controls.Add(BuildScriptPanel(), 0, 1);
        right.Controls.Add(BuildPreviewPanel(), 0, 2);
        split.Panel2.Controls.Add(right);

        status.Dock = DockStyle.Bottom;
        status.Height = 26;
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Padding = new Padding(8, 0, 0, 0);
        status.Text = "就绪。点击“扫描 / 刷新窗口”抓取桌面真实窗口。";

        Controls.Add(split);
        Controls.Add(status);
        Controls.Add(toolbar);

        windowList.SelectedIndexChanged += (_, _) => LoadSelectedCoordinates();
        windowList.DoubleClick += (_, _) => ActivateSelected();
        refreshTimer.Interval = 1800;
        refreshTimer.Tick += (_, _) => ScanWindows(quiet: true);
        Shown += (_, _) => ScanWindows();
        FormClosed += (_, _) => refreshTimer.Dispose();
        refreshTimer.Start();
    }

    private static Button MakeButton(string text, int width) => new() { Text = text, Width = width, Height = 30, Margin = new Padding(3) };

    private void ConfigureWindowList()
    {
        windowList.View = View.Details;
        windowList.FullRowSelect = true;
        windowList.GridLines = true;
        windowList.HideSelection = false;
        windowList.MultiSelect = true;
        windowList.Columns.Add("窗口标题", 300);
        windowList.Columns.Add("进程", 130);
        windowList.Columns.Add("X", 65);
        windowList.Columns.Add("Y", 65);
        windowList.Columns.Add("宽", 65);
        windowList.Columns.Add("高", 65);
        windowList.Columns.Add("窗口句柄", 145);
    }

    private Control BuildCoordinatePanel()
    {
        var group = new GroupBox { Text = "选中窗口的位置与尺寸（桌面像素）", Dock = DockStyle.Fill, Padding = new Padding(8) };
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 3 };
        for (int i = 0; i < 4; i++) table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        table.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        AddField(table, "X", xBox, 0); AddField(table, "Y", yBox, 1); AddField(table, "宽度", widthBox, 2); AddField(table, "高度", heightBox, 3);
        var apply = MakeButton("应用坐标 / 尺寸", 145);
        apply.Click += (_, _) => ApplyCoordinates();
        var row = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight };
        row.Controls.Add(apply);
        var hint = new Label { Text = "选择左侧窗口后修改；多选时可批量移动。", AutoSize = true, Padding = new Padding(4, 8, 0, 0) };
        row.Controls.Add(hint);
        table.Controls.Add(row, 0, 2); table.SetColumnSpan(row, 4);
        group.Controls.Add(table);
        return group;
    }

    private static void AddField(TableLayoutPanel table, string label, TextBox box, int column)
    {
        table.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, column, 0);
        box.Dock = DockStyle.Fill;
        table.Controls.Add(box, column, 1);
    }

    private Control BuildScriptPanel()
    {
        var group = new GroupBox { Text = "话术列表", Dock = DockStyle.Fill, Padding = new Padding(6) };
        scriptList.Dock = DockStyle.Fill;
        scriptList.IntegralHeight = false;
        scriptList.SelectedIndexChanged += (_, _) =>
        {
            int i = scriptList.SelectedIndex;
            if (i >= 0 && i < scripts.Count) scriptPreview.Text = scripts[i];
        };
        group.Controls.Add(scriptList);
        return group;
    }

    private Control BuildPreviewPanel()
    {
        var group = new GroupBox { Text = "话术预览 / 复制", Dock = DockStyle.Fill, Padding = new Padding(6) };
        scriptPreview.Dock = DockStyle.Fill;
        scriptPreview.Multiline = true;
        scriptPreview.ReadOnly = true;
        scriptPreview.ScrollBars = ScrollBars.Vertical;
        var copy = MakeButton("复制话术", 90);
        copy.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(scriptPreview.Text)) { Clipboard.SetText(scriptPreview.Text); status.Text = "话术已复制，可手动粘贴发送。"; }
        };
        var panel = new Panel { Dock = DockStyle.Fill };
        panel.Controls.Add(scriptPreview);
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 34 };
        bottom.Controls.Add(copy);
        panel.Controls.Add(bottom);
        group.Controls.Add(panel);
        return group;
    }

    private void ScanWindows(bool quiet = false)
    {
        if (IsDisposed || refreshing) return;
        refreshing = true;
        try
        {
            var found = new List<WindowItem>();
            EnumWindows((hwnd, _) =>
            {
                if (!IsWindowVisible(hwnd) || hwnd == Handle) return true;
                int length = GetWindowTextLength(hwnd);
                if (length <= 0) return true;
                var title = new StringBuilder(length + 1);
                GetWindowText(hwnd, title, title.Capacity);
                string name = title.ToString().Trim();
                if (string.IsNullOrWhiteSpace(name)) return true;
                GetWindowThreadProcessId(hwnd, out uint pid);
                string process = "未知";
                try { process = Process.GetProcessById((int)pid).ProcessName; } catch { }
                if (pid == (uint)Environment.ProcessId) return true;
                if (!GetWindowRect(hwnd, out RECT rect)) return true;
                int w = rect.Right - rect.Left, h = rect.Bottom - rect.Top;
                if (w <= 0 || h <= 0) return true;
                found.Add(new WindowItem { Handle = hwnd, Title = name, ProcessName = process, X = rect.Left, Y = rect.Top, Width = w, Height = h });
                return true;
            }, IntPtr.Zero);

            IntPtr selected = SelectedHandle();
            currentWindows.Clear();
            foreach (var item in found) currentWindows[item.Handle] = item;
            windowList.BeginUpdate();
            windowList.Items.Clear();
            foreach (var item in found.OrderBy(x => x.Title))
            {
                var row = new ListViewItem(TrimTitle(item.Title));
                row.SubItems.Add(item.ProcessName);
                row.SubItems.Add(item.X.ToString()); row.SubItems.Add(item.Y.ToString());
                row.SubItems.Add(item.Width.ToString()); row.SubItems.Add(item.Height.ToString());
                row.SubItems.Add("0x" + item.Handle.ToInt64().ToString("X"));
                row.Tag = item.Handle;
                windowList.Items.Add(row);
                if (item.Handle == selected) row.Selected = true;
            }
            windowList.EndUpdate();
            if (!quiet || found.Count == 0) status.Text = $"已抓取 {found.Count} 个真实窗口。坐标为窗口左上角的屏幕 X / Y。";
            if (windowList.SelectedItems.Count > 0) LoadSelectedCoordinates();
        }
        finally { refreshing = false; }
    }

    private static string TrimTitle(string value) => value.Length > 70 ? value[..67] + "..." : value;

    private IntPtr SelectedHandle()
    {
        if (windowList.SelectedItems.Count == 0) return IntPtr.Zero;
        return windowList.SelectedItems[0].Tag is IntPtr h ? h : IntPtr.Zero;
    }

    private void LoadSelectedCoordinates()
    {
        IntPtr handle = SelectedHandle();
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out RECT r)) return;
        xBox.Text = r.Left.ToString(); yBox.Text = r.Top.ToString();
        widthBox.Text = (r.Right - r.Left).ToString(); heightBox.Text = (r.Bottom - r.Top).ToString();
    }

    private void ApplyCoordinates()
    {
        if (windowList.SelectedItems.Count == 0) { status.Text = "请先在左侧选择一个或多个真实窗口。"; return; }
        if (!int.TryParse(xBox.Text, out int x) || !int.TryParse(yBox.Text, out int y) ||
            !int.TryParse(widthBox.Text, out int w) || !int.TryParse(heightBox.Text, out int h) || w < 100 || h < 80)
        { MessageBox.Show("请填写有效的 X、Y、宽度和高度（宽至少 100，高至少 80）。"); return; }
        int moved = 0;
        foreach (ListViewItem row in windowList.SelectedItems)
        {
            if (row.Tag is not IntPtr hwnd || !IsWindow(hwnd)) continue;
            if (SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_NOACTIVATE)) moved++;
        }
        status.Text = $"已对 {moved} 个真实窗口应用位置和尺寸。";
        ScanWindows(quiet: true);
    }

    private void ActivateSelected()
    {
        IntPtr hwnd = SelectedHandle();
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) { status.Text = "请先选择一个窗口。"; return; }
        ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
        status.Text = "已尝试激活所选真实窗口。";
    }

    private void ArrangeSelectedOrAll()
    {
        var targets = windowList.SelectedItems.Count > 0
            ? windowList.SelectedItems.Cast<ListViewItem>().Select(i => (IntPtr)i.Tag!).ToList()
            : windowList.Items.Cast<ListViewItem>().Select(i => (IntPtr)i.Tag!).ToList();
        targets = targets.Where(IsWindow).ToList();
        if (targets.Count == 0) { status.Text = "没有可排列的窗口，请先扫描。"; return; }
        Rectangle area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1200, 800);
        int columns = (int)Math.Ceiling(Math.Sqrt(targets.Count));
        int rows = (int)Math.Ceiling(targets.Count / (double)columns);
        int cellW = Math.Max(240, area.Width / columns);
        int cellH = Math.Max(180, area.Height / rows);
        for (int i = 0; i < targets.Count; i++)
        {
            int col = i % columns, row = i / columns;
            SetWindowPos(targets[i], IntPtr.Zero, area.Left + col * cellW, area.Top + row * cellH,
                cellW, cellH, SWP_NOZORDER | SWP_NOACTIVATE);
        }
        status.Text = $"已排列 {targets.Count} 个窗口。";
        ScanWindows(quiet: true);
    }

    private void ImportScripts()
    {
        using var dialog = new OpenFileDialog { Filter = "TXT 文件 (*.txt)|*.txt", Multiselect = true, Title = "选择话术 TXT 文件" };
        if (dialog.ShowDialog() != DialogResult.OK) return;
        int added = 0;
        foreach (string file in dialog.FileNames)
        {
            string content = File.ReadAllText(file, Encoding.UTF8).Trim();
            if (string.IsNullOrWhiteSpace(content)) continue;
            var blocks = content.Replace("\r\n", "\n").Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            if (blocks.Count <= 1) blocks = content.Replace("\r\n", "\n").Split('\n').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            scripts.AddRange(blocks); added += blocks.Count;
        }
        scriptList.Items.Clear();
        for (int i = 0; i < scripts.Count; i++) scriptList.Items.Add($"话术 {i + 1}");
        status.Text = $"导入完成：新增 {added} 条，当前共 {scripts.Count} 条话术。";
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    private const uint SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    private const int SW_RESTORE = 9;
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
}


