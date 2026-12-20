using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using AegisDivina.App.Dialogs;
using AegisDivina.App.Helpers;
using AegisDivina.App.ViewModels;
using AegisDivina.Core.Config;
using AegisDivina.Core.Models;
using AegisDivina.Core.Network;
using AegisDivina.Core.Paths;
using AegisDivina.Core.Process;
using Microsoft.Win32;

namespace AegisDivina.App;

public partial class MainWindow : Window
{
    private const string InternalAppDragFormat = "AegisDivina.AppItemId";
    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    private readonly DivinaConfigStore _configStore;
    private readonly AppPathResolver _pathResolver;
    private readonly IProcessRuntime _runtime;
    private readonly ProcessTracker _tracker;
    private readonly ProcessCleaner _cleaner;
    private readonly AppLaunchService _launchService;
    private readonly SystemTrayManager? _trayManager;
    private readonly bool _smokeMode;

    private DivinaConfig _config;
    private bool _isRefreshingStatus;
    private bool _isBusy;
    private bool _suppressThemeEvent;

    private Point _dragStartPoint;
    private AppItemViewModel? _dragCandidate;

    public ObservableCollection<RouteItemViewModel> Routes { get; } = new();
    public ObservableCollection<AppItemViewModel> Apps { get; } = new();
    public ObservableCollection<RouteZoneViewModel> ProxyZones { get; } = new();
    public ObservableCollection<AppItemViewModel> MissingRouteApps { get; } = new();
    public RouteZoneViewModel DirectZone { get; private set; }

    public MainWindow(bool smokeMode = false)
    {
        _smokeMode = smokeMode;
        _configStore = new DivinaConfigStore();
        _pathResolver = new AppPathResolver();
        _runtime = new WindowsProcessRuntime();

        var appDataDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AegisDivina");
        _tracker = smokeMode
            ? new ProcessTracker()
            : new ProcessTracker(Path.Combine(appDataDir, "runtime-state.json"));

        _config = smokeMode ? DivinaConfig.CreateDefault() : _configStore.Load();
        _cleaner = new ProcessCleaner(_runtime, _tracker, _config.ExtraProtectedExecutables);
        _launchService = new AppLaunchService(_pathResolver, _runtime, _tracker);
        DirectZone = new RouteZoneViewModel(new RouteItemViewModel(RouteNode.CreateDirect(), false));

        InitializeComponent();
        DataContext = this;
        RoutesItemsControl.ItemsSource = Routes;
        ProxyZonesItemsControl.ItemsSource = ProxyZones;
        MissingRouteItemsControl.ItemsSource = MissingRouteApps;
        DirectZoneBorder.DataContext = DirectZone;

        if (!smokeMode)
        {
            var appliedTheme = ThemeManager.Apply(_config.Theme);
            _config.Theme = appliedTheme;
            SyncThemeComboSelection(appliedTheme);
            SourceInitialized += (_, _) => ThemeManager.ApplyWindowTitleBar(this, _config.Theme);

            _trayManager = new SystemTrayManager(
                onShow: () => Dispatcher.Invoke(RestoreFromExternalActivation),
                onAllKills: () => Dispatcher.Invoke(RunAllKillsFromTray),
                onExit: () => Dispatcher.Invoke(ExitApplicationFromTray));
        }
        else
        {
            SyncThemeComboSelection(_config.Theme);
        }

        ReloadViewModelsFromConfig();
        AppendLog($"Aegis Divina 已就绪。配置文件：{_configStore.FilePath}");

        if (!smokeMode)
        {
            Loaded += async (_, _) =>
            {
                await Task.WhenAll(ProbeAllRoutesAsync(), RefreshRunningStatusAsync());
            };
        }
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (!_smokeMode && WindowState == WindowState.Minimized)
        {
            ShowInTaskbar = false;
            Hide();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _trayManager?.Dispose();
        base.OnClosed(e);
    }

    public void RestoreFromExternalActivation()
    {
        Show();
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            ShowWindow(hwnd, SwRestore);
            SetForegroundWindow(hwnd);
        }

        var prevTopmost = Topmost;
        Topmost = true;
        Activate();
        Topmost = prevTopmost;
        Focus();
    }

    private async void RunAllKillsFromTray()
    {
        RestoreFromExternalActivation();
        await ExecuteAllKillsAsync();
    }

    private void ExitApplicationFromTray()
    {
        _trayManager?.Dispose();
        Application.Current.Shutdown();
    }

    private void SyncThemeComboSelection(string themeName)
    {
        _suppressThemeEvent = true;
        try
        {
            var normalized = ThemeManager.NormalizeTheme(themeName);
            foreach (var item in ThemeCombo.Items.OfType<ComboBoxItem>())
            {
                if (string.Equals(item.Tag?.ToString(), normalized, StringComparison.OrdinalIgnoreCase))
                {
                    ThemeCombo.SelectedItem = item;
                    break;
                }
            }
        }
        finally
        {
            _suppressThemeEvent = false;
        }
    }

    private void OnThemeSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressThemeEvent)
            return;

        if (ThemeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
        {
            var applied = ThemeManager.Apply(tag);
            _config.Theme = applied;
            SaveConfig();
            AppendLog($"已切换界面主题：{item.Content}");
        }
    }

    private void ReloadViewModelsFromConfig()
    {
        Routes.Clear();
        foreach (var route in _config.Routes)
        {
            var isDefault = route.Id.Equals(_config.DefaultRouteId, StringComparison.OrdinalIgnoreCase);
            Routes.Add(new RouteItemViewModel(route, isDefault));
        }

        Apps.Clear();
        var updatedScriptTarget = false;
        foreach (var app in _config.Apps)
        {
            if (!_smokeMode &&
                app.Kind == AppEntryKind.Script &&
                string.IsNullOrWhiteSpace(app.TargetExecutablePath) &&
                File.Exists(app.ResolvedPath))
            {
                var detected = ScriptTargetDetector.TryDetectRealExecutable(
                    app.ResolvedPath,
                    extraProtectedExecutables: _config.ExtraProtectedExecutables);
                if (!string.IsNullOrWhiteSpace(detected))
                {
                    app.TargetExecutablePath = detected;
                    updatedScriptTarget = true;
                }
            }

            var icon = ExtractEntryIcon(app);
            var vm = new AppItemViewModel(app, icon, _ => SaveConfig());
            vm.UpdateRouteAvailability(Routes);
            Apps.Add(vm);
        }

        if (updatedScriptTarget)
            SaveConfig();

        RebuildZones();
    }

    public void RebuildZones()
    {
        ProxyZones.Clear();
        var zonesByRoute = new Dictionary<string, RouteZoneViewModel>(StringComparer.OrdinalIgnoreCase);

        var directRoute = Routes.FirstOrDefault(r => r.IsBuiltInDirect)
                          ?? new RouteItemViewModel(RouteNode.CreateDirect(), false);
        DirectZone = new RouteZoneViewModel(directRoute);
        DirectZoneBorder.DataContext = DirectZone;
        zonesByRoute[directRoute.Id] = DirectZone;

        foreach (var route in Routes.Where(r => !r.IsBuiltInDirect))
        {
            var zone = new RouteZoneViewModel(route);
            ProxyZones.Add(zone);
            zonesByRoute[route.Id] = zone;
        }

        MissingRouteApps.Clear();
        foreach (var app in Apps)
        {
            app.UpdateRouteAvailability(Routes);
            if (!app.IsRouteMissing && zonesByRoute.TryGetValue(app.SelectedRouteId, out var targetZone))
            {
                targetZone.Apps.Add(app);
            }
            else
            {
                MissingRouteApps.Add(app);
            }
        }

        MissingRoutePanel.Visibility = MissingRouteApps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static ImageSource? ExtractEntryIcon(AppEntry app)
    {
        var path = app.Kind == AppEntryKind.Script &&
                   !string.IsNullOrWhiteSpace(app.TargetExecutablePath) &&
                   File.Exists(app.TargetExecutablePath)
            ? app.TargetExecutablePath
            : (File.Exists(app.ResolvedPath) ? app.ResolvedPath : app.ShortcutPath);
        return NativeIconExtractor.ExtractIcon(path);
    }

    private void SaveConfig()
    {
        if (_smokeMode) return;

        _config.Routes = Routes.Select(r => r.Model).ToList();
        _config.Apps = Apps.Select(a => a.Model).ToList();
        _configStore.Save(_config);
    }

    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (string.IsNullOrEmpty(LogTextBox.Text))
            LogTextBox.Text = line;
        else
            LogTextBox.AppendText(Environment.NewLine + line);

        LogTextBox.ScrollToEnd();
    }

    private async void OnProbeAllClick(object sender, RoutedEventArgs e)
        => await ProbeAllRoutesAsync();

    private async void OnRefreshStatusClick(object sender, RoutedEventArgs e)
        => await RefreshRunningStatusAsync();

    private async Task ProbeAllRoutesAsync()
    {
        var snapshot = Routes
            .Where(r => !r.IsBuiltInDirect)
            .Select(vm => (Vm: vm, Rev: vm.Revision, Frozen: vm.Model.Clone()))
            .ToList();

        await Task.WhenAll(snapshot.Select(async item =>
        {
            var res = await ProxyPortProber.ProbeAsync(item.Frozen, extraProtectedPorts: _config.ExtraProtectedPorts);
            Dispatcher.Invoke(() =>
            {
                if (item.Vm.Revision == item.Rev)
                    item.Vm.SetProbeResult(res);
            });
        }));
    }

    private async Task RefreshRunningStatusAsync()
    {
        if (_isRefreshingStatus)
            return;

        _isRefreshingStatus = true;
        try
        {
            var models = Apps.Select(a => a.Model).ToList();
            if (models.Count == 0)
                return;

            var previews = await Task.Run(() => _cleaner.PreviewKillByApp(models));
            var queryFailed = false;
            foreach (var vm in Apps)
            {
                if (previews.TryGetValue(vm.Id, out var preview))
                {
                    if (preview.QueryStatus != ProcessQueryStatus.Complete)
                    {
                        vm.RunningCount = -1;
                        queryFailed = true;
                    }
                    else
                    {
                        vm.RunningCount = preview.Targets.Count;
                    }
                }
                else
                {
                    vm.RunningCount = 0;
                }
            }

            if (queryFailed)
                AppendLog("[警告] 刷新运行状态时进程枚举未完整成功，状态已标为未知。");
        }
        finally
        {
            _isRefreshingStatus = false;
        }
    }

    private void OnAddRouteClick(object sender, RoutedEventArgs e)
    {
        var dlg = new RouteEditDialog(extraProtectedPorts: _config.ExtraProtectedPorts) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.ResultRoute is null)
            return;

        var route = dlg.ResultRoute;
        _config.Routes.Add(route);
        var vm = new RouteItemViewModel(route, isDefault: false);
        Routes.Add(vm);
        RebuildZones();
        SaveConfig();
        AppendLog($"已添加代理端口：{route.Name} ({route.ToEnvProxyUri()})");
        _ = ProbeSingleRouteAsync(vm);
    }

    private async void OnProbeRouteClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: RouteItemViewModel vm })
            await ProbeSingleRouteAsync(vm);
    }

    private async Task ProbeSingleRouteAsync(RouteItemViewModel vm)
    {
        var rev = vm.Revision;
        var frozen = vm.Model.Clone();
        var res = await ProxyPortProber.ProbeAsync(frozen, extraProtectedPorts: _config.ExtraProtectedPorts);
        if (vm.Revision == rev)
        {
            vm.SetProbeResult(res);
            AppendLog(res.Message);
        }
    }

    private void OnSetDefaultRouteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RouteItemViewModel vm })
            return;

        _config.DefaultRouteId = vm.Id;
        foreach (var item in Routes)
        {
            item.IsDefault = item.Id.Equals(vm.Id, StringComparison.OrdinalIgnoreCase);
        }
        SaveConfig();
        AppendLog($"已将默认线路设为：{vm.Name}");
    }

    private void OnEditRouteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RouteItemViewModel vm } || !vm.CanEditOrDelete)
            return;

        var dlg = new RouteEditDialog(vm.Model, _config.ExtraProtectedPorts) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.ResultRoute is null)
            return;

        vm.Model.Name = dlg.ResultRoute.Name;
        vm.Model.Scheme = dlg.ResultRoute.Scheme;
        vm.Model.Host = dlg.ResultRoute.Host;
        vm.Model.Port = dlg.ResultRoute.Port;
        vm.BumpRevision();
        vm.RefreshFromModel();
        SaveConfig();
        AppendLog($"已更新线路：{vm.Name} ({vm.EndpointSummary})，旧探针状态已清空。");
        _ = ProbeSingleRouteAsync(vm);
    }

    private void OnDeleteRouteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RouteItemViewModel vm } || !vm.CanEditOrDelete)
            return;

        var affectedNames = Apps
            .Where(a => a.SelectedRouteId.Equals(vm.Id, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Name)
            .ToList();

        var confirmMsg = affectedNames.Count > 0
            ? $"确认删除代理线路「{vm.Name}」？\n\n以下 {affectedNames.Count} 个应用当前绑定了该线路：\n- {string.Join("\n- ", affectedNames)}\n\n删除后这些图标将移至顶部提示区（不会自动切为直连），可拖入其他分区重新绑定。"
            : $"确认删除代理线路「{vm.Name}」？";

        if (MessageBox.Show(this, confirmMsg, "删除代理线路", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        if (_config.DefaultRouteId.Equals(vm.Id, StringComparison.OrdinalIgnoreCase))
        {
            _config.DefaultRouteId = Routes
                .FirstOrDefault(r => !r.Id.Equals(vm.Id, StringComparison.OrdinalIgnoreCase) && !r.IsBuiltInDirect)?.Id
                ?? string.Empty;
            foreach (var r in Routes)
                r.IsDefault = r.Id.Equals(_config.DefaultRouteId, StringComparison.OrdinalIgnoreCase);
        }

        Routes.Remove(vm);
        RebuildZones();
        SaveConfig();
        AppendLog($"已删除线路：{vm.Name}" + (affectedNames.Count > 0 ? $"；{affectedNames.Count} 个关联应用待重选分区" : string.Empty));
    }

    private void ClearAllDropHighlights()
    {
        DirectZone.IsDragOver = false;
        foreach (var zone in ProxyZones)
            zone.IsDragOver = false;
        foreach (var app in Apps)
            app.IsDropTarget = false;
    }

    private void OnZoneDragEnterOver(object sender, DragEventArgs e)
    {
        if (e.Handled || sender is not Border { Tag: RouteZoneViewModel targetZone })
            return;

        if (e.Data.GetDataPresent(InternalAppDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            ClearAllDropHighlights();
            targetZone.IsDragOver = true;
            e.Handled = true;
        }
        else if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            ClearAllDropHighlights();
            targetZone.IsDragOver = true;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void OnZoneDragLeave(object sender, DragEventArgs e)
    {
        if (sender is not Border { Tag: RouteZoneViewModel targetZone } border)
            return;

        var pos = e.GetPosition(border);
        if (pos.X < 0 || pos.Y < 0 || pos.X > border.ActualWidth || pos.Y > border.ActualHeight)
        {
            targetZone.IsDragOver = false;
        }
    }

    private void OnZoneDrop(object sender, DragEventArgs e)
    {
        if (e.Handled)
            return;

        ClearAllDropHighlights();
        if (sender is not Border { Tag: RouteZoneViewModel targetZone })
            return;

        if (e.Data.GetDataPresent(InternalAppDragFormat) &&
            e.Data.GetData(InternalAppDragFormat) is string appId)
        {
            var appVm = Apps.FirstOrDefault(a => a.Id.Equals(appId, StringComparison.OrdinalIgnoreCase));
            if (appVm is not null)
                MoveAppToZone(appVm, targetZone.RouteId);
            e.Handled = true;
            return;
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Length > 0)
        {
            ImportPaths(files, targetZone.RouteId);
            e.Handled = true;
        }
    }

    private void OnAppTileDragEnterOver(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AppItemViewModel targetVm })
            return;

        // Let OS file drops bubble straight to the enclosing zone border.
        if (!e.Data.GetDataPresent(InternalAppDragFormat))
            return;

        if (e.Data.GetData(InternalAppDragFormat) is string appId &&
            !appId.Equals(targetVm.Id, StringComparison.OrdinalIgnoreCase))
        {
            e.Effects = DragDropEffects.Move;
            ClearAllDropHighlights();
            targetVm.IsDropTarget = true;
            e.Handled = true;
        }
    }

    private void OnAppTileDragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AppItemViewModel targetVm })
            targetVm.IsDropTarget = false;
    }

    private void OnAppTileDrop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AppItemViewModel targetVm })
            return;

        if (!e.Data.GetDataPresent(InternalAppDragFormat))
            return;

        ClearAllDropHighlights();
        e.Handled = true;

        if (e.Data.GetData(InternalAppDragFormat) is not string appId)
            return;

        var draggedVm = Apps.FirstOrDefault(a => a.Id.Equals(appId, StringComparison.OrdinalIgnoreCase));
        if (draggedVm is null || ReferenceEquals(draggedVm, targetVm))
            return;

        ReorderOrMoveAppBeforeTarget(draggedVm, targetVm);
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        if (e.Handled)
            return;

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
            e.Effects = DragDropEffects.Copy;
        else
            e.Effects = DragDropEffects.None;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        ClearAllDropHighlights();
        if (e.Handled || !e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        var fallbackRouteId = Routes.FirstOrDefault(r => r.Id.Equals(_config.DefaultRouteId, StringComparison.OrdinalIgnoreCase))?.Id
                              ?? Routes.FirstOrDefault(r => !r.IsBuiltInDirect)?.Id
                              ?? RouteNode.DirectRouteId;

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            ImportPaths(files, fallbackRouteId);
            e.Handled = true;
        }
    }

    private async void OnAppTileMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AppItemViewModel vm })
            return;

        if (e.ClickCount == 2)
        {
            _dragCandidate = null;
            e.Handled = true;
            await LaunchAppByViewModelAsync(vm);
            return;
        }

        if (e.ClickCount == 1)
        {
            _dragStartPoint = e.GetPosition(this);
            _dragCandidate = vm;
        }
    }

    private void OnAppTileMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var vm = _dragCandidate;
        _dragCandidate = null;

        if (sender is DependencyObject dragSource)
        {
            try
            {
                DragDrop.DoDragDrop(dragSource, new DataObject(InternalAppDragFormat, vm.Id), DragDropEffects.Move);
            }
            finally
            {
                ClearAllDropHighlights();
            }
        }
    }

    private void OnAppTileMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
    }

    private void ReorderOrMoveAppBeforeTarget(AppItemViewModel draggedVm, AppItemViewModel targetVm)
    {
        var routeChanged = !draggedVm.SelectedRouteId.Equals(targetVm.SelectedRouteId, StringComparison.OrdinalIgnoreCase)
                           || draggedVm.IsRouteMissing;

        if (routeChanged)
            draggedVm.SyncRouteSelectionSilently(targetVm.SelectedRouteId, Routes);

        var oldIdx = Apps.IndexOf(draggedVm);
        var targetIdx = Apps.IndexOf(targetVm);
        if (oldIdx >= 0 && targetIdx >= 0 && oldIdx != targetIdx)
            Apps.Move(oldIdx, targetIdx);

        RebuildZones();
        SaveConfig();

        if (routeChanged)
        {
            var targetRouteName = Routes.FirstOrDefault(r => r.Id.Equals(targetVm.SelectedRouteId, StringComparison.OrdinalIgnoreCase))?.Name
                                  ?? targetVm.SelectedRouteId;
            var runningHint = draggedVm.IsRunning ? "（当前正在运行，下次重启或 Kill 残留后生效）" : string.Empty;
            AppendLog($"已切换连接方式：{draggedVm.Name} → {targetRouteName}{runningHint}");
        }
        else
        {
            AppendLog($"已调整图标顺序：{draggedVm.Name}");
        }
    }

    private void MoveAppToZone(AppItemViewModel vm, string targetRouteId)
    {
        var routeChanged = !vm.SelectedRouteId.Equals(targetRouteId, StringComparison.OrdinalIgnoreCase) || vm.IsRouteMissing;
        if (!routeChanged)
        {
            var oldIdx = Apps.IndexOf(vm);
            if (oldIdx >= 0 && oldIdx < Apps.Count - 1)
            {
                Apps.Move(oldIdx, Apps.Count - 1);
                RebuildZones();
                SaveConfig();
                AppendLog($"已调整图标顺序：{vm.Name}");
            }
            return;
        }

        var targetRoute = Routes.FirstOrDefault(r => r.Id.Equals(targetRouteId, StringComparison.OrdinalIgnoreCase));
        if (targetRoute is null)
            return;

        vm.SyncRouteSelectionSilently(targetRouteId, Routes);
        RebuildZones();
        SaveConfig();

        var runningHint = vm.IsRunning ? "（当前正在运行，下次重启或 Kill 残留后生效）" : string.Empty;
        AppendLog($"已切换连接方式：{vm.Name} → {targetRoute.Name}{runningHint}");
    }

    private void OnAddFilesToZoneClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RouteZoneViewModel targetZone })
            return;

        var dlg = new OpenFileDialog
        {
            Title = $"添加应用到：{targetZone.Name}",
            Filter = "支持的文件 (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|全部文件 (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) == true)
            ImportPaths(dlg.FileNames, targetZone.RouteId);
    }

    private void ImportPaths(IEnumerable<string> paths, string targetRouteId)
    {
        var targetRoute = Routes.FirstOrDefault(r => r.Id.Equals(targetRouteId, StringComparison.OrdinalIgnoreCase));
        var effectiveRouteId = targetRoute?.Id ?? RouteNode.DirectRouteId;
        var zoneName = targetRoute?.Name ?? effectiveRouteId;

        var added = 0;
        var errors = new List<string>();

        foreach (var path in paths)
        {
            var res = _pathResolver.ImportDroppedFile(path, effectiveRouteId, _config.ExtraProtectedExecutables);
            if (!res.Success || res.Entry is null)
            {
                errors.Add($"{Path.GetFileName(path)}: {res.ErrorMessage}");
                AppendLog($"[拒绝导入] {path} -> {res.ErrorMessage}");
                continue;
            }

            var duplicate = Apps.Any(a =>
                a.Model.DefaultRouteId.Equals(effectiveRouteId, StringComparison.OrdinalIgnoreCase) &&
                a.Model.ResolvedPath.Equals(res.Entry.ResolvedPath, StringComparison.OrdinalIgnoreCase) &&
                a.Model.BaseArguments.Equals(res.Entry.BaseArguments, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
            {
                AppendLog($"[已存在] 「{zoneName}」内已存在：{res.Entry.Name}");
                continue;
            }

            var icon = ExtractEntryIcon(res.Entry);
            var vm = new AppItemViewModel(res.Entry, icon, _ => SaveConfig());
            vm.UpdateRouteAvailability(Routes);
            Apps.Add(vm);
            added++;

            var targetNote = string.IsNullOrWhiteSpace(res.Entry.TargetExecutablePath)
                ? string.Empty
                : $"（已识别主程序：{res.Entry.TargetExecutablePath}）";
            AppendLog($"已导入到「{zoneName}」：{res.Entry.Name}{targetNote}");
        }

        if (added > 0)
        {
            RebuildZones();
            SaveConfig();
            _ = RefreshRunningStatusAsync();
        }

        if (errors.Count > 0)
        {
            MessageBox.Show(this, string.Join(Environment.NewLine, errors), "部分文件未能导入",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task LaunchAppByViewModelAsync(AppItemViewModel vm)
    {
        var routeVm = Routes.FirstOrDefault(r => r.Id.Equals(vm.SelectedRouteId, StringComparison.OrdinalIgnoreCase));
        if (routeVm is null)
        {
            vm.UpdateRouteAvailability(Routes);
            const string msg = "当前应用所选线路不存在或已失效，已阻止启动（绝不悄悄切为直连），请先将其拖入有效分区。";
            AppendLog($"[中止] {vm.Name}: {msg}");
            MessageBox.Show(this, msg, "线路已失效", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var capturedRev = routeVm.Revision;
        var capturedRouteId = routeVm.Id;
        await LaunchAppAsync(
            vm,
            routeVm.Model,
            allowIfRunning: false,
            isRouteStillCurrent: () =>
            {
                var cur = Routes.FirstOrDefault(r => r.Id.Equals(capturedRouteId, StringComparison.OrdinalIgnoreCase));
                return cur is not null && cur.Revision == capturedRev;
            });
    }

    private async Task LaunchAppAsync(
        AppItemViewModel vm,
        RouteNode route,
        bool allowIfRunning,
        Func<bool>? isRouteStillCurrent)
    {
        if (_isBusy) return;
        _isBusy = true;
        try
        {
            var capturedRev = Routes.FirstOrDefault(r => r.Id.Equals(route.Id, StringComparison.OrdinalIgnoreCase))?.Revision;

            var res = await _launchService.LaunchAsync(
                vm.Model,
                route,
                allowIfAlreadyRunning: allowIfRunning,
                probeTimeoutMs: 800,
                extraProtectedPorts: _config.ExtraProtectedPorts,
                extraProtectedExecutables: _config.ExtraProtectedExecutables,
                isRouteStillCurrent: isRouteStillCurrent);

            if (res.PathWasUpgraded && res.Resolution is { } resolution)
            {
                ApplyPathUpgrade(vm, resolution);
            }

            switch (res.Status)
            {
                case LaunchStatus.Started:
                    AppendLog(res.Message);
                    if (!string.IsNullOrWhiteSpace(res.Warning))
                        AppendLog($"[提示] {res.Warning}");
                    await RefreshRunningStatusAsync();
                    break;

                case LaunchStatus.PartiallyStarted:
                    AppendLog($"[部分成功] {res.Message}");
                    if (!string.IsNullOrWhiteSpace(res.Warning))
                        AppendLog($"[提示] {res.Warning}");
                    await RefreshRunningStatusAsync();
                    if (!res.CompanionStarted || !string.IsNullOrWhiteSpace(res.Warning))
                    {
                        MessageBox.Show(
                            this,
                            res.Message + (string.IsNullOrWhiteSpace(res.Warning) ? string.Empty : $"\n\n{res.Warning}"),
                            "启动部分完成",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    break;

                case LaunchStatus.PortUnreachable:
                    var routeVm = Routes.FirstOrDefault(r => r.Id.Equals(route.Id, StringComparison.OrdinalIgnoreCase));
                    if (routeVm is not null && capturedRev == routeVm.Revision)
                        routeVm.SetProbeResult(new PortProbeResult(false, 0, res.Message));
                    AppendLog($"[中止] {res.Message}");
                    MessageBox.Show(this, res.Message, "代理端口不可达", MessageBoxButton.OK, MessageBoxImage.Warning);
                    break;

                case LaunchStatus.PathNeedsConfirmation:
                    AppendLog($"[待确认路径] {res.Message}");
                    if (MessageBox.Show(this, $"{res.Message}\n\n是否打开编辑窗口核对并手动确认更新？", "需要人工确认路径",
                            MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        OpenEditDialogForApp(vm, res.Resolution?.SuggestedPath);
                    }
                    break;

                case LaunchStatus.AlreadyRunningWarning:
                    AppendLog($"[运行中提醒] {res.Message}");
                    var dlg = new AlreadyRunningDialog(vm.Name, res.ExistingPids ?? Array.Empty<int>()) { Owner = this };
                    if (dlg.ShowDialog() == true)
                    {
                        if (dlg.ChosenAction == AlreadyRunningAction.KillThenLaunch)
                        {
                            _isBusy = false;
                            var killed = await KillSingleAppAsync(vm, skipConfirm: true);
                            if (!killed)
                                return;

                            var postCheck = await Task.Run(() => _cleaner.PreviewKillForApp(vm.Model));
                            if (postCheck.QueryStatus != ProcessQueryStatus.Complete ||
                                postCheck.Targets.Count > 0 ||
                                postCheck.Skipped.Count > 0)
                            {
                                var blockMsg = "清理后核验发现仍有残留、受保护进程或枚举失败，已中止自动重启，请人工检查后重试。";
                                AppendLog($"[中止] {blockMsg}");
                                MessageBox.Show(this, blockMsg, "残留未完全清理", MessageBoxButton.OK, MessageBoxImage.Warning);
                                return;
                            }

                            await LaunchAppAsync(vm, route, allowIfRunning: false, isRouteStillCurrent: isRouteStillCurrent);
                            return;
                        }
                        if (dlg.ChosenAction == AlreadyRunningAction.LaunchAnyway)
                        {
                            _isBusy = false;
                            await LaunchAppAsync(vm, route, allowIfRunning: true, isRouteStillCurrent: isRouteStillCurrent);
                            return;
                        }
                    }
                    break;

                case LaunchStatus.RouteInvalid:
                case LaunchStatus.RouteChangedMidFlight:
                case LaunchStatus.InvalidArguments:
                case LaunchStatus.ProcessQueryFailed:
                case LaunchStatus.BlockedByGuard:
                case LaunchStatus.PathNotFound:
                case LaunchStatus.Failed:
                    AppendLog($"[启动失败] {res.Message}");
                    MessageBox.Show(this, res.Message, "无法启动应用", MessageBoxButton.OK, MessageBoxImage.Error);
                    break;
            }
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void ApplyPathUpgrade(AppItemViewModel vm, PathResolutionResult resolution)
    {
        vm.Model.ResolvedPath = resolution.ResolvedPath;
        if (resolution.UpdatedKind is { } kind)
            vm.Model.Kind = kind;
        if (resolution.UpdatedBaseArguments is not null)
            vm.Model.BaseArguments = resolution.UpdatedBaseArguments;
        if (!string.IsNullOrWhiteSpace(resolution.UpdatedWorkingDirectory))
            vm.Model.WorkingDirectory = resolution.UpdatedWorkingDirectory;
        if (resolution.UpdatedIsChromiumLike is { } isChrom)
            vm.Model.IsChromiumLike = isChrom;
        if (resolution.UpdatedTargetExecutablePath is not null)
            vm.Model.TargetExecutablePath = resolution.UpdatedTargetExecutablePath;

        vm.PathUpgradedBadge = true;
        var newIcon = ExtractEntryIcon(vm.Model);
        vm.RefreshFromModel(newIcon, Routes);
        SaveConfig();
        AppendLog($"[路径同步] {vm.Name}: {resolution.Note}");
    }

    private async void OnContextLaunchAppClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is AppItemViewModel vm)
            await LaunchAppByViewModelAsync(vm);
    }

    private async void OnContextKillAppClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is AppItemViewModel vm)
            await KillSingleAppAsync(vm, skipConfirm: false);
    }

    private async Task<bool> KillSingleAppAsync(AppItemViewModel vm, bool skipConfirm)
    {
        if (_isBusy) return false;
        _isBusy = true;
        try
        {
            var preview = await Task.Run(() => _cleaner.PreviewKillForApp(vm.Model));
            if (preview.QueryStatus != ProcessQueryStatus.Complete)
            {
                var err = preview.QueryError ?? "进程枚举未完整成功，已安全中止清理。";
                AppendLog($"[Kill 残留失败] {err}");
                MessageBox.Show(this, err, "进程枚举失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }

            if (preview.Targets.Count == 0)
            {
                if (preview.Skipped.Count > 0)
                {
                    AppendLog($"[Kill 残留] {vm.Name}: 无可终止目标（已安全跳过 {preview.Skipped.Count} 项受保护或不可核验分支）。");
                    return false;
                }

                AppendLog($"[Kill 残留] 未发现 {vm.Name} 的可清理运行进程。");
                await RefreshRunningStatusAsync();
                return true;
            }

            if (!skipConfirm)
            {
                var dlg = new KillConfirmDialog(
                    $"确认清理残留进程：{vm.Name}",
                    "将按从子到父顺序逐个核验并终止以下进程（含受保护分支的进程已自动排除）：",
                    preview) { Owner = this };
                if (dlg.ShowDialog() != true)
                    return false;
            }

            var report = await _cleaner.ExecuteKillAsync(preview);
            AppendLog($"[Kill 残留] {vm.Name}: 请求 {report.RequestedCount}，优雅关闭 {report.GracefulClosedCount}，结束 {report.ForceKilledCount}，跳过 {report.SkippedCount}，失败 {report.FailedCount}");
            foreach (var msg in report.Messages)
                AppendLog($"  - {msg}");

            await RefreshRunningStatusAsync();
            return report.FailedCount == 0 && report.SkippedCount == 0;
        }
        finally
        {
            _isBusy = false;
        }
    }

    private async void OnAllKillsClick(object sender, RoutedEventArgs e)
        => await ExecuteAllKillsAsync();

    private async Task ExecuteAllKillsAsync()
    {
        if (_isBusy) return;
        _isBusy = true;
        try
        {
            var entries = Apps.Select(a => a.Model).ToList();
            if (entries.Count == 0)
            {
                AppendLog("[All Kills] 当前没有已纳管应用。");
                return;
            }

            var preview = await Task.Run(() => _cleaner.PreviewKillAll(entries));
            if (preview.QueryStatus != ProcessQueryStatus.Complete)
            {
                var err = preview.QueryError ?? "进程枚举未完整成功，已安全阻止 All Kills。";
                AppendLog($"[All Kills 失败] {err}");
                MessageBox.Show(this, err, "进程枚举失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            if (preview.Targets.Count == 0)
            {
                AppendLog(preview.Skipped.Count > 0
                    ? $"[All Kills] 未发现可安全终止的进程（已保护排除 {preview.Skipped.Count} 项）。"
                    : "[All Kills] 未发现任何可清理的已托管应用残留进程。");
                await RefreshRunningStatusAsync();
                return;
            }

            var dlg = new KillConfirmDialog(
                "确认执行 All Kills（全部已托管应用）",
                "即将按叶到根逐个核验并终止以下进程，请核对清单：",
                preview) { Owner = this };
            if (dlg.ShowDialog() != true)
                return;

            var report = await _cleaner.ExecuteKillAsync(preview);
            AppendLog($"[All Kills] 请求 {report.RequestedCount}，优雅关闭 {report.GracefulClosedCount}，结束 {report.ForceKilledCount}，跳过 {report.SkippedCount}，失败 {report.FailedCount}");
            foreach (var msg in report.Messages)
                AppendLog($"  - {msg}");

            await RefreshRunningStatusAsync();
        }
        finally
        {
            _isBusy = false;
        }
    }

    private void OnContextEditAppClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is AppItemViewModel vm)
            OpenEditDialogForApp(vm);
    }

    private List<string> CollectOtherProfileDirs(string excludeAppId)
    {
        var dirs = new List<string>();
        foreach (var app in Apps)
        {
            if (app.Id.Equals(excludeAppId, StringComparison.OrdinalIgnoreCase))
                continue;

            var dir = ArgumentCleaner.TryExtractUserDataDir(
                ArgumentCleaner.CombineArguments(app.Model.BaseArguments, app.Model.ExtraArguments));
            if (!string.IsNullOrWhiteSpace(dir))
                dirs.Add(dir);
        }
        return dirs;
    }

    private void OnContextIsolateProfileClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is not AppItemViewModel vm)
            return;

        if (vm.Model.Kind == AppEntryKind.Script)
            return;

        var route = Routes.FirstOrDefault(r => r.Id.Equals(vm.SelectedRouteId, StringComparison.OrdinalIgnoreCase))?.Model;
        var profileDir = ArgumentCleaner.BuildIsolatedProfilePath(
            vm.Name,
            vm.Model.ResolvedPath,
            route,
            CollectOtherProfileDirs(vm.Id));

        var combined = ArgumentCleaner.CombineArguments(vm.Model.BaseArguments, vm.Model.ExtraArguments);
        var updatedArgs = ArgumentCleaner.ReplaceOrAppendUserDataDir(combined, profileDir, includeBrowserHygieneFlags: true);

        vm.Model.Kind = AppEntryKind.Executable;
        vm.Model.OriginalPath = vm.Model.ResolvedPath;
        vm.Model.ShortcutPath = null;
        vm.Model.BaseArguments = updatedArgs;
        vm.Model.ExtraArguments = string.Empty;
        vm.Model.IsChromiumLike = true;

        vm.RefreshFromModel(ExtractEntryIcon(vm.Model), Routes);
        SaveConfig();
        AppendLog($"已为「{vm.Name}」分配独立配置目录：{profileDir}（已解绑原快捷方式，可与其他端口/直连同时运行）");
        _ = RefreshRunningStatusAsync();
    }

    private void OpenEditDialogForApp(AppItemViewModel vm, string? suggestedPath = null)
    {
        var routeModels = Routes.Select(r => r.Model).ToList();
        var dlg = new AppEditDialog(
            vm.Model,
            routeModels,
            _config.ExtraProtectedExecutables,
            suggestedPath,
            vm.RunningBadgeText,
            CollectOtherProfileDirs(vm.Id))
        {
            Owner = this
        };
        if (dlg.ShowDialog() != true || dlg.ResultEntry is null)
            return;

        var updated = dlg.ResultEntry;
        vm.Model.Name = updated.Name;
        vm.Model.Kind = updated.Kind;
        vm.Model.OriginalPath = updated.OriginalPath;
        vm.Model.ShortcutPath = updated.ShortcutPath;
        vm.Model.ResolvedPath = updated.ResolvedPath;
        vm.Model.TargetExecutablePath = updated.TargetExecutablePath;
        vm.Model.BaseArguments = updated.BaseArguments;
        vm.Model.ExtraArguments = updated.ExtraArguments;
        vm.Model.WorkingDirectory = updated.WorkingDirectory;
        vm.Model.DefaultRouteId = updated.DefaultRouteId;
        vm.Model.CompanionScriptPath = updated.CompanionScriptPath;
        vm.Model.CompanionDelayMs = updated.CompanionDelayMs;
        vm.Model.IsChromiumLike = updated.IsChromiumLike;

        var icon = ExtractEntryIcon(vm.Model);
        vm.RefreshFromModel(icon, Routes);
        RebuildZones();
        SaveConfig();
        AppendLog($"已更新应用配置：{vm.Name}");
        _ = RefreshRunningStatusAsync();
    }

    private void OnContextRemoveAppClick(object sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.DataContext is not AppItemViewModel vm)
            return;

        Apps.Remove(vm);
        RebuildZones();
        SaveConfig();
        AppendLog($"已从启动台移除：{vm.Name}（仅移除条目，未删除本地文件）");
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e)
    {
        LogTextBox.Clear();
    }
}
