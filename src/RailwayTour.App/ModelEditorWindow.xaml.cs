using System.Windows;
using RailwayTour.Core.Settings;

namespace RailwayTour.App;

public partial class ModelEditorWindow : Window
{
    private readonly ApiEndpoint _endpoint;

    public ModelEditorWindow(ApiEndpoint endpoint)
    {
        InitializeComponent();
        _endpoint = endpoint;

        ThinkingCombo.ItemsSource = Enum.GetValues<ThinkingLevel>()
            .Select(x => new { Value = x, Display = x.ToDisplay() })
            .ToList();
        ThinkingCombo.DisplayMemberPath = "Display";
        ThinkingCombo.SelectedValuePath = "Value";

        NameBox.Text = endpoint.Name;
        NicknameBox.Text = endpoint.Nickname;
        ProviderBox.Text = endpoint.Provider;
        BaseUrlBox.Text = endpoint.BaseUrl;
        KeyBox.Password = endpoint.ApiKey;
        ModelBox.Text = endpoint.Model;
        ThinkingCombo.SelectedValue = endpoint.Thinking;
        TempBox.Text = endpoint.Temperature.ToString("0.##");
        MaxTokensBox.Text = endpoint.MaxTokens.ToString();
        JsonModeCheck.IsChecked = endpoint.UseJsonMode;
        ExtraBox.Text = endpoint.ExtraJson;

        PriceInBox.Text = endpoint.PriceInputPerMillion.ToString("0.####");
        PriceOutBox.Text = endpoint.PriceOutputPerMillion.ToString("0.####");
        CurrencyCombo.ItemsSource = new[] { "cny", "usd" };
        CurrencyCombo.SelectedItem = string.Equals(endpoint.PriceCurrency, "usd", StringComparison.OrdinalIgnoreCase)
            ? "usd" : "cny";
    }

    private void OkClick(object sender, RoutedEventArgs e)
    {
        _endpoint.Name = string.IsNullOrWhiteSpace(NameBox.Text) ? _endpoint.Name : NameBox.Text.Trim();
        _endpoint.Nickname = NicknameBox.Text.Trim();
        _endpoint.Provider = ProviderBox.Text.Trim();
        _endpoint.BaseUrl = BaseUrlBox.Text.Trim();
        _endpoint.ApiKey = KeyBox.Password;
        _endpoint.Model = ModelBox.Text.Trim();
        _endpoint.Thinking = ThinkingCombo.SelectedValue is ThinkingLevel t ? t : ThinkingLevel.None;
        if (double.TryParse(TempBox.Text, out var temp)) _endpoint.Temperature = temp;
        if (int.TryParse(MaxTokensBox.Text, out var mt)) _endpoint.MaxTokens = mt;
        _endpoint.UseJsonMode = JsonModeCheck.IsChecked == true;
        _endpoint.ExtraJson = ExtraBox.Text.Trim();

        if (decimal.TryParse(PriceInBox.Text, out var pin)) _endpoint.PriceInputPerMillion = pin;
        if (decimal.TryParse(PriceOutBox.Text, out var pout)) _endpoint.PriceOutputPerMillion = pout;
        _endpoint.PriceCurrency = CurrencyCombo.SelectedItem as string ?? "cny";

        DialogResult = true;
        Close();
    }

    private void CancelClick(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
