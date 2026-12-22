namespace AudioSwitch;

internal enum DeviceFilter { All, Selected, Online, Offline }

internal sealed class DeviceSelectionForm : ChromeForm
{
    private readonly List<OutputDevice> selected;
    private List<OutputDevice> available;
    private readonly FlowLayoutPanel rows = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    private readonly TextBox search = new() { Dock = DockStyle.Fill, PlaceholderText = "搜索设备名称…", AccessibleName = "搜索输出设备", BorderStyle = BorderStyle.None, BackColor = Color.White };
    private readonly Label count = new() { Dock = DockStyle.Fill, ForeColor = Theme.Muted };
    private readonly Dictionary<string, Toggle> toggles = new();
    private readonly Dictionary<DeviceFilter, ThemeButton> filters = new();
    private readonly ThemeButton add = new() { Text = "加入在线", Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0) };
    private readonly ThemeButton remove = new() { Text = "移出列表", Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0) };
    private readonly ThemeButton clear = new() { Text = "×", Dock = DockStyle.Fill, Margin = new Padding(5, 0, 0, 0), AccessibleName = "清除设备搜索" };
    private readonly ThemeButton refresh = Button("刷新设备", false);
    private readonly ThemeButton done = Button("完成", true);
    private readonly Font selectedFont;
    private readonly Font statusFont;
    private DeviceFilter filter;
    internal bool IsRefreshing { get; private set; }
    internal DeviceFilter Filter { get => filter; set { filter = value; rows.AutoScrollPosition = Point.Empty; Render(); } }
    internal string SearchQuery { get => search.Text; set => search.Text = value; }
    internal List<string> VisibleIds => Entries().Where(Matches).Select(d => d.Id).ToList();
    public List<OutputDevice> Selection => selected.ToList();
    public DeviceSelectionForm(List<OutputDevice> available, List<OutputDevice> selected)
    {
        this.available = available.ToList(); this.selected = selected.DistinctBy(d => d.Id).ToList();
        Text = "AudioSwitch · 管理输出设备"; Icon = BrandIcon.Load();
        Font = new Font("Microsoft YaHei UI", 10); ForeColor = Theme.Ink; BackColor = Color.FromArgb(243, 246, 251);
        selectedFont = new Font(Font, FontStyle.Bold); statusFont = new Font(Font.FontFamily, 9);
        ClientSize = new Size(680, 700); StartPosition = FormStartPosition.CenterParent;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(24) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));
        root.Controls.Add(new Label { Text = "你的设备，你的切换顺序", Dock = DockStyle.Fill, Font = new Font(Font.FontFamily, 18, FontStyle.Bold) }, 0, 0);
        root.Controls.Add(new Label { Text = "勾选参加循环切换的设备，用上下按钮调整顺序。\n支持 Windows 可用的 USB、蓝牙、HDMI 和其他音频输出。", Dock = DockStyle.Fill, ForeColor = Theme.Muted }, 0, 1);
        var tools = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 8) };
        tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 36)); tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100)); tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        clear.Click += (_, _) => { search.Clear(); search.Focus(); };
        add.Click += (_, _) => AddVisibleOnline(); remove.Click += (_, _) => RemoveVisible();
        var tips = new ToolTip(); tips.SetToolTip(add, "加入当前筛选和搜索结果中的在线设备，保留原有顺序。"); tips.SetToolTip(remove, "移除当前筛选和搜索结果中的循环设备，其他设备保持不变。");
        var searchSurface = new RoundedPanel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 2), Margin = Padding.Empty };
        searchSurface.Controls.Add(search);
        tools.Controls.Add(searchSurface, 0, 0); tools.Controls.Add(clear, 1, 0); tools.Controls.Add(add, 2, 0); tools.Controls.Add(remove, 3, 0);
        var filterBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
        foreach (var (mode, label) in new[] { (DeviceFilter.All, "全部"), (DeviceFilter.Selected, "循环列表"), (DeviceFilter.Online, "在线"), (DeviceFilter.Offline, "未连接") })
        {
            filterBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            var button = new ThemeButton { Text = label, Dock = DockStyle.Fill, Margin = new Padding(0, 1, 6, 7), AccessibleName = "筛选" + label + "设备" };
            button.Click += (_, _) => Filter = mode;
            filters[mode] = button;
            filterBar.Controls.Add(button);
        }
        root.Controls.Add(tools, 0, 2); root.Controls.Add(filterBar, 0, 3); root.Controls.Add(count, 0, 4); root.Controls.Add(rows, 0, 5);
        FormClosed += (_, _) => tips.Dispose(); search.TextChanged += (_, _) => { rows.AutoScrollPosition = Point.Empty; Render(); };
        var footer = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        done.Click += (_, _) =>
        {
            if (this.selected.Count == 0) { AppDialog.Show(this, "请至少选择一台输出设备。", "尚未选择设备"); return; }
            DialogResult = DialogResult.OK;
        };
        var cancel = Button("取消", false); cancel.DialogResult = DialogResult.Cancel;
        refresh.Click += async (_, _) =>
        {
            try { await RefreshDevicesAsync(); }
            catch (Exception ex) { if (!IsDisposed) AppDialog.Show(this, ex.Message, "刷新失败 · 原有选择已保留"); }
        };
        footer.Controls.AddRange([done, cancel, refresh]); root.Controls.Add(footer, 0, 6);
        Controls.Add(root); root.BringToFront(); AcceptButton = done; CancelButton = cancel;
        rows.SizeChanged += (_, _) => ResizeRows();
        Render(); Shown += (_, _) => { if (done.Enabled) done.Focus(); else search.Focus(); };
    }
    private List<OutputDevice> Entries() => selected.Select(d => available.FirstOrDefault(a => a.Id == d.Id) ?? d).Concat(available.Where(d => selected.All(s => s.Id != d.Id))).ToList();
    private bool Matches(OutputDevice device) => device.Name.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)
        && (filter switch { DeviceFilter.Selected => selected.Any(d => d.Id == device.Id),
            DeviceFilter.Online => available.Any(d => d.Id == device.Id), DeviceFilter.Offline => available.All(d => d.Id != device.Id), _ => true });
    internal async Task RefreshDevicesAsync(Func<Task<List<OutputDevice>>>? load = null)
    {
        if (IsRefreshing || IsDisposed) return;
        IsRefreshing = true; refresh.Enabled = false; refresh.Text = "读取中…";
        count.Text = "正在读取设备，已有选择与顺序会保留…";
        try
        {
            var devices = await (load?.Invoke() ?? Task.Run(AudioDevices.List));
            if (IsDisposed) return;
            available = devices.DistinctBy(d => d.Id).ToList();
            for (int i = 0; i < selected.Count; i++) selected[i] = available.FirstOrDefault(d => d.Id == selected[i].Id) ?? selected[i];
        }
        finally
        {
            if (!IsDisposed) { IsRefreshing = false; refresh.Enabled = true; refresh.Text = "刷新设备"; Render(); }
        }
    }
    internal void AddVisibleOnline()
    {
        foreach (var device in available.Where(Matches).ToList()) if (selected.All(s => s.Id != device.Id)) selected.Add(device);
        Render();
    }
    internal void RemoveVisible()
    {
        var visible = VisibleIds.ToHashSet(StringComparer.Ordinal);
        selected.RemoveAll(d => visible.Contains(d.Id)); Render();
    }
    private int Scale(int value) => (int)Math.Round(value * DeviceDpi / 96f);
    private void Render(string? focusId = null)
    {
        int scrollY = -rows.AutoScrollPosition.Y;
        rows.SuspendLayout(); toggles.Clear();
        foreach (Control control in rows.Controls.Cast<Control>().ToArray()) control.Dispose();
        var entries = Entries().Where(Matches).ToList();
        count.Text = IsRefreshing ? "正在读取设备，已有选择与顺序会保留…" : $"{selected.Count} 台参与循环 · {available.Count} 台在线 · 显示 {entries.Count} 台";
        foreach (var (mode, button) in filters) { button.Primary = mode == filter; button.Invalidate(); }
        clear.Enabled = search.Text.Length > 0;
        add.Enabled = available.Any(d => Matches(d) && selected.All(s => s.Id != d.Id));
        remove.Enabled = selected.Any(d => Matches(available.FirstOrDefault(a => a.Id == d.Id) ?? d));
        done.Enabled = selected.Count > 0;
        if (entries.Count == 0)
        {
            var empty = new RoundedPanel { Height = Scale(148), Padding = new Padding(Scale(18)), Margin = Padding.Empty };
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, RowCount = 3, ColumnCount = 1, BackColor = Color.White };
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, Scale(30))); body.RowStyles.Add(new RowStyle(SizeType.Percent, 100)); body.RowStyles.Add(new RowStyle(SizeType.Absolute, Scale(36)));
            bool filtered = search.Text.Trim().Length > 0 || filter != DeviceFilter.All;
            body.Controls.Add(new Label { Text = filtered ? "没有符合条件的设备" : "等待连接输出设备", Font = selectedFont, Dock = DockStyle.Fill }, 0, 0);
            body.Controls.Add(new Label { Text = filtered ? "试试其他关键词，或重置筛选查看全部设备。" : "连接 USB、蓝牙或 HDMI 设备后，点击刷新设备。", ForeColor = Theme.Muted, Dock = DockStyle.Fill }, 0, 1);
            var reset = new ThemeButton { Text = "重置筛选", Width = Scale(120), Dock = DockStyle.Left, Enabled = filtered };
            reset.Click += (_, _) => { filter = DeviceFilter.All; search.Clear(); Render(); search.Focus(); };
            body.Controls.Add(reset, 0, 2); empty.Controls.Add(body); rows.Controls.Add(empty);
        }
        foreach (var entry in entries)
        {
            var device = available.FirstOrDefault(d => d.Id == entry.Id) ?? entry;
            bool online = available.Any(d => d.Id == device.Id);
            int index = selected.FindIndex(d => d.Id == device.Id);
            var card = new RoundedPanel { Height = Scale(78), Padding = new Padding(Scale(14), Scale(8), Scale(12), Scale(8)), Margin = new Padding(0, 0, 0, Scale(10)) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 2, BackColor = Color.White };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Scale(82))); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Scale(40))); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Scale(40)));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Scale(30))); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var toggle = new Toggle { Text = device.Name, Font = index >= 0 ? selectedFont : Font, Checked = index >= 0, Dock = DockStyle.Fill, Margin = Padding.Empty };
            toggle.CheckedChanged += (_, _) =>
            {
                if (toggle.Checked) selected.Add(device); else selected.RemoveAll(d => d.Id == device.Id);
                BeginInvoke(() => { if (!IsDisposed) Render(device.Id); });
            };
            toggles[device.Id] = toggle;
            layout.Controls.Add(toggle, 0, 0);
            layout.Controls.Add(new Label { Text = index >= 0 ? $"循环顺序 · {index + 1:00}" + (online ? "" : " · 选择已保留") : "未加入循环", Dock = DockStyle.Fill, ForeColor = online ? Color.FromArgb(27, 139, 103) : Theme.Muted, Padding = new Padding(Scale(44), 0, 0, 0), AutoEllipsis = true }, 0, 1);
            var badge = new RoundedPanel { SurfaceColor = online ? Color.FromArgb(231, 247, 239) : Color.FromArgb(240, 243, 249), Size = new Size(Scale(72), Scale(34)), Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(Scale(5), 0, Scale(5), 0) };
            badge.Controls.Add(new Label { Text = online ? "在线" : "未连接", ForeColor = online ? Color.FromArgb(27, 139, 103) : Theme.Muted, BackColor = Color.Transparent, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Font = new Font(Font.FontFamily, 9) });
            layout.Controls.Add(badge, 1, 0); layout.SetRowSpan(badge, 2);
            var up = new ThemeButton { Text = "↑", Dock = DockStyle.Fill, Enabled = index > 0, AccessibleName = "上移 " + device.Name };
            var down = new ThemeButton { Text = "↓", Dock = DockStyle.Fill, Enabled = index >= 0 && index < selected.Count - 1, AccessibleName = "下移 " + device.Name };
            up.Click += (_, _) => MoveDevice(device.Id, -1); down.Click += (_, _) => MoveDevice(device.Id, 1);
            layout.Controls.Add(up, 2, 0); layout.SetRowSpan(up, 2); layout.Controls.Add(down, 3, 0); layout.SetRowSpan(down, 2);
            card.Controls.Add(layout); rows.Controls.Add(card);
        }
        ResizeRows(); rows.ResumeLayout();
        rows.AutoScrollPosition = new Point(0, scrollY);
        if (focusId != null && toggles.TryGetValue(focusId, out var focus)) focus.Focus();
    }
    internal void MoveDevice(string id, int delta)
    {
        int index = selected.FindIndex(d => d.Id == id), next = index + delta;
        if (index < 0 || next < 0 || next >= selected.Count) return;
        (selected[index], selected[next]) = (selected[next], selected[index]); Render(id);
    }
    protected override bool ProcessCmdKey(ref Message message, Keys keys)
    {
        if (keys == (Keys.Control | Keys.F)) { search.Focus(); search.SelectAll(); return true; }
        if (keys == Keys.Escape && search.Text.Length > 0) { search.Clear(); return true; }
        return base.ProcessCmdKey(ref message, keys);
    }
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { selectedFont?.Dispose(); statusFont?.Dispose(); }
    }
    private void ResizeRows() { foreach (var card in rows.Controls.OfType<RoundedPanel>()) card.Width = Math.Max(200, rows.ClientSize.Width - Scale(4)); }
    private static ThemeButton Button(string text, bool primary) => new() { Text = text, Primary = primary, Size = new Size(120, 42), Margin = new Padding(10, 10, 0, 0) };
}
