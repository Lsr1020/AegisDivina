using System.IO;
using System.Windows;
using System.Windows.Controls;
using AegisDivina.Core.Models;
using AegisDivina.Core.Paths;
using AegisDivina.Core.Process;
using AegisDivina.Core.Security;
using Microsoft.Win32;

namespace AegisDivina.App.Dialogs;

public partial class AppEditDialog : Window
{
    private readonly AppEntry _source;
    private readonly IReadOnlyList<RouteNode> _routes;
    private readonly IReadOnlyCollection<string>? _extraProtectedExecutables;
    private readonly IReadOnlyCollection<string>? _otherProfileDirs;
    private readonly string? _runningSummary;
    private string? _shortcutPath;
    private string? _isolationNotice;

    public AppEntry? ResultEntry { get; private set; }

    public AppEditDialog(
        AppEntry entry,
        IReadOnlyList<RouteNode> routes,
        IReadOnlyCollection<string>? extraProtectedExecutables = null,
        string? suggestedPath = null,
        string? runningSummary = null,
        IReadOnlyCollection<string>? otherProfileDirs = null)
    {
        InitializeComponent();
        _source = entry ?? throw new ArgumentNullException(nameof(entry));
        _routes = routes ?? throw new ArgumentNullException(nameof(routes));
        _extraProtectedExecutables = extraProtectedExecutables;
        _otherProfileDirs = otherProfileDirs;
        _runningSummary = runningSummary;
        _shortcutPath = entry.ShortcutPath;

        RouteCombo.ItemsSource = routes;
        if (routes.Any(r => r.Id.Equals(entry.DefaultRouteId, StringComparison.OrdinalIgnoreCase)))
        {
            RouteCombo.SelectedValue = entry.DefaultRouteId;
        }
        else
        {
            RouteCombo.SelectedIndex = -1;
        }

        NameBox.Text = entry.Name;
        ResolvedPathBox.Text = string.IsNullOrWhiteSpace(suggestedPath) ? entry.ResolvedPath : suggestedPath;
        TargetExeBox.Text = entry.TargetExecutablePath ?? string.Empty;
        ChromiumCheckBox.IsChecked = entry.IsChromiumLike;

        if (!string.IsNullOrWhiteSpace(_shortcutPath))
        {
            BaseArgsBox.Text = entry.BaseArguments;
            ExtraArgsBox.Text = entry.ExtraArguments;
        }
        else
        {
            BaseArgsBox.Text = string.Empty;
            ExtraArgsBox.Text = CombineAndDeduplicateArgs(entry.BaseArguments, entry.ExtraArguments);
        }

        CompanionPathBox.Text = entry.CompanionScriptPath ?? string.Empty;
        CompanionDelayBox.Text = entry.CompanionDelayMs.ToString();
        WorkingDirBox.Text = !string.IsNullOrWhiteSpace(suggestedPath)
            ? (Path.GetDirectoryName(suggestedPath) ?? entry.WorkingDirectory)
            : entry.WorkingDirectory;

        UpdateDynamicSections();
    }

    private static string CombineAndDeduplicateArgs(string? first, string? second)
    {
        var a = first?.Trim() ?? string.Empty;
        var b = second?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(a)) return b;
        if (string.IsNullOrEmpty(b)) return a;
        if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return a;

        var existingTokens = ArgumentCleaner.Tokenize(a).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bTokens = ArgumentCleaner.Tokenize(b);
        if (bTokens.Count > 0 && bTokens.All(t => existingTokens.Contains(t)))
            return a;

        var bStrip = ArgumentCleaner.TryStripProxyArgs(b);
        var aStrip = ArgumentCleaner.TryStripProxyArgs(a);
        if (aStrip.Success && bStrip.Success)
        {
            var merged = new List<string>(aStrip.Tokens);
            foreach (var tok in bStrip.Tokens)
            {
                if (!merged.Any(m => m.Equals(tok, StringComparison.OrdinalIgnoreCase)))
                    merged.Add(tok);
            }
            return string.Join(' ', merged.Select(t => t.Contains(' ') || t.Contains('\t') ? $"\"{t}\"" : t));
        }

        return $"{a} {b}";
    }

    private void OnResolvedPathTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateDynamicSections();
    }

    private void OnTargetExeTextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded)
            UpdateDynamicSections();
    }

    private void UpdateDynamicSections()
    {
        var resolved = ResolvedPathBox.Text.Trim().Trim('"');
        var ext = Path.GetExtension(resolved).ToLowerInvariant();
        var isScript = ext is ".bat" or ".cmd";
        var hasShortcut = !string.IsNullOrWhiteSpace(_shortcutPath);
        var showTargetExe = isScript || !string.IsNullOrWhiteSpace(TargetExeBox.Text);

        TargetExeSection.Visibility = showTargetExe ? Visibility.Visible : Visibility.Collapsed;
        ChromiumCheckBox.Visibility = isScript ? Visibility.Collapsed : Visibility.Visible;
        IsolateProfileButton.Visibility = isScript ? Visibility.Collapsed : Visibility.Visible;
        CdpPresetButton.Visibility = isScript ? Visibility.Collapsed : Visibility.Visible;

        if (hasShortcut)
        {
            BaseArgsSection.Visibility = Visibility.Visible;
            ArgsLabel.Text = "附加启动参数（例如：--remote-debugging-port=58321）";
        }
        else
        {
            BaseArgsSection.Visibility = Visibility.Collapsed;
            ArgsLabel.Text = "启动参数（如 --user-data-dir=... 或 --remote-debugging-port=58321）";
        }

        var kindLabel = isScript ? "BAT / CMD 脚本" : (hasShortcut ? "LNK 快捷方式" : "EXE 可执行程序");
        var summaryParts = new List<string> { $"类型：{kindLabel}" };
        if (!string.IsNullOrWhiteSpace(_runningSummary))
            summaryParts.Add($"状态：{_runningSummary}");
        if (hasShortcut && !_shortcutPath!.Equals(resolved, StringComparison.OrdinalIgnoreCase))
            summaryParts.Add($"快捷方式源：{_shortcutPath}");
        if (!string.IsNullOrWhiteSpace(_isolationNotice))
            summaryParts.Add(_isolationNotice);

        SummaryText.Text = string.Join("  ·  ", summaryParts);
    }

    private void OnIsolateProfileClick(object sender, RoutedEventArgs e)
    {
        var selectedRouteId = RouteCombo.SelectedValue as string;
        var selectedRoute = !string.IsNullOrWhiteSpace(selectedRouteId)
            ? _routes.FirstOrDefault(r => r.Id.Equals(selectedRouteId, StringComparison.OrdinalIgnoreCase))
            : null;

        var profileDir = ArgumentCleaner.BuildIsolatedProfilePath(
            NameBox.Text,
            ResolvedPathBox.Text,
            selectedRoute,
            _otherProfileDirs);

        var combined = !string.IsNullOrWhiteSpace(_shortcutPath)
            ? ArgumentCleaner.CombineArguments(BaseArgsBox.Text, ExtraArgsBox.Text)
            : ExtraArgsBox.Text;

        var updatedArgs = ArgumentCleaner.ReplaceOrAppendUserDataDir(combined, profileDir, includeBrowserHygieneFlags: true);

        // Detach the .lnk binding so future shortcut reparses never revert this isolated profile.
        _shortcutPath = null;
        BaseArgsBox.Text = string.Empty;
        ExtraArgsBox.Text = updatedArgs;
        ChromiumCheckBox.IsChecked = true;
        _isolationNotice = $"已分配独立目录：{profileDir}（已解绑原快捷方式同步，点击保存生效）";
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateDynamicSections();
    }

    private void OnApplyCdpPresetClick(object sender, RoutedEventArgs e)
    {
        ChromiumCheckBox.IsChecked = true;
        var extra = ExtraArgsBox.Text.Trim();
        if (!extra.Contains("--remote-debugging-port", StringComparison.OrdinalIgnoreCase))
        {
            ExtraArgsBox.Text = string.IsNullOrEmpty(extra)
                ? "--remote-debugging-port=58321"
                : $"{extra} --remote-debugging-port=58321";
        }
        if (string.IsNullOrWhiteSpace(CompanionDelayBox.Text))
            CompanionDelayBox.Text = "1200";
    }

    private void OnBrowseTargetClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择目标程序或脚本",
            Filter = "可执行文件与脚本 (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd|全部文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != true)
            return;

        var resolver = new AppPathResolver();
        var imported = resolver.ImportDroppedFile(dlg.FileName, extraProtectedExecutables: _extraProtectedExecutables);
        if (!imported.Success || imported.Entry is null)
        {
            ShowError(imported.ErrorMessage);
            return;
        }

        _shortcutPath = imported.Entry.ShortcutPath;
        ResolvedPathBox.Text = imported.Entry.ResolvedPath;
        if (string.IsNullOrWhiteSpace(NameBox.Text))
            NameBox.Text = imported.Entry.Name;
        TargetExeBox.Text = imported.Entry.TargetExecutablePath ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(_shortcutPath))
        {
            BaseArgsBox.Text = imported.Entry.BaseArguments;
            ExtraArgsBox.Text = string.Empty;
        }
        else
        {
            BaseArgsBox.Text = string.Empty;
            ExtraArgsBox.Text = imported.Entry.BaseArguments;
        }

        WorkingDirBox.Text = imported.Entry.WorkingDirectory;
        ChromiumCheckBox.IsChecked = imported.Entry.IsChromiumLike;
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateDynamicSections();
    }

    private void OnDetectTargetExeClick(object sender, RoutedEventArgs e)
    {
        var scriptPath = ResolvedPathBox.Text.Trim().Trim('"');
        var detected = ScriptTargetDetector.TryDetectRealExecutable(scriptPath, extraProtectedExecutables: _extraProtectedExecutables);
        if (string.IsNullOrEmpty(detected))
        {
            ShowError("未能从脚本内容中识别出存在的非系统 .exe 主程序，可点击右侧浏览手动指定。");
            return;
        }

        TargetExeBox.Text = detected;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void OnBrowseTargetExeClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择脚本关联的真实主程序 (.exe)",
            Filter = "可执行文件 (*.exe)|*.exe|全部文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) != true)
            return;

        var guard = ProtectedTargetGuard.ValidateAppPath(dlg.FileName, _extraProtectedExecutables);
        if (!guard.Allowed)
        {
            ShowError(guard.Reason);
            return;
        }

        TargetExeBox.Text = dlg.FileName;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void OnClearTargetExeClick(object sender, RoutedEventArgs e)
    {
        TargetExeBox.Text = string.Empty;
    }

    private void OnBrowseCompanionClick(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择伴随启动脚本",
            Filter = "批处理脚本 (*.bat;*.cmd)|*.bat;*.cmd|全部文件 (*.*)|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) == true)
        {
            var guard = ProtectedTargetGuard.ValidateAppPath(dlg.FileName, _extraProtectedExecutables);
            if (!guard.Allowed)
            {
                ShowError(guard.Reason);
                return;
            }
            CompanionPathBox.Text = dlg.FileName;
            ErrorText.Visibility = Visibility.Collapsed;
        }
    }

    private void OnClearCompanionClick(object sender, RoutedEventArgs e)
    {
        CompanionPathBox.Text = string.Empty;
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (string.IsNullOrEmpty(name))
        {
            ShowError("显示名称不能为空。");
            return;
        }

        var resolved = ResolvedPathBox.Text.Trim().Trim('"');
        var guard = ProtectedTargetGuard.ValidateAppPath(resolved, _extraProtectedExecutables);
        if (!guard.Allowed)
        {
            ShowError(guard.Reason);
            return;
        }

        var targetExe = TargetExeBox.Text.Trim().Trim('"');
        if (!string.IsNullOrEmpty(targetExe))
        {
            var targetGuard = ProtectedTargetGuard.ValidateAppPath(targetExe, _extraProtectedExecutables);
            if (!targetGuard.Allowed)
            {
                ShowError($"关联主程序受保护：{targetGuard.Reason}");
                return;
            }
        }

        var hasShortcut = !string.IsNullOrWhiteSpace(_shortcutPath);
        string savedBaseArgs;
        string savedExtraArgs;
        IReadOnlyList<string> combinedTokens;

        if (hasShortcut)
        {
            var baseStrip = ArgumentCleaner.TryStripProxyArgs(BaseArgsBox.Text);
            if (!baseStrip.Success)
            {
                ShowError($"快捷方式继承参数格式有误：{baseStrip.Error}");
                return;
            }

            var extraStrip = ArgumentCleaner.TryStripProxyArgs(ExtraArgsBox.Text);
            if (!extraStrip.Success)
            {
                ShowError($"附加参数格式有误：{extraStrip.Error}");
                return;
            }

            savedBaseArgs = baseStrip.JoinedArgs;
            savedExtraArgs = extraStrip.JoinedArgs;
            combinedTokens = baseStrip.Tokens.Concat(extraStrip.Tokens).ToList();
        }
        else
        {
            var singleStrip = ArgumentCleaner.TryStripProxyArgs(ExtraArgsBox.Text);
            if (!singleStrip.Success)
            {
                ShowError($"启动参数格式有误：{singleStrip.Error}");
                return;
            }

            savedBaseArgs = singleStrip.JoinedArgs;
            savedExtraArgs = string.Empty;
            combinedTokens = singleStrip.Tokens;
        }

        var ext = Path.GetExtension(resolved).ToLowerInvariant();
        if (ext is ".bat" or ".cmd")
        {
            var scriptValidation = ArgumentCleaner.ValidateScriptArguments(combinedTokens);
            if (!scriptValidation.Valid)
            {
                ShowError(scriptValidation.Reason);
                return;
            }
            if (!AppLaunchService.IsCmdSafePath(resolved))
            {
                ShowError("脚本路径包含 cmd.exe 不安全字符（\"、% 或换行符）。");
                return;
            }
        }

        var companion = CompanionPathBox.Text.Trim().Trim('"');
        if (!string.IsNullOrEmpty(companion))
        {
            var compGuard = ProtectedTargetGuard.ValidateAppPath(companion, _extraProtectedExecutables);
            if (!compGuard.Allowed)
            {
                ShowError($"伴随脚本受保护：{compGuard.Reason}");
                return;
            }
            if (!AppLaunchService.IsCmdSafePath(companion))
            {
                ShowError("伴随脚本路径包含 cmd.exe 不安全字符（\"、% 或换行符）。");
                return;
            }
        }

        if (!int.TryParse(CompanionDelayBox.Text.Trim(), out var delayMs) || delayMs < 0 || delayMs > 10000)
        {
            ShowError("伴随脚本延迟必须在 0 到 10000 毫秒之间。");
            return;
        }

        var pathChangedWithoutNewShortcut =
            !string.Equals(resolved, _source.ResolvedPath, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(_shortcutPath, _source.ShortcutPath, StringComparison.OrdinalIgnoreCase);

        var baseArgsModified = hasShortcut &&
            !string.Equals(savedBaseArgs, _source.BaseArguments ?? string.Empty, StringComparison.OrdinalIgnoreCase);

        var detachShortcut = pathChangedWithoutNewShortcut || baseArgsModified;
        var finalShortcutPath = detachShortcut ? null : _shortcutPath;

        var kind = ext is ".bat" or ".cmd"
            ? AppEntryKind.Script
            : (!string.IsNullOrWhiteSpace(finalShortcutPath) ? AppEntryKind.Shortcut : AppEntryKind.Executable);

        ResultEntry = new AppEntry
        {
            Id = _source.Id,
            Name = name,
            Kind = kind,
            OriginalPath = detachShortcut ? resolved : _source.OriginalPath,
            ShortcutPath = finalShortcutPath,
            ResolvedPath = resolved,
            TargetExecutablePath = string.IsNullOrEmpty(targetExe) ? null : targetExe,
            BaseArguments = savedBaseArgs,
            ExtraArguments = savedExtraArgs,
            WorkingDirectory = WorkingDirBox.Text.Trim(),
            DefaultRouteId = (RouteCombo.SelectedValue as string) ?? _source.DefaultRouteId,
            CompanionScriptPath = string.IsNullOrEmpty(companion) ? null : companion,
            CompanionDelayMs = delayMs,
            IsChromiumLike = kind != AppEntryKind.Script && (ChromiumCheckBox.IsChecked == true)
        };

        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
