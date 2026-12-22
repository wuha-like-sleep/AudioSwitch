using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AudioSwitch;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--verify-audio")
        {
            try { AudioDevices.VerifyInterfaces(); Task.Run(AudioDevices.VerifyInterfaces).GetAwaiter().GetResult(); File.WriteAllText(args[1], "Audio interfaces verified on UI and worker apartments."); }
            catch (Exception ex) { File.WriteAllText(args[1], ex.ToString()); Environment.ExitCode = 1; }
            return;
        }
        if (args.Length == 2 && args[0] == "--verify-settings")
        {
            try { SettingsStore.Verify(args[1]); File.WriteAllText(args[1], "Settings, hotkey and startup checks passed."); }
            catch (Exception ex) { File.WriteAllText(args[1], ex.ToString()); Environment.ExitCode = 1; }
            return;
        }
        if (args.Length == 1 && args[0] is "--enable-startup" or "--disable-startup")
        {
            try { StartupService.SetEnabled(args[0] == "--enable-startup"); }
            catch { Environment.ExitCode = 1; }
            return;
        }
        bool startup = args.Contains("--startup");
        var startupTiming = startup ? new StartupTiming() : null;
        ApplicationConfiguration.Initialize();
        using var mutex = new Mutex(true, "Local\\AudioSwitch.Tray", out bool first);
        if (!first) { if (!args.Contains("--startup")) HotkeyWindow.OpenExistingSettings(); return; }
        if (args.Contains("--preview"))
        {
            int previewIndex = 0;
            List<OutputDevice> previewDevices = [new("preview-headphones", "USB 耳机"), new("preview-speakers", "蓝牙音箱"), new("preview-hdmi", "显示器 · HDMI")];
            SettingsForm? previewForm = null;
            using var preview = new SettingsForm(
                previewDevices,
                new Settings("preview-headphones", "preview-speakers", Devices: previewDevices), checkUpdates: () =>
                {
                    AppDialog.Show($"当前版本 {UpdateService.CurrentTag} 已是最新版本。", "已经是最新版本");
                    return Task.CompletedTask;
                }, switchOutput: () =>
                {
                    previewIndex = (previewIndex + 1) % previewDevices.Count;
                    previewForm?.UpdateDevices(previewDevices, previewDevices[previewIndex].Id);
                }, showDiagnostics: () => AppDialog.Show(Diagnostics.Build(null, false), "诊断信息"), configureProximity: current =>
                {
                    using var dialog = new ProximityForm(current, () => [new("sample-phone", "我的手机", true, -60, DateTimeOffset.UtcNow)], () => null);
                    return dialog.ShowDialog() == DialogResult.OK ? dialog.Selection : current;
                });
            previewForm = preview;
            preview.UpdateDevices(previewDevices, previewDevices[0].Id);
            preview.ShowDialog();
            return;
        }
        if (args.Contains("--preview-devices") || args.Contains("--preview-devices-empty"))
        {
            List<OutputDevice> samples = [new("a", "USB 耳机"), new("b", "蓝牙音箱"), new("c", "显示器 · HDMI")];
            bool empty = args.Contains("--preview-devices-empty");
            using var preview = new DeviceSelectionForm(empty ? samples : [samples[0], samples[2]], samples);
            if (empty) preview.Filter = DeviceFilter.Offline;
            preview.ShowDialog(); return;
        }
        if (args.Contains("--preview-proximity"))
        {
            using var preview = new ProximityForm(new(false, "sample-phone"), () => [new("sample-phone", "我的手机", true, -60, DateTimeOffset.UtcNow)], () => null);
            preview.ShowDialog(); return;
        }
        if (args.Contains("--preview-login"))
        {
            using var preview = new LoginComponentForm(); preview.ShowDialog(); return;
        }
        if (args.Contains("--preview-unlock"))
        {
            using var preview = new UnlockProbeForm("sample-phone", (_, _) => Task.FromResult(new UnlockProbeResult("演示", "此处为界面演示，不进行真实连接。")));
            preview.ShowDialog(); return;
        }
        if (args.Contains("--preview-style"))
        {
            using var preview = new ToastStyleForm("", "bottom-right", 2200);
            preview.ShowDialog(); return;
        }
        if (args.Contains("--preview-update"))
        {
            using var preview = new UpdateProgressForm(); preview.Report(24 * 1048576, 48 * 1048576);
            preview.ShowDialog(); return;
        }
        if (args.Contains("--preview-dialog"))
        {
            AppDialog.Show($"当前版本 {UpdateService.CurrentTag} 已是最新版本。\n\n更新通道：测试版与正式版", "已经是最新版本"); return;
        }
        if (args.Contains("--preview-toast"))
        {
            using var preview = new SwitchToast("耳机", "USB 耳机 · Headphones", "", 15000);
            Application.Run(preview); return;
        }
        using var context = new TrayContext(startup, startupTiming);
        Application.Run(context);
    }
}

internal sealed record Settings(string Headphones, string Speakers, uint HotkeyModifiers = 3, Keys HotkeyKey = Keys.F11, bool AutoCheckUpdates = true, string ToastMonitor = "", bool ShowSwitchNotifications = true, string ToastCorner = "bottom-right", int ToastDuration = 2200, List<OutputDevice>? Devices = null, ProximitySettings? Proximity = null);

internal sealed class TrayContext : ApplicationContext
{
    private readonly string configPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioSwitch", "settings.json");
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new();
    private readonly HotkeyWindow hotkey;
    private readonly ToolStripMenuItem switchItem;
    private readonly ToolStripMenuItem startupItem;
    private readonly ToolStripMenuItem outputItem = new("正在读取输出…") { Enabled = false };
    private readonly ToolStripMenuItem deviceMenu = new("选择输出设备");
    private string? deviceMenuSignature;
    private readonly Lazy<UpdateService> updateService;
    private UpdateService updates => updateService.Value;
    private readonly StartupTiming? startupTiming;
    private readonly System.Windows.Forms.Timer delayedUpdates = new() { Interval = 30000 };
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 2500 };
    private readonly BluetoothPresence bluetooth = new();
    private readonly ProximityGuard proximityGuard = new();
    private readonly ToolStripMenuItem lockStatus = new("离开锁屏：关闭") { Enabled = false };
    private readonly ToolStripMenuItem pauseLock = new("暂停离开锁屏") { CheckOnClick = true };
    private volatile bool sessionLocked, resetProximity, suspended;
    private bool lockCountdownNotified;
    private Settings? settings;
    private bool configuring;
    private SettingsForm? settingsForm;
    private readonly SwitchNotifications notifications = new();
    private string? lastError;
    private string? previousOutput;
    private bool readingAudio, disposed;
    private int audioRevision;
    private bool switching;
    private CancellationTokenSource? pendingSwitch;
    private readonly System.Diagnostics.Stopwatch? startupGrace;

    public TrayContext(bool startup, StartupTiming? startupTiming = null)
    {
        this.startupTiming = startupTiming;
        startupGrace = startup ? System.Diagnostics.Stopwatch.StartNew() : null;
        string? configurationError = null;
        try { settings = SettingsStore.Read(configPath); }
        catch (Exception ex) { configurationError = "配置读取失败，请重新选择设备。" + ex.Message; }
        hotkey = new HotkeyWindow(() => { if (!configuring) Switch(); }, Configure);
        hotkey.TryChange(settings?.HotkeyModifiers ?? 3, settings?.HotkeyKey ?? Keys.F11);
        startupTiming?.Mark(hotkey.Registered ? "HotkeyReady" : "HotkeyUnavailable");
        tray = new NotifyIcon { Icon = BrandIcon.Load(), Text = "音频切换", ContextMenuStrip = menu, Visible = true };
        startupTiming?.Mark("TrayCreated");
        updateService = new Lazy<UpdateService>(() => new UpdateService(message => Notify(message)));
        if (configurationError != null) Notify(configurationError, true);
        switchItem = new ToolStripMenuItem("循环切换输出", null, (_, _) => Switch());
        menu.Items.Add(outputItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(switchItem);
        menu.Items.Add(deviceMenu);
        menu.Items.Add("设备设置…", null, (_, _) => Configure());
        startupItem = new ToolStripMenuItem("登录 Windows 后自动启动", null, (_, _) =>
        {
            try { StartupService.SetEnabled(!StartupService.Enabled); RefreshMenu(); }
            catch (Exception ex) { Notify("无法修改自启动：" + ex.Message, true); }
        });
        menu.Items.Add(startupItem);
        menu.Items.Add(lockStatus); menu.Items.Add(pauseLock);
        pauseLock.CheckedChanged += (_, _) => { proximityGuard.Reset(); RefreshProximity(); };
        menu.Items.Add("检查更新…", null, async (_, _) => await updates.CheckAsync(false));
        menu.Opening += (_, _) => { RefreshMenu(); RefreshStatus(); };
        // Query Task Scheduler only when opening the menu, not on the hotkey startup path.
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitThread());
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Switch(); };
        timer.Tick += (_, _) => { RefreshStatus(); RefreshProximity(); };
        SystemEvents.SessionSwitch += SessionChanged;
        SystemEvents.PowerModeChanged += PowerChanged;
        timer.Start();
        if (!hotkey.Registered) Notify("快捷键注册失败，可能已被其他程序占用。请在设置中更换。", true);
        // Open setup after the WinForms message loop starts.
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        SynchronizationContext.Current!.Post(_ =>
        {
            startupTiming?.Mark("MessageLoopReady");
            if (startupTiming != null) _ = startupTiming.SaveAsync();
            bool configuredAtLaunch = settings != null;
            if (startup)
            {
                // Core controls are already available; avoid competing for logon resources with HTTP/update work.
                delayedUpdates.Tick += async (_, _) =>
                {
                    delayedUpdates.Stop();
                    if (!disposed && settings?.AutoCheckUpdates == true) await updates.CheckAsync(true);
                };
                delayedUpdates.Start();
            }
            else if (settings?.AutoCheckUpdates == true) _ = updates.CheckAsync(true);
            if (!startup) Configure(); else RefreshStatus();
            if (settings?.Proximity?.Enabled == true) bluetooth.Start();
            if (!configuredAtLaunch && settings?.AutoCheckUpdates == true) _ = updates.CheckAsync(true);
        }, null);
    }

    private void RefreshMenu()
    {
        switchItem.Text = "循环切换输出（" + HotkeyWindow.Describe(settings?.HotkeyModifiers ?? 3, settings?.HotkeyKey ?? Keys.F11) + "）";
        try { startupItem.Checked = StartupService.Enabled; }
        catch { startupItem.Checked = false; }
    }

    private void Configure()
    {
        if (settingsForm is { IsDisposed: false })
        {
            if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
            settingsForm.Activate(); return;
        }
        CancelPendingSwitch();
        configuring = true;
        try
        {
            using var form = new SettingsForm([], settings, SaveSettings, () => updates.CheckAsync(false), Switch, () => AppDialog.Show(Diagnostics.Build(settings, hotkey.Registered), "诊断信息"), ConfigureProximity);
            settingsForm = form;
            form.Shown += (_, _) => RefreshStatus();
            form.ShowDialog();
        }
        catch (Exception ex) { AppDialog.Show("读取音频设备失败：" + ex.Message, "无法打开设置"); }
        finally { settingsForm = null; configuring = false; }
    }

    private ProximitySettings? ConfigureProximity(ProximitySettings? current)
    {
        bluetooth.Start();
        using var form = new ProximityForm(current, bluetooth.Snapshot, () => bluetooth.Error);
        return form.ShowDialog(settingsForm) == DialogResult.OK ? form.Selection : current;
    }
    private void SessionChanged(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) sessionLocked = true;
        if (e.Reason == SessionSwitchReason.SessionUnlock) sessionLocked = false;
        CancelPendingSwitch();
        resetProximity = true;
    }
    private void PowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        suspended = e.Mode == PowerModes.Suspend;
        if (suspended) CancelPendingSwitch();
        resetProximity = true;
    }
    private void RefreshProximity()
    {
        if (resetProximity) { proximityGuard.Reset(); resetProximity = false; }
        pauseLock.Enabled = settings?.Proximity?.Enabled == true;
        if (configuring || sessionLocked || suspended || pauseLock.Checked || bluetooth.Error != null)
        {
            proximityGuard.Reset(); lockCountdownNotified = false;
            lockStatus.Text = configuring ? "离开锁屏：设置窗口打开，监测暂停" : sessionLocked ? "离开锁屏：电脑已锁定" : suspended ? "离开锁屏：电脑休眠，监测暂停" : pauseLock.Checked ? "离开锁屏：已手动暂停" : "离开锁屏：" + bluetooth.Error;
            return;
        }
        var phone = bluetooth.Snapshot().FirstOrDefault(p => p.Id == settings?.Proximity?.PhoneId);
        var state = proximityGuard.Evaluate(settings?.Proximity, phone, DateTimeOffset.UtcNow);
        lockStatus.Text = state.Message;
        if (state.Remaining != null && !lockCountdownNotified)
        { Notify(state.Message + "。可从托盘暂停离开锁屏。"); lockCountdownNotified = true; }
        if (state.Remaining == null) lockCountdownNotified = false;
        if (state.ShouldLock && !LockWorkStation()) Notify("自动锁屏失败，请使用 Win + L 手动锁屏。", true);
    }
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    private string? SaveSettings(Settings candidate, bool startWithWindows)
    {
        uint oldModifiers = settings?.HotkeyModifiers ?? 3;
        Keys oldKey = settings?.HotkeyKey ?? Keys.F11;
        try
        {
            bool oldStartup = StartupService.Enabled;
            if (!hotkey.TryChange(candidate.HotkeyModifiers, candidate.HotkeyKey))
                return "该快捷键被其他程序占用，请换一个组合。你刚才的选择已保留。";
            try
            {
                if (startWithWindows != oldStartup) StartupService.SetEnabled(startWithWindows);
                SettingsStore.Write(configPath, candidate);
            }
            catch
            {
                hotkey.TryChange(oldModifiers, oldKey);
                if (StartupService.Enabled != oldStartup) StartupService.SetEnabled(oldStartup);
                throw;
            }
            CancelPendingSwitch();
            audioRevision++;
            settings = candidate;
            proximityGuard.Reset();
            if (settings.Proximity?.Enabled == true) bluetooth.Start();
            RefreshProximity();
            RefreshMenu(); RefreshStatus();
            Notify("设置已保存。按 " + HotkeyWindow.Describe(candidate.HotkeyModifiers, candidate.HotkeyKey) + " 即可切换。");
            return null;
        }
        catch (Exception ex) { return $"保存设置失败：{ex.Message}\r\n错误码：0x{ex.HResult:X8}\r\n你的选择已保留，可以修改后重试。"; }
    }

    private void Switch() => RequestSwitch(null);
    private void Apply(string id) => RequestSwitch(id);
    private void CancelPendingSwitch()
    {
        try { Volatile.Read(ref pendingSwitch)?.Cancel(); }
        catch (ObjectDisposedException) { } // A session notification can race UI completion.
    }
    private async void RequestSwitch(string? explicitTarget, string? departedDevice = null)
    {
        bool automatic = departedDevice != null;
        if (settings == null) { Configure(); return; }
        if (disposed || suspended || (!automatic && sessionLocked)) return;
        if (switching)
        {
            if (!automatic) ShowSwitchToast("正在切换输出", "请稍候，完成后可再次切换", progress: true);
            return;
        }
        switching = true;
        int revision = ++audioRevision;
        using var cancellation = new CancellationTokenSource();
        Volatile.Write(ref pendingSwitch, cancellation);
        bool writing = false;
        try
        {
            var prepared = await SwitchPreparation.PrepareAsync(settings, explicitTarget,
                !automatic && startupGrace != null && startupGrace.Elapsed < TimeSpan.FromSeconds(30),
                () => Task.Run(() => new AudioSnapshot(AudioDevices.List(), AudioDevices.Default()), cancellation.Token),
                token => Task.Delay(350, token),
                () => ShowSwitchToast("正在准备音频设备", "设备尚未就绪，正在短暂重试…", progress: true), cancellation.Token, departedDevice);
            cancellation.Token.ThrowIfCancellationRequested();
            if (disposed || revision != audioRevision || (!automatic && sessionLocked) || suspended) return;
            if (automatic && prepared.AlreadyCurrent) return;
            if (!prepared.AlreadyCurrent)
            {
                writing = true;
                // SetDefault already confirms every role. Never retry a write after an error.
                await Task.Run(() => AudioDevices.SetDefault(prepared.Device.Id), cancellation.Token);
            }
            if (disposed || revision != audioRevision || cancellation.IsCancellationRequested) return;
            ShowSwitchToast(automatic ? "设备断开，已切换输出" : prepared.AlreadyCurrent ? "正在使用此设备" : "已切换输出", prepared.Device.Name);
            if (!automatic && startupTiming?.Mark("FirstSwitchCompleted") == true) _ = startupTiming.SaveAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!disposed) notifications.ClearProgress();
            if (!disposed && !cancellation.IsCancellationRequested)
                Notify(writing ? "切换未完成，部分默认输出可能已经改变。请检查 Windows 声音设置。\n" + ex.Message
                    : "切换尚未开始：" + ex.Message, true);
        }
        finally
        {
            Volatile.Write(ref pendingSwitch, null);
            switching = false;
            if (!disposed) { notifications.ClearProgress(); RefreshStatus(); }
        }
    }

    private void ShowSwitchToast(string title, string name, bool progress = false)
    {
        var next = settings?.ShowSwitchNotifications == false ? null :
            new SwitchToast(title, name, settings?.ToastMonitor ?? "", settings?.ToastDuration ?? 2200, settings?.ToastCorner ?? "bottom-right");
        notifications.Show(next, progress);
    }

    private async void RefreshStatus()
    {
        if (readingAudio || switching || disposed) return;
        readingAudio = true;
        int revision = audioRevision;
        try
        {
            // COM objects are created and released on the worker; only plain data crosses threads.
            var snapshot = await Task.Run(() => (Devices: AudioDevices.List(), Current: AudioDevices.Default()));
            if (disposed) return;
            if (startupTiming?.Mark("AudioReady") == true) _ = startupTiming.SaveAsync();
            if (disposed || revision != audioRevision) return;
            var devices = snapshot.Devices;
            var current = snapshot.Current;
            var name = devices.FirstOrDefault(d => d.Id == current)?.Name ?? "无输出设备";
            outputItem.Text = "当前输出：" + name;
            UpdateDeviceMenu(devices, current);
            switchItem.Enabled = settings == null || SwitchTarget.Order(settings).Any(d => devices.Any(k => k.Id == d.Id));
            settingsForm?.UpdateDevices(devices, current);
            string text = "当前：" + name;
            tray.Text = text.Length > 63 ? text[..60] + "…" : text;
            var fallback = settings == null ? null : SwitchTarget.Fallback(settings, previousOutput, current, devices.Select(d => d.Id));
            // Consume this departure before starting async work, so a failed write is not replayed by polling.
            var departed = previousOutput;
            previousOutput = current;
            if (fallback != null) RequestSwitch(fallback, departedDevice: departed);
            lastError = null;
        }
        catch (Exception ex)
        {
            if (disposed) return;
            if (startupTiming?.Mark("AudioFailed") == true) _ = startupTiming.SaveAsync();
            if (disposed || revision != audioRevision) return;
            tray.Text = "音频切换：无法读取音频状态";
            outputItem.Text = "暂时无法读取音频状态";
            deviceMenu.Enabled = false;
            if (lastError != ex.Message) { Notify("音频状态读取失败：" + ex.Message, true); lastError = ex.Message; }
        }
        finally { readingAudio = false; }
    }

    private void UpdateDeviceMenu(List<OutputDevice> devices, string? current)
    {
        var order = settings == null ? [] : SwitchTarget.Order(settings);
        string signature = System.Text.Json.JsonSerializer.Serialize(new { order, devices, current });
        deviceMenu.Enabled = order.Count > 0;
        if (signature == deviceMenuSignature) return;
        deviceMenuSignature = signature;
        foreach (ToolStripItem item in deviceMenu.DropDownItems.Cast<ToolStripItem>().ToArray()) item.Dispose();
        deviceMenu.DropDownItems.Clear();
        foreach (var configured in order)
        {
            var online = devices.FirstOrDefault(d => d.Id == configured.Id);
            var item = new ToolStripMenuItem((online?.Name ?? configured.Name) + (online == null ? " · 未连接" : "")) { Enabled = online != null, Checked = current == configured.Id };
            item.Click += (_, _) => Apply(configured.Id); deviceMenu.DropDownItems.Add(item);
        }
    }

    private void Notify(string message, bool error = false) => tray.ShowBalloonTip(3500, "音频切换", message, error ? ToolTipIcon.Warning : ToolTipIcon.Info);

    protected override void Dispose(bool disposing)
    {
        if (disposing) { disposed = true; CancelPendingSwitch(); delayedUpdates.Dispose(); SystemEvents.SessionSwitch -= SessionChanged; SystemEvents.PowerModeChanged -= PowerChanged; bluetooth.Dispose(); timer.Stop(); timer.Dispose(); notifications.Dispose(); if (updateService.IsValueCreated) updateService.Value.Dispose(); hotkey.Dispose(); tray.Visible = false; tray.Dispose(); menu.Dispose(); }
        base.Dispose(disposing);
    }
}

internal sealed class HotkeyWindow : NativeWindow, IDisposable
{
    private readonly Action callback;
    private readonly Action openSettings;
    private const int OpenSettingsMessage = 0x8001;
    private int activeId;
    private uint modifiers;
    private Keys key;
    public bool Registered => activeId != 0;
    public HotkeyWindow(Action callback, Action? openSettings = null)
    {
        this.callback = callback;
        this.openSettings = openSettings ?? (() => { });
        CreateHandle(new CreateParams { Caption = "AudioSwitch.Hotkey", Parent = new IntPtr(-3) });
    }
    public bool TryChange(uint newModifiers, Keys newKey)
    {
        if (Registered && modifiers == newModifiers && key == newKey) return true;
        if (!Valid(newModifiers, newKey)) return false;
        int next = activeId == 1 ? 2 : 1;
        if (!RegisterHotKey(Handle, next, newModifiers | 0x4000, (uint)newKey)) return false;
        if (Registered) UnregisterHotKey(Handle, activeId);
        activeId = next; modifiers = newModifiers; key = newKey;
        return true;
    }
    public static bool Valid(uint mods, Keys key) => (mods & ~7u) == 0 && (mods & 3) != 0
        && key != Keys.F12 && ((key >= Keys.A && key <= Keys.Z) || (key >= Keys.D0 && key <= Keys.D9) || (key >= Keys.F1 && key <= Keys.F11));
    public static string Describe(uint mods, Keys key) => ((mods & 2) != 0 ? "Ctrl + " : "") + ((mods & 1) != 0 ? "Alt + " : "") + ((mods & 4) != 0 ? "Shift + " : "") + key;
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0312 && m.WParam.ToInt32() == activeId) callback();
        if (m.Msg == OpenSettingsMessage) openSettings();
        base.WndProc(ref m);
    }
    public static void OpenExistingSettings()
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            var window = FindWindowEx(new IntPtr(-3), IntPtr.Zero, null, "AudioSwitch.Hotkey");
            if (window != IntPtr.Zero) { PostMessage(window, OpenSettingsMessage, IntPtr.Zero, IntPtr.Zero); return; }
            Thread.Sleep(100);
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? className, string title);
    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
    public void Dispose() { if (Registered) UnregisterHotKey(Handle, activeId); DestroyHandle(); }
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
