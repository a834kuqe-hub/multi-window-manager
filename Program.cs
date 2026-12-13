
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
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

public class MainForm : Form
{
    private readonly List<string> scripts = new();
    private readonly FlowLayoutPanel windows = new();
    private readonly ListBox scriptList = new();
    private readonly Label status = new();

    public MainForm()
    {
        Text = "多窗口话术管理器";
        Size = new Size(1100, 720);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(850, 550);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 55,
            Padding = new Padding(10),
            WrapContents = false
        };

        var importButton = new Button { Text = "导入 TXT", Width = 110, Height = 32 };
        importButton.Click += ImportScripts;

        var addButton = new Button { Text = "添加任务窗口", Width = 130, Height = 32 };
        addButton.Click += (_, _) => AddTaskWindow();

        status.AutoSize = true;
        status.Padding = new Padding(12, 9, 0, 0);
        status.Text = "尚未导入话术";

        toolbar.Controls.Add(importButton);
        toolbar.Controls.Add(addButton);
        toolbar.Controls.Add(status);

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            SplitterDistance = 300
        };

        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10) };
        left.Controls.Add(new Label
        {
            Text = "话术库",
            Dock = DockStyle.Top,
            Height = 30,
            Font = new Font("Microsoft YaHei", 11, FontStyle.Bold)
        });

        scriptList.Dock = DockStyle.Fill;
        scriptList.HorizontalScrollbar = true;
        left.Controls.Add(scriptList);
        split.Panel1.Controls.Add(left);

        windows.Dock = DockStyle.Fill;
        windows.AutoScroll = true;
        windows.Padding = new Padding(10);
        split.Panel2.Controls.Add(windows);

        Controls.Add(split);
        Controls.Add(toolbar);

        AddTaskWindow();
    }

    private void ImportScripts(object? sender, EventArgs e)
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
            string content = File.ReadAllText(file);
            string normalized = content.Replace("\r\n", "\n").Trim();

            if (string.IsNullOrWhiteSpace(normalized)) continue;

            var blocks = normalized
                .Split(new[] { "\n\n" }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .ToList();

            if (blocks.Count <= 1)
            {
                blocks = normalized.Split('\n')
                    .Select(x => x.Trim())
                    .Where(x => x.Length > 0)
                    .ToList();
            }

            scripts.AddRange(blocks);
            added += blocks.Count;
        }

        scriptList.Items.Clear();

        for (int i = 0; i < scripts.Count; i++)
            scriptList.Items.Add($"话术 {i + 1}");

        status.Text = $"已导入 {added} 条话术，共 {scripts.Count} 条";
    }

    private void AddTaskWindow()
    {
        int number = windows.Controls.Count + 1;

        var card = new Panel
        {
            Width = 340,
            Height = 360,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(8),
            Padding = new Padding(10)
        };

        var title = new Label
        {
            Text = $"任务窗口 {number}",
            Dock = DockStyle.Top,
            Height = 30,
            Font = new Font("Microsoft YaHei", 10, FontStyle.Bold)
        };

        var selector = new ComboBox
        {
            Dock = DockStyle.Top,
            DropDownStyle = ComboBoxStyle.DropDownList
        };

        var preview = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ScrollBars = ScrollBars.Vertical
        };

        void RefreshScripts()
        {
            selector.Items.Clear();
            foreach (var item in scripts)
                selector.Items.Add(item.Length > 35 ? item[..35] + "..." : item);

            if (selector.Items.Count > 0)
                selector.SelectedIndex = 0;
        }

        selector.SelectedIndexChanged += (_, _) =>
        {
            int index = selector.SelectedIndex;
            if (index >= 0 && index < scripts.Count)
                preview.Text = scripts[index];
        };

        var copy = new Button { Text = "复制话术", Width = 90, Height = 32 };
        copy.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(preview.Text))
            {
                Clipboard.SetText(preview.Text);
                MessageBox.Show("已复制，可以粘贴到聊天窗口。");
            }
        };

        var start = new Button { Text = "开始", Width = 65, Height = 32 };
        var pause = new Button { Text = "暂停", Width = 65, Height = 32 };
        var stop = new Button { Text = "停止", Width = 65, Height = 32 };
        var state = new Label
        {
            Text = "状态：待开始",
            AutoSize = true,
            Padding = new Padding(5, 8, 0, 0)
        };

        start.Click += (_, _) => state.Text = "状态：进行中";
        pause.Click += (_, _) => state.Text = "状态：已暂停";
        stop.Click += (_, _) => state.Text = "状态：已停止";

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 85,
            FlowDirection = FlowDirection.LeftToRight
        };

        buttons.Controls.Add(copy);
        buttons.Controls.Add(start);
        buttons.Controls.Add(pause);
        buttons.Controls.Add(stop);
        buttons.Controls.Add(state);

        card.Controls.Add(preview);
        card.Controls.Add(buttons);
        card.Controls.Add(selector);
        card.Controls.Add(title);

        windows.Controls.Add(card);
        RefreshScripts();
    }
}
