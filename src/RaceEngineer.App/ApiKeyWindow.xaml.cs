using System.Windows;

namespace RaceEngineer.App;

public partial class ApiKeyWindow : Window
{
    public string? EnteredKey { get; private set; }

    public ApiKeyWindow(bool hasKey, bool envOverride)
    {
        InitializeComponent();
        Hint.Text = envOverride
            ? "Note: the AI_GATEWAY_API_KEY environment variable is set and takes priority over the key saved here."
            : hasKey ? "A key is already saved; saving a new one replaces it." : "Without a key, the coach only uses rule-based lines.";
        Loaded += (_, _) => Key.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Key.Password)) return;
        EnteredKey = Key.Password.Trim();
        DialogResult = true;
    }
}
