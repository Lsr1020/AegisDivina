using System.Windows;

namespace AegisDivina.App.Dialogs;

public enum AlreadyRunningAction
{
    Cancel,
    KillThenLaunch,
    LaunchAnyway
}

public partial class AlreadyRunningDialog : Window
{
    public AlreadyRunningAction ChosenAction { get; private set; } = AlreadyRunningAction.Cancel;

    public AlreadyRunningDialog(string appName, IReadOnlyList<int> pids)
    {
        InitializeComponent();
        HeaderText.Text = $"{appName} 正在运行中";
        DetailText.Text = $"检测到匹配实例 PID：{string.Join(", ", pids)}。请选择处理方式：";
    }

    private void OnKillAndLaunchClick(object sender, RoutedEventArgs e)
    {
        ChosenAction = AlreadyRunningAction.KillThenLaunch;
        DialogResult = true;
    }

    private void OnLaunchAnywayClick(object sender, RoutedEventArgs e)
    {
        ChosenAction = AlreadyRunningAction.LaunchAnyway;
        DialogResult = true;
    }
}
