using System.IO;
using System.Windows;
using AegisDivina.Core.Models;
using AegisDivina.Core.Paths;
using AegisDivina.Core.Process;
using AegisDivina.Core.Security;
using Microsoft.Win32;

namespace AegisDivina.App.Dialogs;

public partial class AppEditDialog : Window
{
    private readonly AppEntry _source;
    private readonly IReadOnlyCollection<string>? _extraProtectedExecutables;
    private string? _shortcutPath;

    public AppEntry? ResultEntry { get; private set; }

    public AppEditDialog(
        AppEntry entry,
        IReadOnlyList<RouteNode> routes,
        IReadOnlyCollection<string>? extraProtectedExecutables = null,
        string? suggestedPath = null)
    {
        InitializeComponent();
        _source = entry ?? throw new ArgumentNullException(nameof(entry));
        _extraProtectedExecutables = extraProtectedExecutables;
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
        BaseArgsBox.Text = entry.BaseArguments;
        ExtraArgsBox.Text = entry.ExtraArguments;
        CompanionPathBox.Text = entry.CompanionScriptPath ?? string.Empty;
        CompanionDelayBox.Text = entry.CompanionDelayMs.ToString();
        WorkingDirBox.Text = !string.IsNullOrWhiteSpace(suggestedPath)
            ? (Path.GetDirectoryName(suggestedPath) ?? entry.WorkingDirectory)
            : entry.WorkingDirectory;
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

        ResolvedPathBox.Text = imported.Entry.ResolvedPath;
        _shortcutPath = imported.Entry.ShortcutPath;
        if (string.IsNullOrWhiteSpace(NameBox.Text))
            NameBox.Text = imported.Entry.Name;
        TargetExeBox.Text = imported.Entry.TargetExecutablePath ?? string.Empty;
        BaseArgsBox.Text = imported.Entry.BaseArguments;
        WorkingDirBox.Text = imported.Entry.WorkingDirectory;
        ChromiumCheckBox.IsChecked = imported.Entry.IsChromiumLike;
        ErrorText.Visibility = Visibility.Collapsed;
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

        var baseStrip = ArgumentCleaner.TryStripProxyArgs(BaseArgsBox.Text);
        if (!baseStrip.Success)
        {
            ShowError($"继承参数格式有误：{baseStrip.Error}");
            return;
        }

        var extraStrip = ArgumentCleaner.TryStripProxyArgs(ExtraArgsBox.Text);
        if (!extraStrip.Success)
        {
            ShowError($"附加参数格式有误：{extraStrip.Error}");
            return;
        }

        var ext = Path.GetExtension(resolved).ToLowerInvariant();
        if (ext is ".bat" or ".cmd")
        {
            var scriptTokens = baseStrip.Tokens.Concat(extraStrip.Tokens).ToList();
            var scriptValidation = ArgumentCleaner.ValidateScriptArguments(scriptTokens);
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

        var finalShortcutPath = pathChangedWithoutNewShortcut ? null : _shortcutPath;

        var kind = ext is ".bat" or ".cmd"
            ? AppEntryKind.Script
            : (!string.IsNullOrWhiteSpace(finalShortcutPath) ? AppEntryKind.Shortcut : AppEntryKind.Executable);

        ResultEntry = new AppEntry
        {
            Id = _source.Id,
            Name = name,
            Kind = kind,
            OriginalPath = pathChangedWithoutNewShortcut ? resolved : _source.OriginalPath,
            ShortcutPath = finalShortcutPath,
            ResolvedPath = resolved,
            TargetExecutablePath = string.IsNullOrEmpty(targetExe) ? null : targetExe,
            BaseArguments = baseStrip.JoinedArgs,
            ExtraArguments = extraStrip.JoinedArgs,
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
