using System.Windows;

namespace RaceEngineer.App;

public partial class ApiKeyWindow : Window
{
    public string? EnteredKey { get; private set; }

    public ApiKeyWindow(bool hasKey, bool envOverride)
    {
        InitializeComponent();
        Hint.Text = envOverride
            ? "注意：已设置环境变量 AI_GATEWAY_API_KEY，它优先于这里保存的 key。"
            : hasKey ? "已保存过一个 key；保存新的会覆盖它。" : "没有 key 时，教练只用规则模板。";
        Loaded += (_, _) => Key.Focus();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Key.Password)) return;
        EnteredKey = Key.Password.Trim();
        DialogResult = true;
    }
}
