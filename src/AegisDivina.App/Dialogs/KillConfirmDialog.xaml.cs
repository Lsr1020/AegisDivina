using System.Windows;
using AegisDivina.Core.Process;

namespace AegisDivina.App.Dialogs;

public partial class KillConfirmDialog : Window
{
    public KillConfirmDialog(string title, string subtitle, KillPreview preview)
    {
        InitializeComponent();
        ArgumentNullException.ThrowIfNull(preview);

        Title = title;
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        TargetsList.ItemsSource = preview.Targets;
        ConfirmButton.Content = $"确认终止 ({preview.Targets.Count} 个进程)";

        if (preview.Skipped.Count > 0)
        {
            SkippedNoteText.Text = $"已自动过滤 {preview.Skipped.Count} 项受保护目标或受保护进程。";
            SkippedNoteText.Visibility = Visibility.Visible;
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
