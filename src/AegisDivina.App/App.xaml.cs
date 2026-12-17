using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using AegisDivina.App.Dialogs;
using AegisDivina.App.Helpers;
using AegisDivina.App.ViewModels;
using AegisDivina.Core.Models;
using AegisDivina.Core.Process;

namespace AegisDivina.App;

public partial class App : Application
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private bool _isSmokeMode;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _isSmokeMode = e.Args.Any(a => a.Equals("--smoke-check", StringComparison.OrdinalIgnoreCase));

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
                LogCrash("AppDomain.UnhandledException", ex);
        };

        DispatcherUnhandledException += (_, args) =>
        {
            var path = LogCrash("DispatcherUnhandledException", args.Exception);
            if (_isSmokeMode)
            {
                Console.Error.WriteLine($"[SMOKE FAIL] {args.Exception}");
                args.Handled = true;
                Shutdown(1);
                return;
            }

            args.Handled = true;
            MessageBox.Show(
                $"Aegis Divina 启动或运行出现异常：\n{args.Exception.Message}\n\n详情已写入：\n{path}",
                "Aegis Divina 异常",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        };

        if (_isSmokeMode)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                RunSmokeCheck();
                Console.WriteLine("[SMOKE PASS] AegisDivina.App rendered and verified cleanly.");
                Shutdown(0);
            }
            catch (Exception ex)
            {
                LogCrash("SmokeCheck", ex);
                Console.Error.WriteLine($"[SMOKE FAIL] {ex}");
                Shutdown(1);
            }
            return;
        }

        var mainWindow = new MainWindow(smokeMode: false);
        MainWindow = mainWindow;
        mainWindow.Show();
    }

    private static void RunSmokeCheck()
    {
        if (!Current.Resources.Contains("BgWindowBrush"))
            throw new InvalidOperationException("Missing expected theme brush BgWindowBrush.");

        var icoRes = GetResourceStream(new Uri("pack://application:,,,/Assets/AegisDivina.ico"))
            ?? throw new InvalidOperationException("Missing embedded resource Assets/AegisDivina.ico.");
        using (var icoStream = icoRes.Stream)
        using (var trayIcon = new System.Drawing.Icon(icoStream, new System.Drawing.Size(16, 16)))
        {
            if (trayIcon.Width <= 0 || trayIcon.Height <= 0)
                throw new InvalidOperationException("Invalid embedded tray icon dimensions.");
        }

        var cfg = DivinaConfig.CreateDefault();
        var icon = NativeIconExtractor.ExtractIcon(Environment.ProcessPath);

        foreach (var theme in new[] { ThemeManager.DarkTheme, ThemeManager.LightTheme, ThemeManager.SoftTheme })
        {
            ThemeManager.Apply(theme);

            if (!Current.Resources.Contains("PrimaryBtnBgBrush") || !Current.Resources.Contains("DangerBtnBgBrush"))
                throw new InvalidOperationException($"Missing button theme brushes after applying '{theme}'.");

            var main = new MainWindow(smokeMode: true);
            try
            {
                main.Apps.Add(new AppItemViewModel(
                    new AppEntry
                    {
                        Id = "smoke-app",
                        Name = "Smoke Sample",
                        Kind = AppEntryKind.Executable,
                        ResolvedPath = Environment.ProcessPath ?? @"C:\Sample\App.exe",
                        DefaultRouteId = RouteNode.DefaultProxyRouteId,
                        CompanionScriptPath = @"C:\Sample\companion.bat",
                        IsChromiumLike = true
                    },
                    icon));

                RenderOffscreenAndClose(main, flushLoaded: true);
            }
            finally
            {
                TryCloseQuietly(main);
            }
        }

        ThemeManager.Apply(ThemeManager.DarkTheme);

        var dialogs = new Window[]
        {
            new RouteEditDialog(),
            new AppEditDialog(new AppEntry { Name = "Smoke", DefaultRouteId = RouteNode.DefaultProxyRouteId }, cfg.Routes),
            new KillConfirmDialog("Smoke", "Check", new KillPreview(
                "s",
                "Smoke",
                ProcessQueryStatus.Complete,
                null,
                new[]
                {
                    new KillTarget(1234, 1, "sample.exe", @"C:\Sample\sample.exe", DateTime.UtcNow, "Smoke", false, 0)
                },
                Array.Empty<KillSkipped>())),
            new AlreadyRunningDialog("Smoke", new[] { 1234 })
        };

        foreach (var dlg in dialogs)
        {
            try
            {
                RenderOffscreenAndClose(dlg, flushLoaded: false);
            }
            finally
            {
                TryCloseQuietly(dlg);
            }
        }
    }

    private static void RenderOffscreenAndClose(Window window, bool flushLoaded)
    {
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Opacity = 0;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        window.Show();
        window.UpdateLayout();

        if (flushLoaded)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                new DispatcherOperationCallback(_ =>
                {
                    frame.Continue = false;
                    return null;
                }),
                null);
            Dispatcher.PushFrame(frame);
        }

        window.Close();
    }

    private static void TryCloseQuietly(Window window)
    {
        try { window.Close(); } catch { }
    }

    private static string LogCrash(string source, Exception ex)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AegisDivina");
        var logPath = Path.Combine(dir, "crash.log");
        try
        {
            Directory.CreateDirectory(dir);
            var entry = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] ({source})\n{ex}\n----------------------------------------\n";
            File.AppendAllText(logPath, entry, Utf8NoBom);
        }
        catch
        {
            // Ignore logging failures during fatal shutdown.
        }
        return logPath;
    }
}
