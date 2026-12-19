using System.Diagnostics;
using System.Windows;
using RaceEngineer.App.Hud;
using RaceEngineer.Core;
using RaceEngineer.Core.Recording;
using RaceEngineer.Speech;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace RaceEngineer.App;

/// <summary>Tray-resident app: engine in the background, overlay on top, menu in the notification area.</summary>
public partial class App : Application
{
    private const string FirstRunText = """
        RaceEngineer 已在托盘运行。

        在 Forza Motorsport 里打开遥测：
          设置 → 游戏玩法和 HUD → UDP 竞赛遥测
          · 数据输出：开
          · 数据输出 IP 地址：127.0.0.1
          · 数据输出 IP 端口：{0}
          · 数据输出包格式：Dash（如有该选项）

        游戏请用「无边框窗口」模式。独占全屏会盖住屏幕浮层。

        热键：{1} 显示/隐藏浮层，{2} 切换可操作模式（拖动位置、删除个人最佳）。
        托盘菜单里可以设置 AI key、开关播报和浮层。没有 AI key 时教练使用规则模板。
        """;

    private Mutex? _single;
    private EngineHost? _engine;
    private OverlayWindow? _overlay;
    private HudWindow? _hud;
    private Forms.ToolStripMenuItem? _hudItem;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _speechItem, _overlayItem;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, @"Local\RaceEngineer.App", out var first);
        if (!first)
        {
            MessageBox.Show("RaceEngineer 已经在运行（看托盘图标）。", "RaceEngineer");
            Shutdown();
            return;
        }

        // The game owns the machine: we run below normal priority.
        Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        DispatcherUnhandledException += (_, ex) =>
        {
            Log.Error("UI error", ex.Exception);
            ex.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, ex) =>
        {
            Log.Error("Background error", ex.Exception);
            ex.SetObserved();
        };

        try { SessionRecorder.Prune(TimeSpan.FromDays(30), 5L << 30); } catch (Exception ex) { Log.Warn($"Prune failed: {ex.Message}"); }

        _engine = new EngineHost();
        var config = _engine.Config;
        _overlay = new OverlayWindow(config.Overlay);
        _overlay.DeletePersonalBestRequested += () => _engine.Session?.DeleteCurrentPersonalBest();
        _overlay.Moved += (x, y) => _engine.SaveConfig(c => c with { Overlay = c.Overlay with { Left = x, Top = y } });
        _overlay.HotkeyFailed += spec =>
        {
            Log.Warn($"Hotkey {spec} unavailable (in use by another app?)");
            Dispatcher.BeginInvoke(() => _tray?.ShowBalloonTip(6000, "RaceEngineer",
                $"热键 {spec} 被其他程序占用。可在配置文件 Overlay 里改热键，或用托盘菜单操作浮层。", Forms.ToolTipIcon.Warning));
        };
        _overlay.ToggleHotkeyPressed += ToggleAllOverlays;
        _overlay.InteractHotkeyPressed += ToggleInteractive;
        _engine.StateChanged += s => Dispatcher.BeginInvoke(() => _overlay.Apply(s));
        if (config.Overlay.Enabled) _overlay.Show();

        _hud = new HudWindow(config.Hud);
        _hud.Moved += (x, y) => _engine.SaveConfig(c => c with { Hud = c.Hud with { Left = x, Top = y } });
        _engine.FrameReceived += _hud.Feed.Push; // thread-safe; the HUD drains it once per rendered frame
        if (config.Hud.Enabled) _hud.Show();

        BuildTray();
        _engine.Start();

        if (!config.FirstRunShown)
        {
            MessageBox.Show(string.Format(FirstRunText, config.UdpPort, config.Overlay.ToggleHotkey, config.Overlay.InteractHotkey),
                "RaceEngineer · 首次运行", MessageBoxButton.OK, MessageBoxImage.Information);
            _engine.SaveConfig(c => c with { FirstRunShown = true });
        }
        OfferTtsDownload(config);
    }

    private void OfferTtsDownload(EngineerConfig config)
    {
        if (!config.Speech.Engine.Equals("kokoro", StringComparison.OrdinalIgnoreCase) || ModelDownloader.KokoroInstalled(config.Speech))
            return;
        var answer = MessageBox.Show(
            "还没有安装 Kokoro 中文语音模型（约 150 MB，CPU 运行，不占显卡）。现在下载吗？\n\n不下载的话会先用 Windows 自带语音。",
            "RaceEngineer · 语音模型", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await ModelDownloader.DownloadKokoroAsync(p => Log.Info($"Kokoro download: {p}"));
                Dispatcher.Invoke(() =>
                {
                    _tray?.ShowBalloonTip(4000, "RaceEngineer", "语音模型已安装，已切换到 Kokoro。", Forms.ToolTipIcon.Info);
                    _engine?.Restart();
                });
            }
            catch (Exception ex)
            {
                Log.Error("Kokoro download failed", ex);
                Dispatcher.Invoke(() => _tray?.ShowBalloonTip(6000, "RaceEngineer", $"语音模型下载失败：{ex.Message}", Forms.ToolTipIcon.Warning));
            }
        });
    }

    private void BuildTray()
    {
        var menu = new Forms.ContextMenuStrip();
        _speechItem = new Forms.ToolStripMenuItem("语音播报", null, (_, _) => ToggleSpeech()) { Checked = _engine!.Config.Speech.Enabled };
        _overlayItem = new Forms.ToolStripMenuItem("屏幕浮层", null, (_, _) => ToggleOverlay()) { Checked = _engine.Config.Overlay.Enabled };
        menu.Items.Add(_speechItem);
        menu.Items.Add(_overlayItem);
        _hudItem = new Forms.ToolStripMenuItem("仪表 HUD", null, (_, _) => ToggleHud()) { Checked = _engine.Config.Hud.Enabled };
        menu.Items.Add(_hudItem);
        menu.Items.Add(new Forms.ToolStripMenuItem("浮层可操作（拖动/删除个人最佳）", null, (_, _) => ToggleInteractive()));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("设置 AI key…", null, (_, _) => SetApiKey());
        menu.Items.Add("打开配置文件", null, (_, _) => Open("notepad.exe", AppPaths.Config));
        menu.Items.Add("重新加载配置", null, (_, _) => _engine.Restart());
        menu.Items.Add("打开数据文件夹（录像/日志）", null, (_, _) => Open("explorer.exe", AppPaths.Root));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => Shutdown());

        _tray = new Forms.NotifyIcon
        {
            Icon = MakeIcon(),
            Text = "RaceEngineer",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => ToggleOverlay();
    }

    private void ToggleSpeech()
    {
        _engine!.SpeechEnabled = !_engine.SpeechEnabled;
        _speechItem!.Checked = _engine.SpeechEnabled;
    }

    private void ToggleOverlay()
    {
        _overlay!.ToggleVisible();
        _overlayItem!.Checked = _overlay.IsVisible;
        _engine!.SaveConfig(c => c with { Overlay = c.Overlay with { Enabled = _overlay.IsVisible } });
    }

    private void ToggleHud()
    {
        if (_hud!.IsVisible) _hud.Hide();
        else _hud.Show();
        _hudItem!.Checked = _hud.IsVisible;
        _engine!.SaveConfig(c => c with { Hud = c.Hud with { Enabled = _hud.IsVisible } });
    }

    /// <summary>Hotkey: hide everything for now, or bring back whatever is enabled in the tray menu. Not saved.</summary>
    private void ToggleAllOverlays()
    {
        if (_overlay!.IsVisible || _hud!.IsVisible)
        {
            _overlay.Hide();
            _hud!.Hide();
            return;
        }
        var cfg = _engine!.Config;
        if (cfg.Overlay.Enabled || !cfg.Hud.Enabled) _overlay.Show();
        if (cfg.Hud.Enabled) _hud.Show();
    }

    /// <summary>Interactive mode applies to every visible overlay window so each can be dragged.</summary>
    private void ToggleInteractive()
    {
        var on = !(_overlay!.IsInteractive || _hud!.IsInteractive);
        if (on && !_overlay.IsVisible && !_hud!.IsVisible) ToggleAllOverlays();
        if (_overlay.IsVisible || !on) _overlay.SetInteractive(on);
        if (_hud!.IsVisible || !on) _hud.SetInteractive(on);
    }

    private void SetApiKey()
    {
        var hasEnv = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AI_GATEWAY_API_KEY"));
        var dlg = new ApiKeyWindow(_engine!.Config.AiApiKeyProtected is not null, hasEnv);
        if (dlg.ShowDialog() == true && dlg.EnteredKey is { } key)
        {
            _engine.SaveConfig(c => c.WithApiKey(key));
            _engine.Restart();
            _tray?.ShowBalloonTip(3000, "RaceEngineer", "AI key 已保存。", Forms.ToolTipIcon.Info);
        }
    }

    private static void Open(string exe, string arg)
    {
        try { Process.Start(new ProcessStartInfo(exe, $"\"{arg}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"Open {arg} failed: {ex.Message}"); }
    }

    /// <summary>Tray icon drawn at runtime: a purple timing-screen chip with "RE".</summary>
    private static Drawing.Icon MakeIcon()
    {
        using var bmp = new Drawing.Bitmap(32, 32);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x0E, 0x1A, 0x24));
            using var stripe = new Drawing.SolidBrush(Drawing.Color.FromArgb(0xB3, 0x6B, 0xFF));
            g.FillRectangle(bg, 0, 0, 32, 32);
            g.FillRectangle(stripe, 0, 0, 6, 32);
            using var font = new Drawing.Font("Bahnschrift", 13, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
            g.DrawString("RE", font, Drawing.Brushes.White, 7, 8);
        }
        return Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        _engine?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
