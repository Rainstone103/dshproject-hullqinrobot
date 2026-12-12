using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using RailwayTour.Core.Settings;

namespace RailwayTour.App;

/// <summary>
/// 导入 API 窗口。
/// 结构按用户要求：
///   模型类型（主流 / 非主流）→ 模型地址（选厂商或填自定义）→ Key（可检测）
///   → 模型名称（检测后从真实列表选）→ 思考强度（不思考/低/中/高/最高）→ 添加
/// </summary>
public partial class ImportModelsWindow : Window
{
    /// <summary>最终要导入的模型（用户可能连续添加多个）。</summary>
    public List<ApiEndpoint> Imported { get; } = new();

    private readonly List<ApiEndpoint> _pending = new();
    private bool _ready;

    public ImportModelsWindow()
    {
        InitializeComponent();

        ProviderCombo.ItemsSource = ProviderPresets.Mainstream;
        ProviderCombo.DisplayMemberPath = "Name";
        ProviderCombo.SelectedIndex = 0;

        ThinkingCombo.ItemsSource = new[] { "不思考", "低", "中", "高", "最高" };
        ThinkingCombo.SelectedIndex = 0;

        PendingList.ItemsSource = _pending;
        PendingList.DisplayMemberPath = "DisplayLong";

        _ready = true;
        ApplyProvider();
    }

    private bool IsMainstream => MainstreamRadio.IsChecked == true;

    private ProviderPreset CurrentPreset =>
        (IsMainstream ? ProviderCombo.SelectedItem as ProviderPreset : null) ?? ProviderPresets.Custom;

    /// <summary>主流 / 非主流切换：换地址输入控件。</summary>
    private void KindChanged(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;

        var main = IsMainstream;
        ProviderCombo.Visibility = main ? Visibility.Visible : Visibility.Collapsed;
        BaseUrlBox.Visibility = main ? Visibility.Collapsed : Visibility.Visible;
        BaseUrlHint.Visibility = main ? Visibility.Collapsed : Visibility.Visible;

        ApplyProvider();
    }

    private void ProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        ApplyProvider();
    }

    /// <summary>把厂商预设填进界面（地址、模型候选、单价、思考强度提示）。</summary>
    private void ApplyProvider()
    {
        var preset = CurrentPreset;

        if (IsMainstream)
            BaseUrlBox.Text = preset.BaseUrl;

        // 模型候选：先用预设列表，检测后会被真实列表替换
        ModelCombo.ItemsSource = preset.Models;
        ModelCombo.Text = preset.Models.FirstOrDefault() ?? string.Empty;

        PriceInBox.Text = preset.PriceIn > 0 ? preset.PriceIn.ToString(CultureInfo.InvariantCulture) : string.Empty;
        PriceOutBox.Text = preset.PriceOut > 0 ? preset.PriceOut.ToString(CultureInfo.InvariantCulture) : string.Empty;
        CurrencyText.Text = preset.Currency == "usd" ? "$" : "¥";

        // 思考强度：不支持的就禁用下拉
        ThinkingCombo.IsEnabled = preset.SupportsThinking;
        if (!preset.SupportsThinking) ThinkingCombo.SelectedIndex = 0;

        ThinkingHint.Text = preset.Style switch
        {
            ThinkingStyle.ReasoningEffort => "这家用 reasoning_effort（low/medium/high）",
            ThinkingStyle.ThinkingToggle => "这家用 thinking={type:enabled}，不支持细分档位",
            ThinkingStyle.ThinkingEnabled => "这家用 thinking={type:enabled}，不分档",
            ThinkingStyle.AnthropicBudget => "这家用 thinking.budget_tokens 控制预算",
            _ => "这家没有思考强度参数，会自动忽略"
        };

        ProbeText.Text = string.Empty;
    }

    /// <summary>检测 Key：请求 /models 验证并拉真实模型列表。</summary>
    private async void ProbeClick(object sender, RoutedEventArgs e)
    {
        var baseUrl = IsMainstream ? CurrentPreset.BaseUrl : BaseUrlBox.Text.Trim();
        var key = KeyBox.Password;

        ProbeText.Text = "检测中…";
        var result = await ModelDiscovery.ProbeAsync(baseUrl, key);

        ProbeText.Text = result.Message;
        if (!result.Ok) return;

        if (result.Models.Count > 0)
        {
            var keep = ModelCombo.Text;
            ModelCombo.ItemsSource = result.Models;
            ModelCombo.Text = result.Models.Contains(keep) ? keep : result.Models[0];
        }
    }

    /// <summary>把当前表单收集成一个模型，校验通过返回它。</summary>
    private ApiEndpoint? Collect()
    {
        var preset = CurrentPreset;
        var baseUrl = (IsMainstream ? preset.BaseUrl : BaseUrlBox.Text).Trim();
        var key = KeyBox.Password.Trim();
        var model = (ModelCombo.Text ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            ProbeText.Text = "请填写模型地址";
            return null;
        }
        if (string.IsNullOrWhiteSpace(key))
        {
            ProbeText.Text = "请填写 Key";
            return null;
        }
        if (string.IsNullOrWhiteSpace(model))
        {
            ProbeText.Text = "请填写或选择模型名称";
            return null;
        }

        var ep = new ApiEndpoint
        {
            Name = model,
            Nickname = NicknameBox.Text.Trim(),
            Provider = preset.Name,
            BaseUrl = baseUrl,
            Model = model,
            Thinking = ThinkingCombo.SelectedIndex switch
            {
                1 => ThinkingLevel.Low,
                2 => ThinkingLevel.Medium,
                3 => ThinkingLevel.High,
                4 => ThinkingLevel.Max,
                _ => ThinkingLevel.None
            },
            PriceCurrency = preset.Currency,
            UseJsonMode = true
        };

        if (decimal.TryParse(PriceInBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var pin))
            ep.PriceInputPerMillion = pin;
        if (decimal.TryParse(PriceOutBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var pout))
            ep.PriceOutputPerMillion = pout;

        ep.SetApiKey(key);   // 立刻加密存起来
        return ep;
    }

    private void AddOneClick(object sender, RoutedEventArgs e)
    {
        var ep = Collect();
        if (ep == null) return;

        _pending.Add(ep);
        RefreshPending();
        ProbeText.Text = $"已加入待添加：{ep.DisplayLong}";
        NicknameBox.Text = string.Empty;
    }

    private void RefreshPending()
    {
        // ListBox 绑的是 List，改动后要手动刷新
        PendingList.ItemsSource = null;
        PendingList.ItemsSource = _pending;
    }

    private void ImportClick(object sender, RoutedEventArgs e)
    {
        // 表单里还有没点「添加」的，也一起导入
        if (_pending.Count == 0)
        {
            var ep = Collect();
            if (ep == null) return;
            _pending.Add(ep);
        }

        Imported.AddRange(_pending);
        DialogResult = true;
        Close();
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
