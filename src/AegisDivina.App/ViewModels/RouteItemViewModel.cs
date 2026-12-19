using System.Windows.Media;
using AegisDivina.Core.Models;
using AegisDivina.Core.Network;

namespace AegisDivina.App.ViewModels;

public sealed class RouteItemViewModel : ViewModelBase
{
    private static readonly Brush DirectBrush = FreezeBrush(Color.FromRgb(0x10, 0xB9, 0x81));
    private static readonly Brush OnlineBrush = FreezeBrush(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly Brush OfflineBrush = FreezeBrush(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly Brush UnknownBrush = FreezeBrush(Color.FromRgb(0x64, 0x74, 0x8B));

    private bool _isDefault;
    private string _statusText;
    private Brush _statusBrush;

    public RouteItemViewModel(RouteNode model, bool isDefault)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _isDefault = isDefault;
        _statusText = model.IsBuiltInDirect ? "直连" : "未检测";
        _statusBrush = model.IsBuiltInDirect ? DirectBrush : UnknownBrush;
    }

    public RouteNode Model { get; }
    public string Id => Model.Id;
    public string Name => Model.Name;
    public bool IsBuiltInDirect => Model.IsBuiltInDirect;
    public bool CanEditOrDelete => !Model.IsBuiltInDirect;
    public long Revision { get; private set; }

    public string EndpointSummary => Model.IsBuiltInDirect
        ? "直连 · 清除代理环境变量并加 --no-proxy-server"
        : (Model.ToEnvProxyUri() ?? string.Empty);

    public string ZoneEndpointHint
    {
        get
        {
            if (Model.IsBuiltInDirect)
                return string.Empty;

            if (Model.Port > 0 && Model.Name.Contains(Model.Port.ToString(), StringComparison.OrdinalIgnoreCase))
                return string.Empty;

            return Model.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                ? $"{Model.Host}:{Model.Port}"
                : $"{Model.Host}:{Model.Port} ({Model.Scheme})";
        }
    }

    public bool HasZoneEndpointHint => !string.IsNullOrEmpty(ZoneEndpointHint);

    public bool IsDefault
    {
        get => _isDefault;
        set => SetField(ref _isDefault, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    public Brush StatusBrush
    {
        get => _statusBrush;
        private set => SetField(ref _statusBrush, value);
    }

    public void BumpRevision()
    {
        Revision++;
    }

    public void ResetProbeStatus()
    {
        if (Model.IsBuiltInDirect)
        {
            StatusText = "直连";
            StatusBrush = DirectBrush;
            return;
        }

        StatusText = "未检测";
        StatusBrush = UnknownBrush;
    }

    public void RefreshFromModel()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(EndpointSummary));
        OnPropertyChanged(nameof(ZoneEndpointHint));
        OnPropertyChanged(nameof(HasZoneEndpointHint));
        ResetProbeStatus();
    }

    public void SetProbeResult(PortProbeResult result)
    {
        if (Model.IsBuiltInDirect)
        {
            StatusText = "直连";
            StatusBrush = DirectBrush;
            return;
        }

        if (result.Reachable)
        {
            StatusText = $"在线 {result.ElapsedMs}ms";
            StatusBrush = OnlineBrush;
        }
        else
        {
            StatusText = "不可达";
            StatusBrush = OfflineBrush;
        }
    }

    private static Brush FreezeBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
