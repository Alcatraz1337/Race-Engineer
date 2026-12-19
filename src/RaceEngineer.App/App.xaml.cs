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
        RaceEngineer is running in the tray.

        Turn on telemetry in Forza Motorsport:
          Settings → Gameplay & HUD → UDP Race Telemetry
          · Data Out: On
          · Data Out IP Address: 127.0.0.1
          · Data Out IP Port: {0}
          · Data Out Packet Format: Dash (if available)

        Run the game in borderless window mode. Exclusive fullscreen covers the overlay.

        Hotkeys: {1} shows/hides the overlay, {2} toggles interactive mode (drag it, delete the PB).
        Settings (double-click the tray icon) configure everything: AI provider and model, voice, overlay, HUD, hotkeys.
        Without an AI key the coach uses rule-based lines.
        """;

    private const string OpenSettingsEventName = @"Local\RaceEngineer.OpenSettings";
    private Mutex? _single;
    private EventWaitHandle? _openSettingsSignal;
    private EngineHost? _engine;
    private OverlayWindow? _overlay;
    private HudWindow? _hud;
    private Forms.ToolStripMenuItem? _hudItem;
    private Forms.NotifyIcon? _tray;
    private Forms.ToolStripMenuItem? _speechItem, _overlayItem;
    private SettingsWindow? _settings;
    private OverlayState? _lastState;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var wantsSettings = e.Args.Any(a => a.Equals("--settings", StringComparison.OrdinalIgnoreCase));
        _single = new Mutex(true, @"Local\RaceEngineer.App", out var first);
        if (!first)
        {
            // Already running: ask that instance to open its settings (the "RaceEngineer Settings" shortcut does this).
            if (wantsSettings && EventWaitHandle.TryOpenExisting(OpenSettingsEventName, out var signal))
                using (signal) signal.Set();
            else
                MessageBox.Show("RaceEngineer is already running (see the tray icon).", "RaceEngineer");
            Shutdown();
            return;
        }
        ListenForOpenSettings();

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
        _engine.StateChanged += s => Dispatcher.BeginInvoke(() =>
        {
            _lastState = s;
            _overlay?.Apply(s);
        });
        _engine.FrameReceived += f => _hud?.Feed.Push(f); // thread-safe; the HUD drains it once per rendered frame
        CreateWindows(config);

        BuildTray();
        _engine.Start();

        if (!config.FirstRunShown)
        {
            MessageBox.Show(string.Format(FirstRunText, config.UdpPort, config.Overlay.ToggleHotkey, config.Overlay.InteractHotkey),
                "RaceEngineer · First run", MessageBoxButton.OK, MessageBoxImage.Information);
            _engine.SaveConfig(c => c with { FirstRunShown = true });
        }
        OfferTtsDownload(config);
        if (wantsSettings) OpenSettings();
    }

    /// <summary>A second launch with --settings signals this event; open the settings window here.</summary>
    private void ListenForOpenSettings()
    {
        _openSettingsSignal = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSettingsEventName);
        var signal = _openSettingsSignal;
        new Thread(() =>
        {
            try
            {
                while (signal.WaitOne())
                    Dispatcher.BeginInvoke(() => OpenSettings());
            }
            catch (ObjectDisposedException) { }
        }) { IsBackground = true, Name = "OpenSettingsSignal" }.Start();
    }

    /// <summary>Overlay and HUD read their settings once, so a settings change rebuilds them.</summary>
    private void CreateWindows(EngineerConfig config)
    {
        _overlay = new OverlayWindow(config.Overlay, config.Strategy.Enabled ? config.Strategy.RadioCheckHotkey : null,
            config.Strategy.Enabled ? config.Strategy.RaceStartHotkey : null);
        _overlay.DeletePersonalBestRequested += () => _engine!.Session?.DeleteCurrentPersonalBest();
        _overlay.Moved += (x, y) => _engine!.SaveConfig(c => c with { Overlay = c.Overlay with { Left = x, Top = y } });
        _overlay.HotkeyFailed += spec =>
        {
            Log.Warn($"Hotkey {spec} unavailable (in use by another app?)");
            Dispatcher.BeginInvoke(() => _tray?.ShowBalloonTip(6000, "RaceEngineer",
                $"Hotkey {spec} is taken by another program. Pick another one in Settings → Overlay or Strategy.", Forms.ToolTipIcon.Warning));
        };
        _overlay.ToggleHotkeyPressed += ToggleAllOverlays;
        _overlay.InteractHotkeyPressed += ToggleInteractive;
        _overlay.RadioCheckHotkeyPressed += () => _engine!.Session?.RadioCheck();
        _overlay.RaceStartHotkeyPressed += () => _engine!.Session?.MarkRaceStart();
        if (_lastState is not null) _overlay.Apply(_lastState);
        if (config.Overlay.Enabled) _overlay.Show();

        _hud = new HudWindow(config.Hud);
        _hud.Moved += (x, y) => _engine!.SaveConfig(c => c with { Hud = c.Hud with { Left = x, Top = y } });
        if (config.Hud.Enabled) _hud.Show();
    }

    private void OpenSettings(string? page = null)
    {
        if (_settings is not null)
        {
            if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
            _settings.Activate();
            return;
        }
        _settings = new SettingsWindow(EngineerConfig.Load(), _engine!.Http, page);
        _settings.Applied += ApplySettings;
        _settings.Closed += (_, _) => _settings = null;
        _settings.Show();
        _settings.Activate();
    }

    private void ApplySettings(SettingsChange change)
    {
        var config = change.Config;
        var old = _engine!.Config;
        if (change.RebuildWindows || old.Overlay.ToggleHotkey != config.Overlay.ToggleHotkey || old.Overlay.InteractHotkey != config.Overlay.InteractHotkey
            || old.Strategy.RadioCheckHotkey != config.Strategy.RadioCheckHotkey || old.Strategy.RaceStartHotkey != config.Strategy.RaceStartHotkey
            || old.Strategy.Enabled != config.Strategy.Enabled)
        {
            _overlay?.Close();
            _hud?.Close();
            CreateWindows(config);
            // Switching to the horizontal strip: put it where it is meant to go, right above the HUD.
            // Deferred until both windows have been laid out (the HUD places itself on Loaded).
            if (_overlay!.IsHorizontal && !string.Equals(old.Overlay.Layout, config.Overlay.Layout, StringComparison.OrdinalIgnoreCase))
            {
                var (overlay, hud) = (_overlay, _hud!);
                Dispatcher.BeginInvoke(() => overlay.DockAbove(hud), System.Windows.Threading.DispatcherPriority.ContextIdle);
            }
        }
        else
        {
            if (config.Overlay.Enabled != _overlay!.IsVisible) _overlay.ToggleVisible();
            if (config.Hud.Enabled != _hud!.IsVisible)
            {
                if (config.Hud.Enabled) _hud.Show();
                else _hud.Hide();
            }
        }
        _engine.Restart();
        _speechItem!.Checked = config.Speech.Enabled;
        _overlayItem!.Checked = _overlay!.IsVisible;
        _hudItem!.Checked = _hud!.IsVisible;
        RefreshCoachChecks(config);
    }

    private void OfferTtsDownload(EngineerConfig config)
    {
        if (!config.Speech.Engine.Equals("kokoro", StringComparison.OrdinalIgnoreCase) || ModelDownloader.KokoroInstalled(config.Speech))
            return;
        var answer = MessageBox.Show(
            "The English voice model isn't installed yet (~150 MB, runs on CPU, no GPU). Download now?\n\nUntil then the built-in Windows voice is used.",
            "RaceEngineer · Voice model", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await ModelDownloader.DownloadKokoroAsync(p => Log.Info($"Kokoro download: {p}"));
                Dispatcher.Invoke(() =>
                {
                    _tray?.ShowBalloonTip(4000, "RaceEngineer", "Voice model installed, switched to Kokoro.", Forms.ToolTipIcon.Info);
                    _engine?.Restart();
                });
            }
            catch (Exception ex)
            {
                Log.Error("Kokoro download failed", ex);
                Dispatcher.Invoke(() => _tray?.ShowBalloonTip(6000, "RaceEngineer", $"Voice model download failed: {ex.Message}", Forms.ToolTipIcon.Warning));
            }
        });
    }

    private void BuildTray()
    {
        var menu = new Forms.ContextMenuStrip();
        var settingsItem = new Forms.ToolStripMenuItem("Settings…", null, (_, _) => OpenSettings());
        settingsItem.Font = new Drawing.Font(settingsItem.Font, Drawing.FontStyle.Bold);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        _speechItem = new Forms.ToolStripMenuItem("Voice", null, (_, _) => ToggleSpeech()) { Checked = _engine!.Config.Speech.Enabled };
        _overlayItem = new Forms.ToolStripMenuItem("Overlay", null, (_, _) => ToggleOverlay()) { Checked = _engine.Config.Overlay.Enabled };
        menu.Items.Add(_speechItem);
        menu.Items.Add(_overlayItem);
        _hudItem = new Forms.ToolStripMenuItem("HUD", null, (_, _) => ToggleHud()) { Checked = _engine.Config.Hud.Enabled };
        menu.Items.Add(_hudItem);
        menu.Items.Add(new Forms.ToolStripMenuItem("Overlay interactive (drag / delete PB)", null, (_, _) => ToggleInteractive()));
        menu.Items.Add("Race length…", null, (_, _) => AskRaceLength());
        menu.Items.Add(BuildCoachMenu());
        menu.Items.Add("Debrief now", null, (_, _) => _ = DebriefNowAsync());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("AI coach settings…", null, (_, _) => OpenSettings("ai"));
        menu.Items.Add("Open config file", null, (_, _) => Open("notepad.exe", AppPaths.Config));
        menu.Items.Add("Reload config", null, (_, _) =>
        {
            _engine.Restart();
            RefreshCoachChecks(_engine.Config);
        });
        menu.Items.Add("Open data folder (recordings/logs)", null, (_, _) => Open("explorer.exe", AppPaths.Root));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Shutdown());

        _tray = new Forms.NotifyIcon
        {
            Icon = MakeIcon(),
            Text = "RaceEngineer",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.DoubleClick += (_, _) => OpenSettings();
    }

    private readonly List<(Forms.ToolStripMenuItem Item, string Mode)> _coachItems = [];

    /// <summary>Tray "Coach calls": On / Big mistakes only / Off. Saves Coach.Mode and applies it to the running session.</summary>
    private Forms.ToolStripMenuItem BuildCoachMenu()
    {
        var parent = new Forms.ToolStripMenuItem("Coach calls");
        foreach (var (label, mode) in new[] { ("On", "on"), ("Big mistakes only", "big"), ("Off", "off") })
        {
            var item = new Forms.ToolStripMenuItem(label, null, (_, _) => SetCoachMode(mode));
            _coachItems.Add((item, mode));
            parent.DropDownItems.Add(item);
        }
        RefreshCoachChecks(_engine!.Config);
        return parent;
    }

    private void RefreshCoachChecks(EngineerConfig config)
    {
        foreach (var (item, mode) in _coachItems)
            item.Checked = string.Equals(mode, config.Coach.Mode, StringComparison.OrdinalIgnoreCase);
    }

    private void SetCoachMode(string mode)
    {
        if (string.Equals(_engine!.Config.Coach.Mode, mode, StringComparison.OrdinalIgnoreCase)) return;
        _engine.SaveConfig(c => c with { Coach = c.Coach with { Mode = mode } });
        RefreshCoachChecks(_engine.Config);
        // Applied live: a restart would wipe the race start mark, race lap count and strategist state.
        _engine.Session?.SetCoachSettings(_engine.Config.Coach);
    }

    /// <summary>Tray "Debrief now": the result also appears in the overlay; tell the driver when there is nothing to say.</summary>
    private async Task DebriefNowAsync()
    {
        var session = _engine!.Session;
        if (session is null)
        {
            _tray?.ShowBalloonTip(4000, "RaceEngineer", "The engine isn't running yet.", Forms.ToolTipIcon.Warning);
            return;
        }
        try
        {
            var debrief = await session.RequestDebriefAsync(false);
            if (debrief is null)
                _tray?.ShowBalloonTip(4000, "RaceEngineer", "No clean laps yet for a debrief.", Forms.ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            Log.Error("Debrief now failed", ex);
        }
    }

    /// <summary>Tray "Race length…": laps in this race; empty/Cancel = no change, 0 = unknown. Feeds the strategist's pit window.</summary>
    private void AskRaceLength()
    {
        var session = _engine!.Session;
        if (session is null)
        {
            _tray?.ShowBalloonTip(4000, "RaceEngineer", "The engine isn't running yet.", Forms.ToolTipIcon.Warning);
            return;
        }
        var answer = Microsoft.VisualBasic.Interaction.InputBox("Race length in laps for this race (0 = unknown)", "RaceEngineer",
            session.RaceLaps?.ToString() ?? "");
        // Cancel and OK-with-empty both return "": leave the setting alone.
        if (string.IsNullOrWhiteSpace(answer)) return;
        if (int.TryParse(answer.Trim(), out var laps) && laps >= 0) session.SetRaceLaps(laps == 0 ? null : laps);
        else _tray?.ShowBalloonTip(4000, "RaceEngineer", $"\"{answer.Trim()}\" isn't a number of laps.", Forms.ToolTipIcon.Warning);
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
        _openSettingsSignal?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
