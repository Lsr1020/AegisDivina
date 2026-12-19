using System.Windows.Media;
using AegisDivina.Core.Models;

namespace AegisDivina.App.ViewModels;

public sealed class AppItemViewModel : ViewModelBase
{
    private readonly Action<AppItemViewModel>? _onRouteChanged;
    private string _selectedRouteId;
    private int _runningCount;
    private ImageSource? _icon;
    private bool _pathUpgradedBadge;
    private bool _isRouteMissing;
    private bool _isDropTarget;
    private bool _suppressRouteCallback;

    public AppItemViewModel(AppEntry model, ImageSource? icon, Action<AppItemViewModel>? onRouteChanged = null)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        _icon = icon;
        _onRouteChanged = onRouteChanged;
        _selectedRouteId = model.DefaultRouteId;
    }

    public AppEntry Model { get; }
    public string Id => Model.Id;
    public string Name => Model.Name;
    public string ResolvedPath => Model.ResolvedPath;

    public string KindLabel => Model.Kind switch
    {
        AppEntryKind.Executable => "EXE",
        AppEntryKind.Shortcut => "LNK",
        AppEntryKind.Script => "BAT",
        _ => "APP"
    };

    public bool IsChromiumLike => Model.IsChromiumLike;
    public bool HasCompanionScript => !string.IsNullOrWhiteSpace(Model.CompanionScriptPath);
    public string CompanionTooltip => HasCompanionScript
        ? $"伴随脚本：{Model.CompanionScriptPath}（延迟 {Model.CompanionDelayMs} ms）"
        : string.Empty;

    public bool HasTargetExecutable => Model.Kind == AppEntryKind.Script && !string.IsNullOrWhiteSpace(Model.TargetExecutablePath);
    public string TargetExecutableTooltip => HasTargetExecutable
        ? $"关联真实主程序：{Model.TargetExecutablePath}"
        : string.Empty;

    public string SelectedRouteId
    {
        get => _selectedRouteId;
        set
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            if (SetField(ref _selectedRouteId, value))
            {
                Model.DefaultRouteId = value;
                IsRouteMissing = false;
                if (!_suppressRouteCallback)
                    _onRouteChanged?.Invoke(this);
            }
        }
    }

    public bool IsRouteMissing
    {
        get => _isRouteMissing;
        private set => SetField(ref _isRouteMissing, value);
    }

    public int RunningCount
    {
        get => _runningCount;
        set
        {
            if (SetField(ref _runningCount, value))
            {
                OnPropertyChanged(nameof(IsRunning));
                OnPropertyChanged(nameof(RunningBadgeText));
                OnPropertyChanged(nameof(IconTileTooltip));
            }
        }
    }

    public bool IsRunning => RunningCount > 0;
    public string RunningBadgeText => RunningCount < 0
        ? "状态未知"
        : (RunningCount > 0 ? $"运行中 ({RunningCount})" : "未运行");

    public string IconTileTooltip => $"{Name}\n状态：{RunningBadgeText}\n双击启动 · 右键菜单 · 拖动可排序或跨区切换";

    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => SetField(ref _isDropTarget, value);
    }

    public ImageSource? Icon
    {
        get => _icon;
        set => SetField(ref _icon, value);
    }

    public bool PathUpgradedBadge
    {
        get => _pathUpgradedBadge;
        set => SetField(ref _pathUpgradedBadge, value);
    }

    public void UpdateRouteAvailability(IEnumerable<RouteItemViewModel> routes)
    {
        var exists = !string.IsNullOrWhiteSpace(Model.DefaultRouteId) &&
                     routes.Any(r => r.Id.Equals(Model.DefaultRouteId, StringComparison.OrdinalIgnoreCase));
        IsRouteMissing = !exists;
    }

    public void SyncRouteSelectionSilently(string routeId, IEnumerable<RouteItemViewModel>? routes = null)
    {
        _suppressRouteCallback = true;
        try
        {
            _selectedRouteId = routeId;
            Model.DefaultRouteId = routeId;
            OnPropertyChanged(nameof(SelectedRouteId));
            if (routes is not null)
                UpdateRouteAvailability(routes);
        }
        finally
        {
            _suppressRouteCallback = false;
        }
    }

    public void RefreshFromModel(ImageSource? icon = null, IEnumerable<RouteItemViewModel>? routes = null)
    {
        if (icon is not null)
            Icon = icon;

        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(IconTileTooltip));
        OnPropertyChanged(nameof(ResolvedPath));
        OnPropertyChanged(nameof(KindLabel));
        OnPropertyChanged(nameof(IsChromiumLike));
        OnPropertyChanged(nameof(HasCompanionScript));
        OnPropertyChanged(nameof(CompanionTooltip));
        OnPropertyChanged(nameof(HasTargetExecutable));
        OnPropertyChanged(nameof(TargetExecutableTooltip));
        SyncRouteSelectionSilently(Model.DefaultRouteId, routes);
    }
}
