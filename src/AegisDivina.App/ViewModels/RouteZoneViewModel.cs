using System.Collections.ObjectModel;
using System.Collections.Specialized;

namespace AegisDivina.App.ViewModels;

public sealed class RouteZoneViewModel : ViewModelBase
{
    private bool _isDragOver;

    public RouteZoneViewModel(RouteItemViewModel route)
    {
        Route = route ?? throw new ArgumentNullException(nameof(route));
        Apps.CollectionChanged += OnAppsCollectionChanged;
    }

    public RouteItemViewModel Route { get; }
    public string RouteId => Route.Id;
    public string Name => Route.Name;
    public bool IsBuiltInDirect => Route.IsBuiltInDirect;
    public ObservableCollection<AppItemViewModel> Apps { get; } = new();

    public bool IsDragOver
    {
        get => _isDragOver;
        set => SetField(ref _isDragOver, value);
    }

    public bool IsEmpty => Apps.Count == 0;
    public int AppCount => Apps.Count;

    private void OnAppsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(AppCount));
    }
}
