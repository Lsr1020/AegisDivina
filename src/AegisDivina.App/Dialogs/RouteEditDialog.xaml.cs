using System.Windows;
using System.Windows.Controls;
using AegisDivina.Core.Models;

namespace AegisDivina.App.Dialogs;

public partial class RouteEditDialog : Window
{
    private readonly string? _existingId;
    private readonly IReadOnlyCollection<int>? _extraProtectedPorts;

    public RouteNode? ResultRoute { get; private set; }

    public RouteEditDialog(RouteNode? existing = null, IReadOnlyCollection<int>? extraProtectedPorts = null)
    {
        InitializeComponent();
        _extraProtectedPorts = extraProtectedPorts;

        if (existing is not null)
        {
            _existingId = existing.Id;
            NameBox.Text = existing.Name;
            HostBox.Text = existing.Host;
            PortBox.Text = existing.Port.ToString();
            SchemeCombo.SelectedIndex = existing.Scheme.Trim().ToLowerInvariant() switch
            {
                "socks5h" => 1,
                "socks5" => 2,
                _ => 0
            };
        }
        else
        {
            ApplyPreset("Clash Verge (127.0.0.1:7897)", 0, "127.0.0.1", 7897);
        }

        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    private void OnPresetClashVergeClick(object sender, RoutedEventArgs e)
        => ApplyPreset("Clash Verge (127.0.0.1:7897)", 0, "127.0.0.1", 7897);

    private void OnPresetClashClick(object sender, RoutedEventArgs e)
        => ApplyPreset("Clash (127.0.0.1:7890)", 0, "127.0.0.1", 7890);

    private void OnPresetMixed7899Click(object sender, RoutedEventArgs e)
        => ApplyPreset("混合代理 (127.0.0.1:7899)", 0, "127.0.0.1", 7899);

    private void OnPresetV2RaySocksClick(object sender, RoutedEventArgs e)
        => ApplyPreset("v2rayN SOCKS5 (127.0.0.1:10808)", 1, "127.0.0.1", 10808);

    private void OnPresetV2RayHttpClick(object sender, RoutedEventArgs e)
        => ApplyPreset("v2rayN HTTP (127.0.0.1:10809)", 0, "127.0.0.1", 10809);

    private void ApplyPreset(string name, int schemeIndex, string host, int port)
    {
        NameBox.Text = name;
        SchemeCombo.SelectedIndex = schemeIndex;
        HostBox.Text = host;
        PortBox.Text = port.ToString();
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(PortBox.Text.Trim(), out var port))
        {
            ShowError("端口必须是 1 到 65535 之间的整数。");
            return;
        }

        var scheme = (SchemeCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "http";
        var candidate = new RouteNode
        {
            Id = string.IsNullOrWhiteSpace(_existingId) ? $"route-{Guid.NewGuid():N}"[..14] : _existingId,
            Name = NameBox.Text.Trim(),
            Scheme = scheme,
            Host = HostBox.Text.Trim(),
            Port = port,
            IsBuiltInDirect = false
        };

        var (valid, reason) = candidate.Validate(_extraProtectedPorts);
        if (!valid)
        {
            ShowError(reason);
            return;
        }

        ResultRoute = candidate;
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
