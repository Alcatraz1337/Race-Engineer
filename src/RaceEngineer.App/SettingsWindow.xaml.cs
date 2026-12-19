using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RaceEngineer.Core;
using RaceEngineer.Core.Coaching;
using RaceEngineer.Core.Settings;
using RaceEngineer.Speech;

namespace RaceEngineer.App;

/// <summary>What the settings window changed, for the app to apply.</summary>
public sealed record SettingsChange(EngineerConfig Config, bool RebuildWindows);

/// <summary>
/// The main menu: every config key, grouped into pages from <see cref="SettingsSchema"/>. Edits go into a JSON copy of
/// the config; Apply/Save writes only the keys that changed onto the current file (so an overlay dragged meanwhile keeps
/// its new position) and hands the result to the app.
/// </summary>
public partial class SettingsWindow : Window
{
    private readonly HttpClient _http;
    private readonly JsonObject _root;
    private readonly string? _savedKey;
    private readonly HashSet<string> _changed = [];
    private readonly Dictionary<string, string> _errors = [];
    private readonly Dictionary<string, FrameworkElement> _pages = [];
    private readonly Dictionary<string, SettingField> _fields;

    // API key edit: null = unchanged, "" = cleared, otherwise the new key.
    private string? _keyEdit;

    // AI page controls.
    private ComboBox? _providerBox, _formatBox, _modelBox;
    private TextBox? _baseUrlBox, _modelSearch;
    private PasswordBox? _keyBox;
    private TextBlock? _keyStatus, _modelStatus, _testStatus;
    private Button? _refreshButton;
    private List<AiModelInfo> _models = [];
    private string? _modelsFor;
    private CancellationTokenSource? _modelsCts;
    private bool _suppress;

    public event Action<SettingsChange>? Applied;

    public SettingsWindow(EngineerConfig config, HttpClient http, string? startPage = null)
    {
        _http = http;
        _root = config.ToJsonObject();
        _savedKey = config.GetSavedApiKey();
        _fields = SettingsSchema.Pages.SelectMany(p => p.Groups).SelectMany(g => g.Fields).ToDictionary(f => f.Path);
        InitializeComponent();
        var v = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = v is null ? "" : $"Version {v.Major}.{v.Minor}.{v.Build}";
        Nav.ItemsSource = SettingsSchema.Pages;
        Nav.SelectedItem = SettingsSchema.Pages.FirstOrDefault(p => p.Id == startPage) ?? SettingsSchema.Pages[0];
        UpdateButtons();
        Closing += (_, e) =>
        {
            if (_changed.Count == 0 && _keyEdit is null) return;
            var r = MessageBox.Show(this, "Save your changes before closing?", "RaceEngineer", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (r == MessageBoxResult.Cancel) e.Cancel = true;
            else if (r == MessageBoxResult.Yes && !Commit()) e.Cancel = true;
        };
        Closed += (_, _) => _modelsCts?.Cancel();
    }

    // ---------------------------------------------------------------- navigation and buttons

    private void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not SettingsPage page) return;
        PageTitle.Text = page.Title;
        PageSubtitle.Text = page.Subtitle;
        if (!_pages.TryGetValue(page.Id, out var content))
            _pages[page.Id] = content = BuildPage(page);
        PageHost.Content = content;
        PageScroll.ScrollToTop();
        if (page.Id == "ai" && _models.Count == 0 && CurrentKey() is not null) _ = RefreshModelsAsync(quiet: true);
    }

    private void UpdateButtons()
    {
        var dirty = _changed.Count > 0 || _keyEdit is not null;
        var valid = _errors.Count == 0;
        ApplyButton.IsEnabled = dirty && valid;
        SaveButton.IsEnabled = valid;
        FooterStatus.Foreground = (Brush)FindResource(valid ? "Dim" : "Bad");
        FooterStatus.Text = !valid ? $"Fix {_errors.Count} invalid value{(_errors.Count == 1 ? "" : "s")} first ({_fields[_errors.Keys.First()].Label})."
            : dirty ? "Unsaved changes" : "";
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => Commit();

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Commit()) Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _changed.Clear();
        _keyEdit = null;
        Close();
    }

    private void OpenConfig_Click(object sender, RoutedEventArgs e) => Shell("notepad.exe", AppPaths.Config);
    private void OpenData_Click(object sender, RoutedEventArgs e) => Shell("explorer.exe", AppPaths.Root);

    private bool Commit()
    {
        if (_errors.Count > 0) return false;
        if (_changed.Count == 0 && _keyEdit is null) return true;
        try
        {
            var current = EngineerConfig.Load().ToJsonObject();
            foreach (var path in _changed)
                SettingsSchema.Set(current, path, SettingsSchema.Get(_root, path)?.DeepClone());
            var config = EngineerConfig.FromJson(current);
            if (_keyEdit == "") config = config with { AiApiKeyProtected = null };
            else if (_keyEdit is not null) config = config.WithApiKey(_keyEdit);
            config.Save();
            var rebuild = _changed.Any(p => _fields.TryGetValue(p, out var f) && f.NeedsWindowRebuild);
            _changed.Clear();
            _keyEdit = null;
            if (_keyBox is not null) _keyBox.Password = "";
            UpdateKeyStatus();
            Applied?.Invoke(new SettingsChange(config, rebuild));
            UpdateButtons();
            FooterStatus.Foreground = (Brush)FindResource("Good");
            FooterStatus.Text = $"Saved {DateTime.Now:HH:mm:ss}";
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Saving settings failed", ex);
            MessageBox.Show(this, $"Couldn't save: {ex.Message}", "RaceEngineer", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    // ---------------------------------------------------------------- values

    private JsonNode? Value(string path) => SettingsSchema.Get(_root, path);
    private string Text(string path) => _fields.TryGetValue(path, out var f) ? SettingsSchema.Format(f, Value(path)) : Value(path)?.ToString() ?? "";

    private void SetValue(string path, JsonNode? value)
    {
        var old = Value(path);
        if (JsonNode.DeepEquals(old, value)) return;
        SettingsSchema.Set(_root, path, value);
        _changed.Add(path);
        UpdateButtons();
    }

    private void SetError(string path, string? error, TextBlock errorText, Control? control)
    {
        if (error is null) _errors.Remove(path);
        else _errors[path] = error;
        errorText.Text = error ?? "";
        errorText.Visibility = error is null ? Visibility.Collapsed : Visibility.Visible;
        if (control is not null) control.BorderBrush = error is null ? null : (Brush)FindResource("Bad");
        if (control is not null && error is null) control.ClearValue(BorderBrushProperty);
        UpdateButtons();
    }

    // ---------------------------------------------------------------- page building

    private FrameworkElement BuildPage(SettingsPage page)
    {
        var stack = new StackPanel();
        if (page.Id == "ai") stack.Children.Add(BuildAiConnection());
        if (page.Id == "voice") stack.Children.Add(BuildVoiceTools());
        foreach (var group in page.Groups)
        {
            var fields = group.Fields.Where(f => f.Kind != FieldKind.Custom).ToList();
            if (fields.Count == 0) continue;
            var card = Card(group.Title, group.Help);
            foreach (var f in fields) card.Children.Add(Row(f));
            stack.Children.Add(card.Parent as FrameworkElement ?? card);
        }
        return stack;
    }

    private StackPanel Card(string title, string? help = null)
    {
        var inner = new StackPanel();
        inner.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(), FontFamily = (FontFamily)FindResource("Display"), FontSize = 11,
            Foreground = (Brush)FindResource("Accent"), Margin = new Thickness(0, 0, 0, help is null ? 6 : 2),
        });
        if (help is not null) inner.Children.Add(Dim(help, new Thickness(0, 0, 0, 6)));
        _ = new Border
        {
            Child = inner, Background = (Brush)FindResource("Card"), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(18, 14, 18, 8), Margin = new Thickness(0, 0, 0, 14),
        };
        return inner;
    }

    private TextBlock Dim(string text, Thickness? margin = null) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = (Brush)FindResource("Dim"),
        Margin = margin ?? new Thickness(0),
    };

    /// <summary>Label (and help) on the left, the control on the right, an error line under it.</summary>
    private Grid LabeledRow(string label, string? help, FrameworkElement control, TextBlock? error = null)
    {
        var g = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        left.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        if (help is not null) left.Children.Add(Dim(help, new Thickness(0, 2, 0, 0)));
        g.Children.Add(left);
        var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(control);
        if (error is not null) right.Children.Add(error);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return g;
    }

    private TextBlock ErrorText() => new()
    {
        Foreground = (Brush)FindResource("Bad"), FontSize = 11, Margin = new Thickness(2, 3, 0, 0), Visibility = Visibility.Collapsed,
        TextWrapping = TextWrapping.Wrap,
    };

    private FrameworkElement Row(SettingField f)
    {
        var error = ErrorText();
        FrameworkElement control = f.Kind switch
        {
            FieldKind.Toggle => Toggle(f),
            FieldKind.Slider => SliderControl(f),
            FieldKind.Choice => ChoiceControl(f),
            FieldKind.Hotkey => HotkeyControl(f, error),
            FieldKind.Folder => FolderControl(f),
            _ => TextControl(f, error),
        };
        return LabeledRow(f.Label, f.Help, control, error);
    }

    private FrameworkElement Toggle(SettingField f)
    {
        var t = new CheckBox { IsChecked = Value(f.Path)?.GetValue<bool>() == true, HorizontalAlignment = HorizontalAlignment.Right };
        t.Content = t.IsChecked == true ? "On" : "Off";
        t.Click += (_, _) =>
        {
            t.Content = t.IsChecked == true ? "On" : "Off";
            SetValue(f.Path, t.IsChecked == true);
        };
        return t;
    }

    private FrameworkElement TextControl(SettingField f, TextBlock error)
    {
        var box = new TextBox { Text = Text(f.Path) };
        var placeholder = f.Kind switch { FieldKind.OptionalNumber => "Automatic", FieldKind.Endpoint => "Off", _ => null };
        box.TextChanged += (_, _) =>
        {
            var problem = SettingsSchema.Parse(f, box.Text, out var node);
            SetError(f.Path, problem, error, box);
            if (problem is null) SetValue(f.Path, node);
        };
        var field = placeholder is null ? (FrameworkElement)box : WithPlaceholder(box, placeholder);
        if (f.Unit is null) return field;
        var dock = new DockPanel();
        var unit = Dim(f.Unit, new Thickness(8, 0, 0, 0));
        unit.VerticalAlignment = VerticalAlignment.Center;
        unit.MinWidth = 44;
        DockPanel.SetDock(unit, Dock.Right);
        dock.Children.Add(unit);
        dock.Children.Add(field);
        return dock;
    }

    /// <summary>Dim hint text over an empty text box.</summary>
    private Grid WithPlaceholder(TextBox box, string hint)
    {
        System.Windows.Automation.AutomationProperties.SetName(box, hint);
        var label = new HintText
        {
            Text = hint, IsHitTestVisible = false, Foreground = (Brush)FindResource("Dim"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed,
        };
        box.TextChanged += (_, _) => label.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var g = new Grid();
        g.Children.Add(box);
        g.Children.Add(label);
        return g;
    }

    private FrameworkElement SliderControl(SettingField f)
    {
        var value = Value(f.Path)?.GetValue<double>() ?? f.Min;
        var slider = new Slider
        {
            Minimum = f.Min, Maximum = f.Max, Value = value, VerticalAlignment = VerticalAlignment.Center,
            SmallChange = (f.Max - f.Min) / 100, LargeChange = (f.Max - f.Min) / 10,
        };
        var label = new TextBlock { Width = 52, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Text = FormatSlider(f, value) };
        slider.ValueChanged += (_, e) =>
        {
            var v = Math.Round(e.NewValue, 3);
            label.Text = FormatSlider(f, v);
            SetValue(f.Path, v);
        };
        var dock = new DockPanel();
        DockPanel.SetDock(label, Dock.Right);
        dock.Children.Add(label);
        dock.Children.Add(slider);
        return dock;
    }

    private static string FormatSlider(SettingField f, double v) => v.ToString(f.Format, System.Globalization.CultureInfo.InvariantCulture);

    private FrameworkElement ChoiceControl(SettingField f)
    {
        var current = Text(f.Path);
        // A value set in config.json that the list doesn't have (e.g. another speech model) stays selectable.
        var choices = f.Choices is { } list && !string.IsNullOrEmpty(current) && list.All(c => c.Value != current)
            ? [.. list, new Choice(current, current)]
            : f.Choices;
        var box = new ComboBox
        {
            ItemsSource = choices, DisplayMemberPath = nameof(Choice.Label), SelectedValuePath = nameof(Choice.Value),
            SelectedValue = Text(f.Path), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedValue is string s && SettingsSchema.Parse(f, s, out var node) is null) SetValue(f.Path, node);
        };
        return box;
    }

    private FrameworkElement HotkeyControl(SettingField f, TextBlock error)
    {
        var box = new TextBox { Text = Text(f.Path), IsReadOnly = true, IsReadOnlyCaretVisible = false, Cursor = Cursors.Hand };
        box.ToolTip = "Click, then press the key combination (with Ctrl, Alt, Shift or Win)";
        box.PreviewKeyDown += (_, e) =>
        {
            e.Handled = true;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
                return;
            if (key is Key.Tab) { e.Handled = false; return; }
            var parts = new List<string>();
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
            parts.Add(key.ToString());
            var spec = string.Join("+", parts);
            box.Text = spec;
            var problem = parts.Count < 2 && !(key >= Key.F1 && key <= Key.F24) ? "Add Ctrl, Alt, Shift or Win (or use an F key)"
                : !OverlayWindow.TryParseHotkey(spec, out uint _, out uint _) ? "That key can't be a hotkey"
                : null;
            SetError(f.Path, problem, error, box);
            if (problem is null) SetValue(f.Path, spec);
        };
        return box;
    }

    private FrameworkElement FolderControl(SettingField f)
    {
        var box = new TextBox { Text = Text(f.Path) };
        box.TextChanged += (_, _) => SetValue(f.Path, box.Text.Trim());
        var browse = new Button { Content = "Browse…", Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = f.Label };
            if (!string.IsNullOrWhiteSpace(box.Text) && System.IO.Directory.Exists(box.Text)) dlg.InitialDirectory = box.Text;
            if (dlg.ShowDialog(this) == true) box.Text = dlg.FolderName;
        };
        var dock = new DockPanel();
        DockPanel.SetDock(browse, Dock.Right);
        dock.Children.Add(browse);
        dock.Children.Add(WithPlaceholder(box, "Default folder"));
        return dock;
    }

    // ---------------------------------------------------------------- AI connection

    private static readonly Choice[] Formats =
    [
        new(nameof(AiApiFormat.ChatCompletions), "OpenAI-compatible · Chat Completions"),
        new(nameof(AiApiFormat.Responses), "OpenAI Responses-compatible · Responses"),
        new(nameof(AiApiFormat.AnthropicMessages), "Anthropic · Messages"),
    ];

    private FrameworkElement BuildAiConnection()
    {
        var card = Card("Connection", "Any OpenAI-compatible (Chat Completions), Responses-compatible or Anthropic endpoint. The coach still falls back to rule-based lines when the AI is slow, offline or makes something up.");

        // Enabled
        card.Children.Add(Row(_fields["Ai.Enabled"]));

        // Provider preset
        _providerBox = new ComboBox { ItemsSource = AiProviders.All, DisplayMemberPath = nameof(AiProviderPreset.Name), HorizontalAlignment = HorizontalAlignment.Stretch };
        _providerBox.SelectedItem = AiProviders.Find(Text("Ai.Provider")) ?? AiProviders.Find(AiProviders.Custom);
        _providerBox.SelectionChanged += (_, _) => OnProviderChanged();
        card.Children.Add(LabeledRow("Provider", "Fills in the base URL and API format.", _providerBox));

        // Format
        _formatBox = new ComboBox
        {
            ItemsSource = Formats, DisplayMemberPath = nameof(Choice.Label), SelectedValuePath = nameof(Choice.Value),
            SelectedValue = Text("Ai.Format"), HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _formatBox.SelectionChanged += (_, _) =>
        {
            if (_formatBox.SelectedValue is string s) SetValue("Ai.Format", s);
            if (!_suppress) MarkCustom();
            InvalidateModels();
        };
        card.Children.Add(LabeledRow("API format", "Chat Completions works with almost every provider and local server.", _formatBox));

        // Base URL
        var urlError = ErrorText();
        _baseUrlBox = new TextBox { Text = Text("Ai.BaseUrl") };
        _baseUrlBox.TextChanged += (_, _) =>
        {
            var url = _baseUrlBox.Text.Trim();
            var problem = url.Length == 0 ? "Needed"
                : !Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https") ? "Use an http(s) URL, e.g. https://api.openai.com/v1"
                : null;
            SetError("Ai.BaseUrl", problem, urlError, _baseUrlBox);
            if (problem is null) SetValue("Ai.BaseUrl", url);
            if (!_suppress) MarkCustom();
            InvalidateModels();
            UpdateKeyStatus();
        };
        card.Children.Add(LabeledRow("Base URL", "Up to /v1 — the endpoint path is added for you.", _baseUrlBox, urlError));

        // API key
        _keyBox = new PasswordBox();
        _keyBox.PasswordChanged += (_, _) =>
        {
            _keyEdit = _keyBox.Password.Length > 0 ? _keyBox.Password.Trim() : null;
            UpdateKeyStatus();
            UpdateButtons();
            InvalidateModels();
        };
        var clear = new Button { Content = "Remove", Margin = new Thickness(8, 0, 0, 0), ToolTip = "Delete the saved key" };
        clear.Click += (_, _) =>
        {
            _keyBox.Password = "";
            _keyEdit = _savedKey is null ? null : "";
            UpdateKeyStatus();
            UpdateButtons();
            InvalidateModels();
        };
        var keyDock = new DockPanel();
        DockPanel.SetDock(clear, Dock.Right);
        keyDock.Children.Add(clear);
        keyDock.Children.Add(_keyBox);
        _keyStatus = Dim("", new Thickness(2, 4, 0, 0));
        var keyPanel = new StackPanel();
        keyPanel.Children.Add(keyDock);
        keyPanel.Children.Add(_keyStatus);
        card.Children.Add(LabeledRow("API key", "Encrypted with Windows DPAPI: only your Windows user can read it.", keyPanel));
        UpdateKeyStatus();

        // Model: search + drop-down + refresh
        _modelSearch = new TextBox { ToolTip = "Type to filter the model list" };
        _modelSearch.TextChanged += (_, _) =>
        {
            ApplyModelFilter();
            if (_modelSearch.IsKeyboardFocused && _modelBox!.Items.Count > 0) _modelBox.IsDropDownOpen = true;
        };
        _modelSearch.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is Key.Down or Key.Enter && _modelBox!.Items.Count > 0)
            {
                _modelBox.IsDropDownOpen = true;
                _modelBox.Focus();
                if (_modelBox.SelectedIndex < 0) _modelBox.SelectedIndex = 0;
                e.Handled = true;
            }
        };
        _refreshButton = new Button { Content = "\uE72C", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Fetch the models this key can use", MinWidth = 40 };
        _refreshButton.Click += async (_, _) => await RefreshModelsAsync(quiet: false);
        var searchDock = new DockPanel();
        DockPanel.SetDock(_refreshButton, Dock.Right);
        searchDock.Children.Add(_refreshButton);
        searchDock.Children.Add(WithPlaceholder(_modelSearch, "Search models…"));

        _modelBox = new ComboBox
        {
            IsEditable = true, IsTextSearchEnabled = false, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 360, Text = Text("Ai.Model"),
        };
        TextSearch.SetTextPath(_modelBox, nameof(AiModelInfo.Id));
        _modelBox.ItemTemplate = ModelTemplate();
        _modelBox.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) =>
        {
            var model = _modelBox.Text.Trim();
            SetValue("Ai.Model", model);
        }));
        _modelBox.Loaded += (_, _) => _modelBox.Text = Text("Ai.Model");
        _modelStatus = Dim("Press ↻ to fetch the models you can use, or type a model id.", new Thickness(2, 4, 0, 0));
        var modelPanel = new StackPanel();
        modelPanel.Children.Add(searchDock);
        modelPanel.Children.Add(_modelBox);
        modelPanel.Children.Add(_modelStatus);
        card.Children.Add(LabeledRow("Model", "Fast, small models work best: the reply has about 4 seconds.", modelPanel));

        // Test
        var test = new Button { Content = "Test connection" };
        _testStatus = Dim("", new Thickness(0, 6, 0, 0));
        test.Click += async (_, _) => await TestConnectionAsync(test);
        var testPanel = new StackPanel();
        testPanel.Children.Add(test);
        testPanel.Children.Add(_testStatus);
        card.Children.Add(LabeledRow("Check", "Sends one short request with the values above (unsaved ones too).", testPanel));

        return (FrameworkElement)card.Parent;
    }

    private static DataTemplate ModelTemplate()
    {
        var t = new DataTemplate(typeof(AiModelInfo));
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var id = new FrameworkElementFactory(typeof(TextBlock));
        id.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(AiModelInfo.Id)));
        panel.AppendChild(id);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(AiModelInfo.DisplayName)) { StringFormat = "   {0}" });
        name.SetValue(TextBlock.ForegroundProperty, new SolidColorBrush(Color.FromRgb(0x8A, 0x98, 0xA5)));
        panel.AppendChild(name);
        t.VisualTree = panel;
        return t;
    }

    private void OnProviderChanged()
    {
        if (_suppress || _providerBox?.SelectedItem is not AiProviderPreset p) return;
        SetValue("Ai.Provider", p.Id);
        if (p.Id == AiProviders.Custom) return;
        _suppress = true;
        try
        {
            _baseUrlBox!.Text = p.BaseUrl;
            _formatBox!.SelectedValue = p.Format.ToString();
            _modelBox!.Text = p.DefaultModel ?? "";
            if (_modelSearch is not null) _modelSearch.Text = "";
        }
        finally
        {
            _suppress = false;
        }
        InvalidateModels();
        _models = [];
        ApplyModelFilter();
        if (CurrentKey() is not null || !p.NeedsKey) _ = RefreshModelsAsync(quiet: true);
        else _modelStatus!.Text = "Enter the API key, then press ↻ to fetch the models.";
    }

    /// <summary>Editing the URL or format by hand means it's no longer the preset.</summary>
    private void MarkCustom()
    {
        if (_providerBox?.SelectedItem is not AiProviderPreset p || p.Id == AiProviders.Custom) return;
        var url = AiClient.NormalizeBaseUrl(_baseUrlBox?.Text ?? "");
        var fmt = _formatBox?.SelectedValue as string;
        if (url.Equals(AiClient.NormalizeBaseUrl(p.BaseUrl), StringComparison.OrdinalIgnoreCase) && fmt == p.Format.ToString()) return;
        _suppress = true;
        try { _providerBox.SelectedItem = AiProviders.Find(AiProviders.Custom); }
        finally { _suppress = false; }
        SetValue("Ai.Provider", AiProviders.Custom);
    }

    private AiApiFormat CurrentFormat() => Enum.TryParse<AiApiFormat>(Text("Ai.Format"), out var f) ? f : AiApiFormat.ChatCompletions;

    /// <summary>The key a request would use right now: typed, else saved (unless removed), with the env override rule.</summary>
    private string? CurrentKey()
    {
        var saved = _keyEdit switch { null => _savedKey, "" => null, var k => k };
        var key = EngineerConfig.ResolveApiKey(saved, Text("Ai.BaseUrl"));
        return key is null && AiClient.IsLocal(Text("Ai.BaseUrl")) ? "" : key;
    }

    private void UpdateKeyStatus()
    {
        if (_keyStatus is null) return;
        var envUsed = EngineerConfig.ApiKeyFromEnvironment
                      && EngineerConfig.ResolveApiKey(_keyEdit switch { null => _savedKey, "" => null, var k => k }, Text("Ai.BaseUrl")) == Environment.GetEnvironmentVariable("AI_GATEWAY_API_KEY");
        _keyStatus.Text = _keyEdit switch
        {
            "" => "The saved key will be removed when you save.",
            not null => "New key — saved encrypted when you press Apply or Save.",
            _ when envUsed => "Using the AI_GATEWAY_API_KEY environment variable.",
            _ when _savedKey is not null => "A key is saved. Type a new one to replace it.",
            _ when AiClient.IsLocal(Text("Ai.BaseUrl")) => "Local server: no key needed.",
            _ => "No key saved: the coach uses rule-based lines.",
        };
    }

    private void InvalidateModels()
    {
        if (_modelsFor is not null && _modelsFor != ModelsCacheKey())
        {
            _modelsCts?.Cancel();
            _modelsFor = null;
        }
    }

    private string ModelsCacheKey() => $"{CurrentFormat()}|{AiClient.NormalizeBaseUrl(Text("Ai.BaseUrl"))}|{CurrentKey()?.GetHashCode()}";

    private async Task RefreshModelsAsync(bool quiet)
    {
        if (_modelStatus is null || _refreshButton is null) return;
        var key = CurrentKey();
        if (key is null)
        {
            if (!quiet) _modelStatus.Text = "Enter the API key first.";
            return;
        }
        _modelsCts?.Cancel();
        var cts = _modelsCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var cacheKey = ModelsCacheKey();
        _refreshButton.IsEnabled = false;
        _modelStatus.Foreground = (Brush)FindResource("Dim");
        _modelStatus.Text = "Fetching models…";
        try
        {
            var client = new AiClient(_http, CurrentFormat(), Text("Ai.BaseUrl"), key);
            var models = await client.ListModelsAsync(cts.Token);
            if (cts.IsCancellationRequested) return;
            _models = models.ToList();
            _modelsFor = cacheKey;
            ApplyModelFilter();
            var current = Text("Ai.Model");
            var known = current.Length == 0 || _models.Any(m => m.Id == current);
            _modelStatus.Text = _models.Count == 0 ? "The server returned no models; type a model id."
                : known ? $"{_models.Count} models available."
                : $"{_models.Count} models available. \"{current}\" isn't in the list — pick one or keep it if you know it works.";
        }
        catch (OperationCanceledException) when (!cts.IsCancellationRequested || _modelsCts != cts)
        {
        }
        catch (Exception ex)
        {
            _modelStatus.Foreground = (Brush)FindResource("Bad");
            _modelStatus.Text = ex is OperationCanceledException ? "Timed out fetching models." : $"Couldn't fetch models: {ex.Message}";
        }
        finally
        {
            if (_modelsCts == cts) _refreshButton.IsEnabled = true;
        }
    }

    private void ApplyModelFilter()
    {
        if (_modelBox is null) return;
        var q = _modelSearch?.Text.Trim() ?? "";
        var terms = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var list = terms.Length == 0 ? _models
            : _models.Where(m => terms.All(t => m.Id.Contains(t, StringComparison.OrdinalIgnoreCase)
                                                || (m.DisplayName?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false))).ToList();
        var text = _modelBox.Text;
        _modelBox.ItemsSource = list;
        _modelBox.Text = text; // changing the items must not change the chosen model
        if (_models.Count > 0 && _modelStatus is not null && terms.Length > 0)
        {
            _modelStatus.Foreground = (Brush)FindResource("Dim");
            _modelStatus.Text = list.Count == 0 ? $"No model matches \"{q}\"." : $"{list.Count} of {_models.Count} models match \"{q}\".";
        }
    }

    private async Task TestConnectionAsync(Button button)
    {
        var key = CurrentKey();
        if (key is null)
        {
            _testStatus!.Foreground = (Brush)FindResource("Bad");
            _testStatus.Text = "Enter the API key first.";
            return;
        }
        var model = Text("Ai.Model");
        if (model.Length == 0)
        {
            _testStatus!.Foreground = (Brush)FindResource("Bad");
            _testStatus.Text = "Pick a model first.";
            return;
        }
        button.IsEnabled = false;
        _testStatus!.Foreground = (Brush)FindResource("Dim");
        _testStatus.Text = "Asking…";
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var client = new AiClient(_http, CurrentFormat(), Text("Ai.BaseUrl"), key);
            var maxTokens = int.TryParse(Text("Ai.MaxOutputTokens"), out var m) ? m : 150;
            double? temp = double.TryParse(Text("Ai.Temperature"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : null;
            var reply = await client.CompleteAsync(model, "You are a race engineer on team radio. Reply in at most 8 words.",
                "Radio check. Confirm you can hear me.", maxTokens, temp, cts.Token);
            var secs = sw.Elapsed.TotalSeconds;
            var timeout = double.TryParse(Text("Ai.TimeoutSeconds"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var to) ? to : 4;
            _testStatus.Foreground = (Brush)FindResource(secs <= timeout ? "Good" : "Accent");
            _testStatus.Text = $"OK in {secs:0.0} s: \"{reply.Trim()}\"" + (secs > timeout ? $"\nSlower than the {timeout:0.#} s timeout: in the car the rule-based line would be used." : "");
        }
        catch (Exception ex)
        {
            _testStatus.Foreground = (Brush)FindResource("Bad");
            _testStatus.Text = ex is OperationCanceledException ? "No reply within 30 s." : ex.Message;
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    // ---------------------------------------------------------------- voice tools

    private FrameworkElement BuildVoiceTools()
    {
        var card = Card("Try it");
        var status = Dim("", new Thickness(0, 6, 0, 0));
        var test = new Button { Content = "Play a test call" };
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            status.Foreground = (Brush)FindResource("Dim");
            status.Text = "Loading the voice…";
            try
            {
                var speech = EngineerConfig.FromJson(_root).Speech with { Enabled = true };
                var speechKey = EngineerConfig.ResolveSpeechApiKey(_keyEdit switch { null => _savedKey, "" => null, var k => k }, Text("Ai.BaseUrl"), speech.OnlineBaseUrl);
                await Task.Run(async () =>
                {
                    var speaker = SpeakerFactory.Create(speech, Log.Info, speechKey);
                    try
                    {
                        Dispatcher.Invoke(() => status.Text = "Speaking…");
                        await speaker.SpeakAsync("1:48.3, 4 tenths off your best. Lost it into T4, braked 15m early, brake later.", CancellationToken.None);
                    }
                    finally
                    {
                        (speaker as IDisposable)?.Dispose();
                    }
                });
                status.Text = "";
            }
            catch (Exception ex)
            {
                status.Foreground = (Brush)FindResource("Bad");
                status.Text = ex.Message;
            }
            finally
            {
                test.IsEnabled = true;
            }
        };
        var testPanel = new StackPanel();
        testPanel.Children.Add(test);
        testPanel.Children.Add(status);
        card.Children.Add(LabeledRow("Test voice", "Uses the settings on this page, saved or not.", testPanel));

        var dlStatus = Dim("", new Thickness(0, 6, 0, 0));
        var download = new Button { Content = "Download voice model" };
        void RefreshInstalled()
        {
            var installed = ModelDownloader.KokoroInstalled(EngineerConfig.FromJson(_root).Speech);
            download.IsEnabled = !installed;
            download.Content = installed ? "Installed" : "Download voice model";
        }
        RefreshInstalled();
        download.Click += async (_, _) =>
        {
            download.IsEnabled = false;
            dlStatus.Foreground = (Brush)FindResource("Dim");
            dlStatus.Text = "Starting…";
            try
            {
                await Task.Run(() => ModelDownloader.DownloadKokoroAsync(p => Dispatcher.BeginInvoke(() => dlStatus.Text = p)));
                dlStatus.Text = "Installed. Press Apply to switch the engineer to it.";
                _changed.Add("Speech.Engine");
                UpdateButtons();
            }
            catch (Exception ex)
            {
                dlStatus.Foreground = (Brush)FindResource("Bad");
                dlStatus.Text = $"Download failed: {ex.Message}";
            }
            RefreshInstalled();
        };
        var dlPanel = new StackPanel();
        dlPanel.Children.Add(download);
        dlPanel.Children.Add(dlStatus);
        card.Children.Add(LabeledRow("Kokoro voice model", "About 150 MB, one-time. Without it the Windows voice is used.", dlPanel));
        return (FrameworkElement)card.Parent;
    }

    private static void Shell(string exe, string arg)
    {
        try { Process.Start(new ProcessStartInfo(exe, $"\"{arg}\"") { UseShellExecute = true }); }
        catch (Exception ex) { Log.Warn($"Open {arg} failed: {ex.Message}"); }
    }
}

/// <summary>Placeholder label: invisible to UI Automation, so screen readers and automation reach the text box under it.</summary>
internal sealed class HintText : TextBlock
{
    protected override System.Windows.Automation.Peers.AutomationPeer? OnCreateAutomationPeer() => null;
}
