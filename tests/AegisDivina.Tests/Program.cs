using System.Net;
using System.Net.Sockets;
using AegisDivina.Core.Config;
using AegisDivina.Core.Models;
using AegisDivina.Core.Network;
using AegisDivina.Core.Paths;
using AegisDivina.Core.Process;
using AegisDivina.Core.Security;

namespace AegisDivina.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    public static async Task<int> Main()
    {
        Console.WriteLine("=== AegisDivina.Core 离线单元测试（安全加固版）===");

        Run("1. ProtectedTargetGuard_UnconditionalPortsAndMultiVpn", TestProtectedTargetGuard);
        Run("2. ArgumentCleaner_NoSwitchSwallowAndScriptSafety", TestArgumentCleaner);
        Run("3. ShortcutResolver_ReadsAndWritesTempLnkWithSpaces", TestShortcutResolver);
        Run("4. AppPathResolver_ShortcutSyncMsixPubAndNoAutoFallback", TestAppPathResolver);
        Run("5. DivinaConfigStore_DefaultClashVergeAndNoSilentDirect", TestDivinaConfigStore);
        await RunAsync("6. ProxyPortProber_LiveDeadAndUnconditionalReservedPort", TestProxyPortProberAsync);
        Run("7. LaunchEnvironmentBuilder_Socks5hAndDirectIsolation", TestLaunchEnvironmentBuilder);
        await RunAsync("8. ProcessCleaner_LeafToRootProtectedBranchPidReuseAndNewSpawn", TestProcessCleanerAsync);
        await RunAsync("9. AppLaunchService_FrozenRouteQueryFailAndPartialCompanion", TestAppLaunchServiceAsync);
        Run("10. ScriptTargetDetector_DetectsRealExeAndSkipsSharedRuntimes", TestScriptTargetDetector);
        Run("11. ProcessTracker_PersistsAcrossRestartAndPrunesStalePids", TestProcessTrackerPersistenceAndScriptTarget);
        Run("12. WindowsProcessRuntime_HandlesZeroMatchesAndSelfQuery", TestWindowsProcessRuntime);
        Run("13. SingleInstanceChannel_BlocksDuplicateAndSignalsPrimary", TestSingleInstanceChannel);
        await RunAsync("14. ProcessCleaner_KillsRunningAppWithOwnedRuntimesAndSquirrelStub", TestProcessCleanerRunningAppAndSquirrelStubAsync);
        await RunAsync("15. ArgumentCleaner_UserDataDirLastWinsAndProfileIsolation", TestProfileIsolationAsync);
        Run("16. AppPathResolver_DetectsChromiumInSquirrelAndVersionedStubs", TestDetectChromiumInStubs);

        Console.WriteLine($"=== 总结: 通过 {_passed} / 失败 {_failed} ===");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static async Task RunAsync(string name, Func<Task> test)
    {
        try
        {
            await test();
            _passed++;
            Console.WriteLine($"[PASS] {name}");
        }
        catch (Exception ex)
        {
            _failed++;
            Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{message} (expected={expected}, actual={actual})");
    }

    private static void TestProtectedTargetGuard()
    {
        string[] blockedPaths =
        {
            @"C:\Users\TestUser\AppData\Local\AnthropicClaude\app-1.0\Claude.exe",
            @"C:\Program Files\WindowsApps\Claude_1.2.3.0_x64__abc\app\Claude.exe",
            @"C:\Users\TestUser\.local\bin\claude.exe",
            @"C:\Program Files\Clash Verge\clash-verge.exe",
            @"C:\Program Files\Clash Verge\verge-mihomo.exe",
            @"C:\Tools\VPN\mihomo.exe",
            @"C:\Tools\VPN\sing-box.exe",
            @"C:\Tools\VPN\v2rayN.exe",
            @"D:\Aegis Divina\AegisDivina.exe"
        };

        foreach (var path in blockedPaths)
        {
            var decision = ProtectedTargetGuard.ValidateAppPath(path);
            AssertTrue(!decision.Allowed, $"Expected blocked path: {path}");
        }

        var extraBlocked = ProtectedTargetGuard.ValidateAppPath(
            @"C:\Custom\private-guard.exe",
            new[] { "private-guard.exe" });
        AssertTrue(!extraBlocked.Allowed, "Extra protected executable should be blocked");

        string[] allowedPaths =
        {
            @"C:\Users\TestUser\AppData\Local\Programs\antigravity\Antigravity.exe",
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1212.5370.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
            @"C:\Tools\Scripts\companion-attach.bat"
        };

        foreach (var path in allowedPaths)
        {
            var decision = ProtectedTargetGuard.ValidateAppPath(path);
            AssertTrue(decision.Allowed, $"Expected allowed path: {path}, reason={decision.Reason}");
        }

        // Configured reserved ports must be blocked unconditionally regardless of host
        var extraPorts = new[] { 19001, 19002 };
        foreach (var port in extraPorts)
        {
            AssertTrue(!ProtectedTargetGuard.ValidateRoutePort(port, extraPorts).Allowed, $"Port {port} must be blocked");
            var nonLoopbackRoute = new RouteNode { Id = "r", Name = "LAN", Scheme = "http", Host = "192.168.1.10", Port = port };
            AssertTrue(!nonLoopbackRoute.Validate(extraPorts).Valid, $"Reserved port {port} must be blocked even on non-loopback host");
        }

        AssertTrue(ProtectedTargetGuard.ValidateRoutePort(7897, extraPorts).Allowed, "7897 must be allowed");
        AssertTrue(ProtectedTargetGuard.ValidateRoutePort(10808, extraPorts).Allowed, "10808 must be allowed");
    }

    private static void TestArgumentCleaner()
    {
        // Missing value before another switch must fail and NOT swallow --user-data-dir
        var missingVal = ArgumentCleaner.TryStripProxyArgs("--proxy-server --user-data-dir=\"C:\\Profile\"");
        AssertTrue(!missingVal.Success, "Missing value after --proxy-server must fail instead of swallowing --user-data-dir");

        var trailingMissing = ArgumentCleaner.TryStripProxyArgs("--no-first-run --proxy-pac-url");
        AssertTrue(!trailingMissing.Success, "Trailing --proxy-pac-url without value must fail");

        const string raw = "--proxy-server=http://127.0.0.1:7897 /proxy-server socks5://127.0.0.1:1080 --no-proxy-server --proxy-pac-url=http://a/p.pac --user-data-dir=\"C:\\Path With Spaces\\Profile\" --no-first-run";
        var cleaned = ArgumentCleaner.StripProxyArgs(raw);

        AssertTrue(!cleaned.Contains("proxy-server", StringComparison.OrdinalIgnoreCase), $"Proxy flags should be stripped: {cleaned}");
        AssertTrue(!cleaned.Contains("proxy-pac-url", StringComparison.OrdinalIgnoreCase), $"PAC flag should be stripped: {cleaned}");
        AssertTrue(cleaned.Contains("--no-first-run", StringComparison.Ordinal), $"--no-first-run should be preserved: {cleaned}");
        AssertTrue(cleaned.Contains("Path With Spaces\\Profile", StringComparison.Ordinal), $"--user-data-dir should be preserved: {cleaned}");

        var extracted = ArgumentCleaner.TryExtractUserDataDir(cleaned);
        AssertEqual(@"C:\Path With Spaces\Profile", extracted, "Extracted user-data-dir mismatch");

        AssertTrue(ArgumentCleaner.ValidateScriptArguments(new[] { "--no-chinese", "--port=58321" }).Valid, "Safe script tokens should pass");
        foreach (var unsafeToken in new[] { "a&calc", "foo|bar", "%TEMP%", "x>out", "a^b", "foo;bar", "\"quoted\"" })
        {
            AssertTrue(!ArgumentCleaner.ValidateScriptArguments(new[] { unsafeToken }).Valid, $"Unsafe token must fail: {unsafeToken}");
        }

        AssertEqual("--no-proxy-server", ArgumentCleaner.BuildChromiumProxyArgs(RouteNode.CreateDirect()), "Direct arg mismatch");
        AssertEqual("--proxy-server=http://127.0.0.1:7897", ArgumentCleaner.BuildChromiumProxyArgs(RouteNode.CreateDefaultProxy()), "Default Clash Verge arg mismatch");
    }

    private static void TestShortcutResolver()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "AegisDivinaTest_" + Guid.NewGuid().ToString("N"));
        var targetDir = Path.Combine(tempRoot, "App With Space");
        var targetExe = Path.Combine(targetDir, "sample.exe");
        var lnkPath = Path.Combine(tempRoot, "Test Sample.lnk");

        try
        {
            Directory.CreateDirectory(targetDir);
            File.WriteAllBytes(targetExe, Array.Empty<byte>());

            const string args = "--proxy-server=http://127.0.0.1:7897 --user-data-dir=\"C:\\Users\\Test User\\Profile\" --no-first-run";
            ShortcutResolver.CreateShortcut(lnkPath, targetExe, args, targetDir, "Sample Shortcut");

            var info = ShortcutResolver.TryRead(lnkPath);
            AssertTrue(info is not null, "ShortcutResolver returned null");
            AssertEqual(targetExe, info!.TargetPath, "Shortcut TargetPath mismatch");
            AssertEqual(args, info.Arguments, "Shortcut Arguments mismatch");
            AssertEqual(targetDir, info.WorkingDirectory, "Shortcut WorkingDirectory mismatch");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static void TestAppPathResolver()
    {
        // 1. Existing path stays unchanged
        const string existingExe = @"C:\Apps\Sample\SampleApp.exe";
        var resolverExisting = new AppPathResolver(
            fileExists: p => p.Equals(existingExe, StringComparison.OrdinalIgnoreCase));
        var resExisting = resolverExisting.Resolve(new AppEntry { ResolvedPath = existingExe });
        AssertTrue(resExisting.Found && !resExisting.WasUpgraded, "Existing path should not report upgraded");

        // 2. Updated .lnk syncs new target, args, and workdir EVEN WHEN old target still exists
        const string lnkFile = @"C:\Desktop\App.lnk";
        const string oldTarget = @"D:\OldInstall\App.exe";
        const string updatedTarget = @"D:\NewInstall\App.exe";
        var resolverLnkSync = new AppPathResolver(
            fileExists: p => p.Equals(lnkFile, StringComparison.OrdinalIgnoreCase)
                          || p.Equals(oldTarget, StringComparison.OrdinalIgnoreCase)
                          || p.Equals(updatedTarget, StringComparison.OrdinalIgnoreCase),
            shortcutLoader: p => p.Equals(lnkFile, StringComparison.OrdinalIgnoreCase)
                ? new ShortcutInfo(updatedTarget, "--proxy-server=http://127.0.0.1:7890 --profile=work", @"D:\NewInstall", "")
                : null);
        var resLnk = resolverLnkSync.Resolve(new AppEntry
        {
            Kind = AppEntryKind.Shortcut,
            ShortcutPath = lnkFile,
            ResolvedPath = oldTarget,
            BaseArguments = "--profile=old",
            WorkingDirectory = @"D:\OldInstall"
        });
        AssertTrue(resLnk.Found && resLnk.WasUpgraded, "Updated .lnk must sync even if old path still exists");
        AssertEqual(updatedTarget, resLnk.ResolvedPath, "Shortcut target mismatch");
        AssertEqual("--profile=work", resLnk.UpdatedBaseArguments, "Shortcut updated args mismatch");
        AssertEqual(@"D:\NewInstall", resLnk.UpdatedWorkingDirectory, "Shortcut updated workdir mismatch");

        // 3. Stale MSIX path enforces publisher identity (__{pub}) on Appx & directory scan
        const string staleMsix = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1000.0.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe";
        const string wrongPubMsixDir = @"C:\Program Files\WindowsApps\OpenAI.Codex_99.0.0.0_x64__evilpub000";
        const string validMsixDir = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1212.5370.0_x64__2p2nqsd0c76g0";
        var wrongPubExe = Path.Combine(wrongPubMsixDir, @"app\ChatGPT.exe");
        var validMsixExe = Path.Combine(validMsixDir, @"app\ChatGPT.exe");
        var resolverMsix = new AppPathResolver(
            fileExists: p => p.Equals(validMsixExe, StringComparison.OrdinalIgnoreCase) || p.Equals(wrongPubExe, StringComparison.OrdinalIgnoreCase),
            enumerateDirectories: _ => Array.Empty<string>(),
            appxInstallLocator: prefix => prefix.Equals("OpenAI.Codex", StringComparison.OrdinalIgnoreCase)
                ? new[] { wrongPubMsixDir, validMsixDir }
                : Array.Empty<string>());
        var resMsix = resolverMsix.Resolve(new AppEntry { ResolvedPath = staleMsix });
        AssertTrue(resMsix.Found && resMsix.WasUpgraded, "Stale MSIX path should auto-heal");
        AssertEqual(validMsixExe, resMsix.ResolvedPath, "MSIX must reject mismatched publisher directory");

        // 4. Stale Squirrel app-1.0.0 upgrades to app-1.10.2 (numeric 10 > 2)
        const string staleSquirrel = @"D:\Apps\MyApp\app-1.0.0\MyApp.exe";
        const string dir129 = @"D:\Apps\MyApp\app-1.2.9";
        const string dir1102 = @"D:\Apps\MyApp\app-1.10.2";
        var newSqExe = Path.Combine(dir1102, "MyApp.exe");
        var midSqExe = Path.Combine(dir129, "MyApp.exe");
        var resolverSq = new AppPathResolver(
            fileExists: p => p.Equals(newSqExe, StringComparison.OrdinalIgnoreCase) || p.Equals(midSqExe, StringComparison.OrdinalIgnoreCase),
            enumerateDirectories: dir => dir.Equals(@"D:\Apps\MyApp", StringComparison.OrdinalIgnoreCase)
                ? new[] { @"D:\Apps\MyApp\app-1.0.0", dir129, dir1102 }
                : Array.Empty<string>());
        var resSq = resolverSq.Resolve(new AppEntry { ResolvedPath = staleSquirrel });
        AssertTrue(resSq.Found && resSq.WasUpgraded, "Stale Squirrel path should auto-heal");
        AssertEqual(newSqExe, resSq.ResolvedPath, "Squirrel should pick app-1.10.2 over app-1.2.9");

        // 5. Parent-directory same-filename fallback must NOT auto-commit
        const string missingSubExe = @"D:\Apps\Tool\sub\Tool.exe";
        const string parentExe = @"D:\Apps\Tool\Tool.exe";
        var resolverFallback = new AppPathResolver(
            fileExists: p => p.Equals(parentExe, StringComparison.OrdinalIgnoreCase));
        var resFallback = resolverFallback.Resolve(new AppEntry { ResolvedPath = missingSubExe });
        AssertTrue(!resFallback.Found && resFallback.RequiresConfirmation, "Parent fallback must require manual confirmation");
        AssertEqual(parentExe, resFallback.SuggestedPath, "Suggested parent path mismatch");
    }

    private static void TestDivinaConfigStore()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "AegisDivinaCfg_" + Guid.NewGuid().ToString("N"));
        var cfgPath = Path.Combine(tempDir, "config.json");
        try
        {
            var store = new DivinaConfigStore(cfgPath);
            var def = store.Load();
            AssertTrue(def.Routes.Any(r => r.IsBuiltInDirect && r.Id == RouteNode.DirectRouteId), "Default config missing Direct route");
            AssertTrue(def.Routes.Any(r => r.Port == 7897 && r.Host == "127.0.0.1"), "Default config missing 7897 Clash Verge route");

            def.Routes.Add(new RouteNode
            {
                Id = "custom-10808",
                Name = "v2rayN SOCKS5",
                Scheme = "socks5h",
                Host = "127.0.0.1",
                Port = 10808
            });
            def.Apps.Add(new AppEntry
            {
                Id = "app-sample",
                Name = "Sample",
                Kind = AppEntryKind.Executable,
                OriginalPath = @"C:\Apps\Sample.exe",
                ResolvedPath = @"C:\Apps\Sample.exe",
                ExtraArguments = "--remote-debugging-port=58321",
                CompanionScriptPath = @"C:\Tools\Scripts\companion-attach.bat",
                DefaultRouteId = "deleted-missing-route",
                IsChromiumLike = true
            });

            store.Save(def);
            var reloaded = store.Load();
            AssertEqual(3, reloaded.Routes.Count, "Reloaded route count mismatch");
            AssertEqual(1, reloaded.Apps.Count, "Reloaded app count mismatch");
            // Missing route MUST NOT be silently rewritten to Direct
            AssertEqual("deleted-missing-route", reloaded.Apps[0].DefaultRouteId, "Missing route must NOT silently fall back to Direct");
            AssertTrue(reloaded.FindRoute(reloaded.Apps[0].DefaultRouteId) is null, "FindRoute must return null for missing route");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static async Task TestProxyPortProberAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var acceptTask = Task.Run(async () =>
        {
            try
            {
                using var _ = await listener.AcceptTcpClientAsync();
            }
            catch { }
        });

        var route = new RouteNode { Id = "test", Name = "Test", Scheme = "http", Host = "127.0.0.1", Port = port };
        var live = await ProxyPortProber.ProbeAsync(route, 800);
        AssertTrue(live.Reachable, $"Expected live listener port {port} reachable: {live.Message}");

        listener.Stop();
        await acceptTask;

        var dead = await ProxyPortProber.ProbeAsync(route, 400);
        AssertTrue(!dead.Reachable, "Closed listener should be unreachable");

        var extraPorts = new[] { 19001 };
        var reserved = new RouteNode { Id = "res", Name = "Reserved", Scheme = "http", Host = "192.168.1.50", Port = 19001 };
        var blocked = await ProxyPortProber.ProbeAsync(reserved, 400, extraPorts);
        AssertTrue(!blocked.Reachable, "Configured reserved port 19001 probe must be refused unconditionally");
        AssertTrue(blocked.Message.Contains("19001", StringComparison.Ordinal), "Blocked message should mention 19001");
    }

    private static void TestLaunchEnvironmentBuilder()
    {
        var baseEnv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = @"C:\Windows\System32",
            ["HTTP_PROXY"] = "http://127.0.0.1:9999",
            ["https_proxy"] = "http://127.0.0.1:9999",
            ["ALL_PROXY"] = "socks5://127.0.0.1:9999"
        };

        var socks5hRoute = new RouteNode
        {
            Id = "socks5h-10808",
            Name = "SOCKS5H",
            Scheme = "socks5h",
            Host = "127.0.0.1",
            Port = 10808
        };
        AssertTrue(socks5hRoute.Validate().Valid, "socks5h route should be valid");
        AssertEqual("socks5h://127.0.0.1:10808", socks5hRoute.ToEnvProxyUri(), "Env proxy URI must preserve socks5h");
        AssertEqual("socks5://127.0.0.1:10808", socks5hRoute.ToChromiumProxyUri(), "Chromium URI must map socks5h to socks5");
        AssertEqual("--proxy-server=socks5://127.0.0.1:10808", ArgumentCleaner.BuildChromiumProxyArgs(socks5hRoute), "Chromium args must map socks5h to socks5");

        var socks5hEnv = LaunchEnvironmentBuilder.Build(baseEnv, socks5hRoute);
        AssertEqual("socks5h://127.0.0.1:10808", socks5hEnv["HTTPS_PROXY"], "HTTPS_PROXY must preserve socks5h");
        AssertTrue(socks5hEnv["NO_PROXY"].Contains("*.local", StringComparison.Ordinal), $"NO_PROXY missing *.local: {socks5hEnv["NO_PROXY"]}");

        var proxyEnv = LaunchEnvironmentBuilder.Build(baseEnv, RouteNode.CreateDefaultProxy());
        AssertEqual("http://127.0.0.1:7897", proxyEnv["HTTP_PROXY"], "HTTP_PROXY mismatch");
        AssertEqual("http://127.0.0.1:7897", proxyEnv["HTTPS_PROXY"], "HTTPS_PROXY mismatch");
        AssertEqual("http://127.0.0.1:7897", proxyEnv["ALL_PROXY"], "ALL_PROXY mismatch");
        AssertEqual("http://127.0.0.1:9999", baseEnv["HTTP_PROXY"], "Caller env must not be mutated");

        var directEnv = LaunchEnvironmentBuilder.Build(baseEnv, RouteNode.CreateDirect());
        AssertTrue(!directEnv.ContainsKey("HTTP_PROXY"), "Direct must strip HTTP_PROXY");
        AssertTrue(!directEnv.ContainsKey("HTTPS_PROXY"), "Direct must strip HTTPS_PROXY");
        AssertTrue(!directEnv.ContainsKey("ALL_PROXY"), "Direct must strip ALL_PROXY");
        AssertTrue(!directEnv.ContainsKey("NO_PROXY"), "Direct must strip NO_PROXY");
        AssertEqual(@"C:\Windows\System32", directEnv["PATH"], "Non-proxy env var must remain intact");
    }

    private static async Task TestProcessCleanerAsync()
    {
        var runtime = new FakeProcessRuntime(selfPid: 9999);
        var tracker = new ProcessTracker();
        var t0 = DateTime.UtcNow.AddMinutes(-2);

        // Edge custom profile (101 -> 102) vs normal Edge (103 -> 104) vs Edge whose command line only mentions profile string outside --user-data-dir (105)
        runtime.Add(101, 1, "msedge.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--proxy-server=http://127.0.0.1:7897 --user-data-dir=\"C:\\Users\\TestUser\\AppData\\Local\\EdgeWorkProfile\"", t0);
        runtime.Add(102, 101, "msedge.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--type=renderer", t0);
        runtime.Add(103, 1, "msedge.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--no-first-run", t0);
        runtime.Add(104, 103, "msedge.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--type=renderer", t0);
        runtime.Add(105, 1, "msedge.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "https://example.com/?q=EdgeWorkProfile", t0);

        // Script entry tracked tree (201 -> 202) vs unrelated node.exe (203)
        runtime.Add(201, 9999, "cmd.exe", @"C:\Windows\System32\cmd.exe", "/c companion-attach.bat", t0);
        runtime.Add(202, 201, "node.exe", @"C:\Program Files\nodejs\node.exe", "cli.js watch --relaunch", t0);
        runtime.Add(203, 500, "node.exe", @"C:\Program Files\nodejs\node.exe", "unrelated-dev-server.js", t0);

        // Managed parent spawning a protected descendant (210 -> 211 Claude.exe): BOTH 211 and parent 210 MUST be skipped!
        runtime.Add(210, 1, "sampleparent.exe", @"C:\Apps\SampleParent\sampleparent.exe", "", t0);
        runtime.Add(211, 210, "Claude.exe", @"C:\Program Files\WindowsApps\Claude_1.0_x64__abc\app\Claude.exe", "", t0);

        // Protected standalone processes
        runtime.Add(301, 1, "Claude.exe", @"C:\Program Files\WindowsApps\Claude_1.0_x64__abc\app\Claude.exe", "", t0);
        runtime.Add(302, 1, "verge-mihomo.exe", @"C:\Program Files\Clash Verge\verge-mihomo.exe", "", t0);
        runtime.Add(303, 1, "explorer.exe", @"C:\Windows\explorer.exe", "", t0);
        runtime.Add(9999, 1, "AegisDivina.exe", @"D:\Aegis Divina\AegisDivina.exe", "", t0);

        tracker.Record("app-script", 201, t0, "primary");

        var edgeProfiled = new AppEntry
        {
            Id = "app-edge-prof",
            Name = "Edge Work",
            Kind = AppEntryKind.Shortcut,
            ResolvedPath = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            BaseArguments = "--user-data-dir=\"C:\\Users\\TestUser\\AppData\\Local\\EdgeWorkProfile\"",
            IsChromiumLike = true
        };

        var scriptApp = new AppEntry
        {
            Id = "app-script",
            Name = "Companion Script",
            Kind = AppEntryKind.Script,
            ResolvedPath = @"C:\Tools\Scripts\companion-attach.bat"
        };

        var parentWithProtectedChild = new AppEntry
        {
            Id = "app-protected-branch",
            Name = "SampleParent",
            Kind = AppEntryKind.Executable,
            ResolvedPath = @"C:\Apps\SampleParent\sampleparent.exe"
        };

        var cleaner = new ProcessCleaner(
            runtime,
            tracker,
            userLocalAppData: @"C:\Users\TestUser\AppData\Local",
            userProfile: @"C:\Users\TestUser");

        // Edge profiled must ONLY match 101 and 102 (sparing 103, 104, and raw-substring 105)
        var edgePreview = cleaner.PreviewKillForApp(edgeProfiled);
        AssertEqual(ProcessQueryStatus.Complete, edgePreview.QueryStatus, "Edge preview status mismatch");
        AssertTrue(edgePreview.Targets.Select(t => t.Pid).SequenceEqual(new[] { 102, 101 }),
            $"Edge Work leaf-to-root expected [102,101], got [{string.Join(",", edgePreview.Targets.Select(t => t.Pid))}]");

        // Protected descendant branch must skip BOTH child 211 and parent 210
        var branchPreview = cleaner.PreviewKillForApp(parentWithProtectedChild);
        AssertEqual(0, branchPreview.Targets.Count, "Parent with protected descendant must have 0 kill targets");
        AssertTrue(branchPreview.Skipped.Any(s => s.Pid == 210) && branchPreview.Skipped.Any(s => s.Pid == 211),
            "Both protected child 211 and ancestor 210 must be recorded in Skipped");

        // Script preview must return leaf-to-root [202, 201]
        var scriptPreview = cleaner.PreviewKillForApp(scriptApp);
        AssertTrue(scriptPreview.Targets.Select(t => t.Pid).SequenceEqual(new[] { 202, 201 }),
            $"Script leaf-to-root expected [202,201], got [{string.Join(",", scriptPreview.Targets.Select(t => t.Pid))}]");

        // Simulate PID reuse and post-preview newly spawned process between Preview and Execute
        var allPreview = cleaner.PreviewKillAll(new[] { edgeProfiled, scriptApp, parentWithProtectedChild });
        runtime.Add(106, 1, "msedge.exe", @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "--user-data-dir=\"C:\\Users\\TestUser\\AppData\\Local\\EdgeWorkProfile\"", DateTime.UtcNow);
        // Simulate PID 102 reused by a different process with new StartTimeUtc
        runtime.Replace(102, 1, "notepad.exe", @"C:\Windows\System32\notepad.exe", "", DateTime.UtcNow);

        var report = await cleaner.ExecuteKillAsync(allPreview, gracefulWaitMs: 200);
        AssertTrue(report.SkippedCount >= 1, "Reused PID 102 must be skipped instead of killed");
        AssertEqual(0, report.FailedCount, "Kill failed count should be 0");
        AssertTrue(!runtime.IsAlive(101), "101 should be closed");
        AssertTrue(runtime.IsAlive(102), "Reused PID 102 (notepad) MUST NOT be killed");
        AssertTrue(runtime.IsAlive(106), "Newly spawned 106 after preview MUST NOT be killed");
        AssertTrue(!runtime.IsAlive(201) && !runtime.IsAlive(202), "Tracked script tree [202,201] should be killed");
        AssertTrue(runtime.KilledSinglePids.SequenceEqual(new[] { 202, 201 }),
            $"Must kill leaf 202 before parent 201 via single-process kill (got [{string.Join(",", runtime.KilledSinglePids)}])");
        AssertTrue(runtime.IsAlive(103) && runtime.IsAlive(104) && runtime.IsAlive(105), "Other Edge instances must stay alive");
        AssertTrue(runtime.IsAlive(203) && runtime.IsAlive(210) && runtime.IsAlive(211), "Unrelated node & protected branch must stay alive");
        AssertTrue(runtime.IsAlive(301) && runtime.IsAlive(302) && runtime.IsAlive(303) && runtime.IsAlive(9999), "Protected processes must stay alive");

        // Enumeration failure must abort preview & execution safely
        runtime.FailNextList = true;
        var failedPreview = cleaner.PreviewKillForApp(edgeProfiled);
        AssertEqual(ProcessQueryStatus.Failed, failedPreview.QueryStatus, "Failed enumeration must surface ProcessQueryStatus.Failed");
        var failedReport = await cleaner.ExecuteKillAsync(failedPreview);
        AssertTrue(failedReport.FailedCount > 0, "Failed preview must abort execution");
        runtime.FailNextList = false;

        // Orphaned Codex cleanup requires dead parent + user Codex bin path
        var codexRuntime = new FakeProcessRuntime(selfPid: 9999);
        var codexCleaner = new ProcessCleaner(
            codexRuntime,
            new ProcessTracker(),
            userLocalAppData: @"C:\Users\TestUser\AppData\Local",
            userProfile: @"C:\Users\TestUser");
        codexRuntime.Add(401, 99991, "codex.exe", @"C:\Users\TestUser\AppData\Local\OpenAI\Codex\bin\hash1\codex.exe", "codex.exe app-server", t0);
        codexRuntime.Add(402, 99992, "codex.exe", @"C:\Users\TestUser\AppData\Local\OpenAI\Codex\bin\hash1\codex.exe", "codex.exe exec-server --remote https://example.invalid", t0);
        codexRuntime.Add(403, 1, "codex.exe", @"C:\Tools\codex\codex.exe", "codex.exe exec \"hello\"", t0);
        codexRuntime.Add(404, 1000, "codex-windows-sandbox-service.exe", @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1212.5555.0_x64__2p2nqsd0c76g0\app\resources\codex-windows-sandbox-service.exe", "", t0);
        // Live parent still running -> NOT orphaned!
        codexRuntime.Add(405, 1, "otherhost.exe", @"C:\Apps\OtherHost\otherhost.exe", "", t0);
        codexRuntime.Add(406, 405, "codex.exe", @"C:\Users\TestUser\AppData\Local\OpenAI\Codex\bin\hash1\codex.exe", "codex.exe app-server", t0);

        var chatGptApp = new AppEntry
        {
            Id = "app-chatgpt",
            Name = "ChatGPT",
            Kind = AppEntryKind.Shortcut,
            ResolvedPath = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1212.5555.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
            IsChromiumLike = true
        };
        var codexPreview = codexCleaner.PreviewKillForApp(chatGptApp);
        var codexPids = codexPreview.Targets.Select(t => t.Pid).OrderBy(x => x).ToArray();
        AssertTrue(codexPids.SequenceEqual(new[] { 401, 402 }), $"Orphaned Codex cleanup expected [401,402], got [{string.Join(",", codexPids)}]");
    }

    private static async Task TestAppLaunchServiceAsync()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "AegisDivinaLaunch_" + Guid.NewGuid().ToString("N"));
        var fakeExe = Path.Combine(tempDir, "SampleBrowser.exe");
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllBytes(fakeExe, Array.Empty<byte>());

            var tmpListener = new TcpListener(IPAddress.Loopback, 0);
            tmpListener.Start();
            var deadPort = ((IPEndPoint)tmpListener.LocalEndpoint).Port;
            tmpListener.Stop();

            var runtime = new FakeProcessRuntime(selfPid: 9999);
            var tracker = new ProcessTracker();
            var starter = new FakeProcessStarter();
            var service = new AppLaunchService(new AppPathResolver(), runtime, tracker, starter);

            var entry = new AppEntry
            {
                Id = "sample-test",
                Name = "SampleBrowser",
                Kind = AppEntryKind.Executable,
                OriginalPath = fakeExe,
                ResolvedPath = fakeExe,
                IsChromiumLike = true
            };

            // 1. Null route must return RouteInvalid (no Direct fallback)
            var nullRouteRes = await service.LaunchAsync(entry, null);
            AssertEqual(LaunchStatus.RouteInvalid, nullRouteRes.Status, "Null route must fail with RouteInvalid");

            // 2. Unreachable port must abort
            var unreachableRoute = new RouteNode { Id = "dead", Name = "Dead", Scheme = "http", Host = "127.0.0.1", Port = deadPort };
            var resDead = await service.LaunchAsync(entry, unreachableRoute, allowIfAlreadyRunning: false, probeTimeoutMs: 300);
            AssertEqual(LaunchStatus.PortUnreachable, resDead.Status, "Unreachable port must return PortUnreachable");
            AssertEqual(0, starter.StartCount, "Starter must NEVER be called when proxy port is unreachable");

            // 3. Live port + mid-flight route change must abort cleanly
            var listenerMid = new TcpListener(IPAddress.Loopback, 0);
            listenerMid.Start();
            var midPort = ((IPEndPoint)listenerMid.LocalEndpoint).Port;
            var acceptMid = Task.Run(async () => { try { using var _ = await listenerMid.AcceptTcpClientAsync(); } catch { } });
            var midRoute = new RouteNode { Id = "mid", Name = "Mid", Scheme = "http", Host = "127.0.0.1", Port = midPort };
            var midRes = await service.LaunchAsync(entry, midRoute, isRouteStillCurrent: () => false);
            listenerMid.Stop();
            await acceptMid;
            AssertEqual(LaunchStatus.RouteChangedMidFlight, midRes.Status, "Mid-flight route edit must return RouteChangedMidFlight");
            AssertEqual(0, starter.StartCount, "Starter must not run after mid-flight route edit");

            // 4. Process enumeration failure during instance check must abort
            runtime.FailNextList = true;
            var failQueryRes = await service.LaunchAsync(entry, RouteNode.CreateDirect());
            AssertEqual(LaunchStatus.ProcessQueryFailed, failQueryRes.Status, "Failed process query must return ProcessQueryFailed");
            runtime.FailNextList = false;

            // 5. Companion script missing -> PartiallyStarted (PrimaryProcessCreated=true, CompanionStarted=false)
            entry.CompanionScriptPath = Path.Combine(tempDir, "missing-companion.bat");
            var partialMissing = await service.LaunchAsync(entry, RouteNode.CreateDirect(), allowIfAlreadyRunning: true);
            AssertEqual(LaunchStatus.PartiallyStarted, partialMissing.Status, "Missing companion must return PartiallyStarted");
            AssertTrue(partialMissing.PrimaryProcessCreated && !partialMissing.CompanionStarted, "Missing companion flags mismatch");
            starter.Calls.Clear();

            // 6. Live proxy + valid companion script -> PartiallyStarted (honest status, structured args)
            var liveListener = new TcpListener(IPAddress.Loopback, 0);
            liveListener.Start();
            var livePort = ((IPEndPoint)liveListener.LocalEndpoint).Port;
            var acceptTask = Task.Run(async () => { try { using var _ = await liveListener.AcceptTcpClientAsync(); } catch { } });

            var compBat = Path.Combine(tempDir, "companion-attach.bat");
            var localEnvBat = Path.Combine(tempDir, "local-env.bat");
            File.WriteAllText(compBat, "@echo off\r\n");
            File.WriteAllText(localEnvBat, "@echo off\r\n");

            entry.ExtraArguments = "--remote-debugging-port=58321 --proxy-server=http://127.0.0.1:9999";
            entry.CompanionScriptPath = compBat;
            entry.CompanionDelayMs = 0;

            var liveRoute = new RouteNode { Id = "live", Name = "Live", Scheme = "socks5h", Host = "127.0.0.1", Port = livePort };
            var proxyRes = await service.LaunchAsync(entry, liveRoute, allowIfAlreadyRunning: true, probeTimeoutMs: 500);
            liveListener.Stop();
            await acceptTask;

            AssertEqual(LaunchStatus.PartiallyStarted, proxyRes.Status, $"Companion launch must report PartiallyStarted: {proxyRes.Message}");
            AssertTrue(proxyRes.PrimaryProcessCreated && proxyRes.CompanionStarted, "Both primary and companion should report created");
            AssertEqual(2, starter.Calls.Count, "Expected primary + companion calls");
            AssertTrue(starter.Calls[0].Args.Contains($"--proxy-server=socks5://127.0.0.1:{livePort}", StringComparer.Ordinal), "Primary args missing mapped socks5 proxy");
            AssertTrue(starter.Calls[0].Args.Contains("--remote-debugging-port=58321", StringComparer.Ordinal), "Primary args missing CDP flag");
            AssertEqual($"socks5h://127.0.0.1:{livePort}", starter.Calls[0].Env["HTTPS_PROXY"], "Primary env missing socks5h HTTPS_PROXY");
            AssertEqual($"socks5h://127.0.0.1:{livePort}", starter.Calls[1].Env["HTTPS_PROXY"], "Companion script env missing socks5h HTTPS_PROXY");
            AssertTrue(!string.IsNullOrEmpty(proxyRes.Warning) && proxyRes.Warning!.Contains("local-env.bat", StringComparison.OrdinalIgnoreCase), "Expected local-env.bat warning");

            // 7. Direct mode without companion -> Started, --no-proxy-server, clean env
            starter.Calls.Clear();
            entry.CompanionScriptPath = null;
            var directRes = await service.LaunchAsync(entry, RouteNode.CreateDirect(), allowIfAlreadyRunning: true);
            AssertEqual(LaunchStatus.Started, directRes.Status, $"Expected Started for direct mode: {directRes.Message}");
            AssertEqual(1, starter.Calls.Count, "Expected single launch call for Direct");
            AssertTrue(starter.Calls[0].Args.Contains("--no-proxy-server", StringComparer.Ordinal), "Direct must pass --no-proxy-server");
            AssertTrue(!starter.Calls[0].Env.ContainsKey("HTTP_PROXY") && !starter.Calls[0].Env.ContainsKey("HTTPS_PROXY") && !starter.Calls[0].Env.ContainsKey("ALL_PROXY"), "Direct must strip all proxy env vars");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestScriptTargetDetector()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "AegisDivinaScript_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var realExe = Path.Combine(tempDir, "SampleRealApp.exe");
            var nodeExe = Path.Combine(tempDir, "node.exe");
            var claudeExe = Path.Combine(tempDir, "Claude.exe");
            File.WriteAllBytes(realExe, Array.Empty<byte>());
            File.WriteAllBytes(nodeExe, Array.Empty<byte>());
            File.WriteAllBytes(claudeExe, Array.Empty<byte>());

            var batPath = Path.Combine(tempDir, "launch.bat");
            File.WriteAllText(batPath,
                "@echo off\r\n" +
                "set \"NODE_EXE=%~dp0node.exe\"\r\n" +
                "if exist \"%~dp0missing.exe\" goto :skip\r\n" +
                "set \"APP_EXE=%~dp0SampleRealApp.exe\"\r\n" +
                "\"%NODE_EXE%\" cli.js\r\n");

            var detected = ScriptTargetDetector.TryDetectRealExecutable(batPath);
            AssertEqual(realExe, detected, "ScriptTargetDetector must pick SampleRealApp.exe and skip node.exe/missing.exe");

            var protectedBat = Path.Combine(tempDir, "bad.bat");
            File.WriteAllText(protectedBat, $"\"{claudeExe}\"\r\n");
            AssertTrue(ScriptTargetDetector.TryDetectRealExecutable(protectedBat) is null,
                "ScriptTargetDetector must ignore protected executables");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestProcessTrackerPersistenceAndScriptTarget()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "AegisDivinaState_" + Guid.NewGuid().ToString("N"));
        var statePath = Path.Combine(tempDir, "runtime-state.json");
        try
        {
            Directory.CreateDirectory(tempDir);
            var t0 = DateTime.UtcNow.AddMinutes(-3);
            var runtime = new FakeProcessRuntime(selfPid: 9999);
            runtime.Add(501, 1, "cmd.exe", @"C:\Windows\System32\cmd.exe", "/c launch.bat", t0);
            runtime.Add(503, 1, "notepad.exe", @"C:\Windows\System32\notepad.exe", "", DateTime.UtcNow); // reused PID
            runtime.Add(504, 1, "SampleRealApp.exe", @"C:\Apps\SampleReal\SampleRealApp.exe", "", t0);

            var tracker1 = new ProcessTracker(statePath);
            tracker1.Record("app-bat", 501, t0, "primary");
            tracker1.Record("app-bat", 502, t0, "companion"); // dead PID
            tracker1.Record("app-bat", 503, t0, "primary");   // mismatched StartTimeUtc

            // Simulate closing and reopening Aegis Divina with a fresh ProcessTracker & ProcessCleaner
            var tracker2 = new ProcessTracker(statePath);
            var alive = tracker2.GetAliveForApp("app-bat", runtime);
            AssertEqual(1, alive.Count, "Only matching live PID 501 should survive restart");
            AssertEqual(501, alive[0].Pid, "Surviving PID mismatch");

            // Even with an empty ProcessTracker, a .bat entry with TargetExecutablePath finds running SampleRealApp.exe
            var scriptWithTarget = new AppEntry
            {
                Id = "app-bat-target",
                Name = "Launch Script",
                Kind = AppEntryKind.Script,
                ResolvedPath = @"C:\Tools\launch.bat",
                TargetExecutablePath = @"C:\Apps\SampleReal\SampleRealApp.exe"
            };
            var cleaner = new ProcessCleaner(runtime, new ProcessTracker());
            var preview = cleaner.PreviewKillForApp(scriptWithTarget);
            AssertEqual(1, preview.Targets.Count, "Script entry with TargetExecutablePath should find running 504");
            AssertEqual(504, preview.Targets[0].Pid, "Matched real exe PID mismatch");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestWindowsProcessRuntime()
    {
        var runtime = new WindowsProcessRuntime();

        var emptyResult = runtime.ListProcesses(new[] { "__aegisdivina_nonexistent_test_99999.exe" });
        AssertEqual(ProcessQueryStatus.Complete, emptyResult.Status, $"Zero-match query should succeed cleanly, got error: {emptyResult.Error}");
        AssertEqual(0, emptyResult.Processes.Count, "Nonexistent process query must return 0 processes");

        var selfExe = Path.GetFileName(Environment.ProcessPath!);
        var selfResult = runtime.ListProcesses(new[] { selfExe });
        AssertEqual(ProcessQueryStatus.Complete, selfResult.Status, $"Self query failed: {selfResult.Error}");
        AssertTrue(selfResult.Processes.Any(p => p.Pid == Environment.ProcessId),
            $"Self PID {Environment.ProcessId} ({selfExe}) must be present in ListProcesses result");
    }

    private static void TestSingleInstanceChannel()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var mutexName = $@"Local\AegisDivina_Test_Mutex_{suffix}";
        var eventName = $@"Local\AegisDivina_Test_Wake_{suffix}";

        using var primary = new SingleInstanceChannel(mutexName, eventName);
        using var secondary = new SingleInstanceChannel(mutexName, eventName);
        using var activated = new ManualResetEventSlim(false);

        AssertTrue(primary.TryAcquirePrimary(), "Primary instance must acquire mutex");
        primary.StartListening(() => activated.Set());

        AssertTrue(!secondary.TryAcquirePrimary(), "Secondary instance must be blocked by primary mutex");
        AssertTrue(secondary.SignalExistingPrimary(), "Secondary instance must signal existing primary wake event");
        AssertTrue(activated.Wait(TimeSpan.FromSeconds(2)), "Primary listener must receive wake signal within 2s");
    }

    private static async Task TestProcessCleanerRunningAppAndSquirrelStubAsync()
    {
        var t0 = DateTime.UtcNow.AddMinutes(-5);
        var runtime = new FakeProcessRuntime(selfPid: 9999);
        var cleaner = new ProcessCleaner(
            runtime,
            new ProcessTracker(),
            userLocalAppData: @"C:\Users\TestUser\AppData\Local",
            userProfile: @"C:\Users\TestUser");

        // 1. Squirrel stub launcher ↔ versioned app-x.y.z exe + owned conhost.exe + unrelated conhost.exe
        runtime.Add(601, 1, "Gemini.exe", @"C:\Users\TestUser\AppData\Local\Google\Gemini\app-1.2.3\Gemini.exe", "", t0);
        runtime.Add(602, 601, "GeminiConnector.exe", @"C:\Users\TestUser\AppData\Local\Google\Gemini\app-1.2.3\GeminiConnector.exe", "", t0);
        runtime.Add(603, 602, "conhost.exe", @"C:\Windows\System32\conhost.exe", "", t0);
        runtime.Add(699, 500, "conhost.exe", @"C:\Windows\System32\conhost.exe", "", t0);

        var geminiEntry = new AppEntry
        {
            Id = "app-gemini-stub",
            Name = "Gemini",
            Kind = AppEntryKind.Shortcut,
            ResolvedPath = @"C:\Users\TestUser\AppData\Local\Google\Gemini\Gemini.exe"
        };

        var geminiPreview = cleaner.PreviewKillForApp(geminiEntry);
        AssertEqual(ProcessQueryStatus.Complete, geminiPreview.QueryStatus, "Gemini preview failed");
        AssertEqual(0, geminiPreview.Skipped.Count, "Owned conhost descendant must not cause Skipped entries");
        AssertTrue(geminiPreview.Targets.Select(t => t.Pid).SequenceEqual(new[] { 603, 602, 601 }),
            $"Expected Gemini targets [603,602,601], got [{string.Join(",", geminiPreview.Targets.Select(t => t.Pid))}]");

        var geminiReport = await cleaner.ExecuteKillAsync(geminiPreview, gracefulWaitMs: 0);
        AssertEqual(0, geminiReport.FailedCount, "Gemini kill failed count must be 0");
        AssertEqual(0, geminiReport.SkippedCount, "Gemini kill skipped count must be 0");
        AssertTrue(!runtime.IsAlive(601) && !runtime.IsAlive(602) && !runtime.IsAlive(603), "Gemini tree [603,602,601] must be killed");
        AssertTrue(runtime.IsAlive(699), "Unrelated conhost.exe 699 MUST stay alive");

        // 2. Running Electron app with owned node.exe + conhost.exe + harmless post-preview helper
        runtime.Add(701, 1, "ChatGPT.exe", @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1212.5370.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe", "", t0);
        runtime.Add(702, 701, "node.exe", @"C:\Users\TestUser\.cache\codex\node.exe", "", t0);
        runtime.Add(703, 701, "conhost.exe", @"C:\Windows\System32\conhost.exe", "", t0);

        var chatGptEntry = new AppEntry
        {
            Id = "app-chatgpt-owned",
            Name = "Codex",
            Kind = AppEntryKind.Executable,
            ResolvedPath = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1212.5370.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe"
        };

        var chatPreview = cleaner.PreviewKillForApp(chatGptEntry);
        AssertEqual(0, chatPreview.Skipped.Count, "Owned node/conhost must not poison ChatGPT.exe");
        runtime.Add(704, 701, "crashpad_handler.exe", @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1212.5370.0_x64__2p2nqsd0c76g0\app\crashpad_handler.exe", "", DateTime.UtcNow);
        var chatReport = await cleaner.ExecuteKillAsync(chatPreview, gracefulWaitMs: 0);
        AssertEqual(0, chatReport.FailedCount, "ChatGPT kill failed count must be 0");
        AssertTrue(!runtime.IsAlive(701) && !runtime.IsAlive(702) && !runtime.IsAlive(703),
            "ChatGPT.exe and owned node/conhost must be killed even when a harmless helper spawned after preview");

        // 3. Post-preview protected descendant (Claude.exe) MUST still block killing parent
        runtime.Add(801, 1, "SampleApp.exe", @"C:\Apps\Sample\SampleApp.exe", "", t0);
        var sampleEntry = new AppEntry
        {
            Id = "app-sample-guard",
            Name = "SampleApp",
            Kind = AppEntryKind.Executable,
            ResolvedPath = @"C:\Apps\Sample\SampleApp.exe"
        };
        var samplePreview = cleaner.PreviewKillForApp(sampleEntry);
        runtime.Add(802, 801, "Claude.exe", @"C:\Program Files\WindowsApps\Claude_1.0_x64__abc\app\Claude.exe", "", DateTime.UtcNow);
        var sampleReport = await cleaner.ExecuteKillAsync(samplePreview, gracefulWaitMs: 0);
        AssertTrue(sampleReport.SkippedCount >= 1, "Newly spawned protected Claude.exe must block parent termination");
        AssertTrue(runtime.IsAlive(801) && runtime.IsAlive(802), "Both parent 801 and protected 802 MUST stay alive");

        // 4. Numeric versioned subdirectory matching
        AssertTrue(ProcessCleaner.MatchesAppExecutable(@"D:\Apps\Video\Video.exe", @"D:\Apps\Video\11.195.4346.0\Video.exe"),
            "Numeric versioned subdir exe must match stub exe");
        AssertTrue(!ProcessCleaner.MatchesAppExecutable(@"D:\Apps\Video\Video.exe", @"D:\Apps\Video\11.195.4346.0\Other.exe"),
            "Mismatched exe filename in versioned subdir must not match");
    }

    private static async Task TestProfileIsolationAsync()
    {
        // 1. Last-wins --user-data-dir extraction
        var dualDirArgs = "--user-data-dir=\"C:\\Profiles\\First\" --flag --user-data-dir C:\\Profiles\\Second";
        AssertEqual(@"C:\Profiles\Second", ArgumentCleaner.TryExtractUserDataDir(dualDirArgs),
            "TryExtractUserDataDir must return the last --user-data-dir (Chromium last-wins semantics)");

        // 2. ReplaceOrAppendUserDataDir replaces both '=' and space-separated forms while keeping custom flags
        var replaced = ArgumentCleaner.ReplaceOrAppendUserDataDir(
            "--user-data-dir=\"C:\\Old\\Profile\" --user-data-dir C:\\Older\\Profile --remote-debugging-port=58321 --no-first-run",
            @"C:\New\Edge-7898",
            includeBrowserHygieneFlags: true);
        AssertEqual(@"C:\New\Edge-7898", ArgumentCleaner.TryExtractUserDataDir(replaced), "Replaced dir mismatch");
        AssertTrue(replaced.Contains("--remote-debugging-port=58321", StringComparison.OrdinalIgnoreCase), "Custom debug flag must be preserved");
        AssertTrue(replaced.Contains("--no-default-browser-check", StringComparison.OrdinalIgnoreCase) &&
                   replaced.Contains("--disable-background-mode", StringComparison.OrdinalIgnoreCase),
            "Browser hygiene flags should be added");
        var noFirstRunCount = ArgumentCleaner.Tokenize(replaced).Count(t => t.Equals("--no-first-run", StringComparison.OrdinalIgnoreCase));
        AssertEqual(1, noFirstRunCount, "--no-first-run must not be duplicated");
        var dirSwitchCount = ArgumentCleaner.Tokenize(replaced).Count(t => t.StartsWith("--user-data-dir", StringComparison.OrdinalIgnoreCase));
        AssertEqual(1, dirSwitchCount, "Only one --user-data-dir switch must remain after replacement");

        // 3. BuildIsolatedProfilePath naming & collision handling
        var root = Path.Combine(Path.GetTempPath(), $"aegdivina_prof_{Guid.NewGuid():N}");
        var route7898 = new RouteNode { Id = "r-7898", Name = "Clash", Scheme = "http", Host = "127.0.0.1", Port = 7898 };
        var routeDirect = RouteNode.CreateDirect();
        var edgeExe = @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe";

        var p1 = ArgumentCleaner.BuildIsolatedProfilePath("Edge", edgeExe, route7898, Array.Empty<string>(), root);
        AssertEqual(Path.Combine(root, "Edge-7898"), p1, "Expected Edge-7898 profile path");

        var pDirect = ArgumentCleaner.BuildIsolatedProfilePath("Edge", edgeExe, routeDirect, new[] { p1 }, root);
        AssertEqual(Path.Combine(root, "Edge-Direct"), pDirect, "Expected Edge-Direct profile path");

        var p2 = ArgumentCleaner.BuildIsolatedProfilePath("Edge", edgeExe, route7898, new[] { p1 }, root);
        AssertEqual(Path.Combine(root, "Edge-7898-2"), p2, "Colliding Edge-7898 should increment suffix to -2");

        // 4. AppLaunchService deduplicates conflicting base --user-data-dir when ExtraArguments specifies an override
        var tempDir = Path.Combine(Path.GetTempPath(), $"aegdivina_launch_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var fakeExe = Path.Combine(tempDir, "msedge.exe");
            File.WriteAllText(fakeExe, "stub");

            var starter = new FakeProcessStarter();
            var runtime = new FakeProcessRuntime(selfPid: 9999);
            var service = new AppLaunchService(new AppPathResolver(), runtime, new ProcessTracker(), starter);

            var entry = new AppEntry
            {
                Id = "edge-override",
                Name = "Edge Override",
                Kind = AppEntryKind.Executable,
                ResolvedPath = fakeExe,
                BaseArguments = "--user-data-dir=\"C:\\Profiles\\Old\" --no-first-run",
                ExtraArguments = "--user-data-dir=\"C:\\Profiles\\New\"",
                DefaultRouteId = RouteNode.DirectRouteId,
                IsChromiumLike = true
            };

            var launch = await service.LaunchAsync(entry, RouteNode.CreateDirect(), allowIfAlreadyRunning: true);
            AssertEqual(LaunchStatus.Started, launch.Status, $"Launch failed: {launch.Message}");
            AssertEqual(1, starter.Calls.Count, "Expected single StartExecutable call");
            var passedArgs = starter.Calls[0].Args;
            var passedDirTokens = passedArgs.Where(a => a.StartsWith("--user-data-dir", StringComparison.OrdinalIgnoreCase)).ToList();
            AssertEqual(1, passedDirTokens.Count, "Launch args must contain strictly one --user-data-dir");
            AssertEqual("--user-data-dir=C:\\Profiles\\New", passedDirTokens[0], "ExtraArguments --user-data-dir must override BaseArguments");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void TestDetectChromiumInStubs()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"aegdivina_stub_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1. Generic Squirrel Electron stub must be detected as Chromium-like
            var sampleRoot = Path.Combine(tempRoot, "SampleElectron");
            var sampleApp = Path.Combine(sampleRoot, "app-1.29.2");
            Directory.CreateDirectory(sampleApp);
            var sampleStubExe = Path.Combine(sampleRoot, "SampleElectron.exe");
            File.WriteAllText(sampleStubExe, "stub");
            File.WriteAllText(Path.Combine(sampleApp, "SampleElectron.exe"), "app");
            File.WriteAllText(Path.Combine(sampleApp, "resources.pak"), "pak");

            var resolver = new AppPathResolver();
            AssertTrue(resolver.DetectChromiumLike(sampleStubExe), "Generic Squirrel Electron stub must be detected as Chromium-like");
            var imported = resolver.ImportDroppedFile(sampleStubExe);
            AssertTrue(imported.Success && imported.Entry is not null, "Importing Squirrel stub should succeed");
            AssertTrue(imported.Entry!.IsChromiumLike, "Imported Squirrel stub Entry.IsChromiumLike must be true");

            // 2. Gemini.exe explicitly refuses --proxy-server on its command line, so DetectChromiumLike MUST return false
            var geminiRoot = Path.Combine(tempRoot, "Gemini");
            var geminiApp = Path.Combine(geminiRoot, "app-1.29.2");
            Directory.CreateDirectory(geminiApp);
            var geminiStubExe = Path.Combine(geminiRoot, "Gemini.exe");
            File.WriteAllText(geminiStubExe, "stub");
            File.WriteAllText(Path.Combine(geminiApp, "Gemini.exe"), "app");
            File.WriteAllText(Path.Combine(geminiApp, "resources.pak"), "pak");
            AssertTrue(!resolver.DetectChromiumLike(geminiStubExe), "Gemini.exe must be excluded from --proxy-server injection");
            var importedGemini = resolver.ImportDroppedFile(geminiStubExe);
            AssertTrue(importedGemini.Success && importedGemini.Entry is not null && !importedGemini.Entry.IsChromiumLike,
                "Imported Gemini.exe Entry.IsChromiumLike must be false");

            // 3. Plain non-Chromium stub with no markers must remain false
            var plainRoot = Path.Combine(tempRoot, "Plain");
            var plainApp = Path.Combine(plainRoot, "app-1.0.0");
            Directory.CreateDirectory(plainApp);
            var plainStub = Path.Combine(plainRoot, "Plain.exe");
            File.WriteAllText(plainStub, "stub");
            File.WriteAllText(Path.Combine(plainApp, "Plain.exe"), "app");
            AssertTrue(!resolver.DetectChromiumLike(plainStub), "Non-Chromium stub without markers must return false");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class FakeProcessStarter : IProcessStarter
    {
        public int StartCount => Calls.Count;
        public List<(string FileName, IReadOnlyList<string> Args, string WorkDir, IDictionary<string, string> Env)> Calls { get; } = new();

        public StartedProcessInfo StartExecutable(string fileName, IReadOnlyList<string> argumentList, string workingDirectory, IDictionary<string, string> environment)
        {
            Calls.Add((fileName, argumentList.ToList(), workingDirectory, new Dictionary<string, string>(environment, StringComparer.OrdinalIgnoreCase)));
            return new StartedProcessInfo(10000 + Calls.Count, DateTime.UtcNow);
        }

        public StartedProcessInfo StartBatchScript(string scriptPath, IReadOnlyList<string> validatedArgs, string workingDirectory, IDictionary<string, string> environment)
        {
            Calls.Add((scriptPath, validatedArgs.ToList(), workingDirectory, new Dictionary<string, string>(environment, StringComparer.OrdinalIgnoreCase)));
            return new StartedProcessInfo(20000 + Calls.Count, DateTime.UtcNow);
        }
    }

    private sealed class FakeProcessRuntime : IProcessRuntime
    {
        private readonly Dictionary<int, ProcessSnapshot> _procs = new();

        public int CurrentProcessId { get; }
        public bool FailNextList { get; set; }
        public List<int> KilledSinglePids { get; } = new();

        public FakeProcessRuntime(int selfPid) => CurrentProcessId = selfPid;

        public void Add(int pid, int ppid, string name, string? exePath, string? cmdLine, DateTime startUtc)
        {
            _procs[pid] = new ProcessSnapshot(pid, ppid, name, exePath, cmdLine, startUtc);
        }

        public void Replace(int pid, int ppid, string name, string? exePath, string? cmdLine, DateTime startUtc)
        {
            _procs[pid] = new ProcessSnapshot(pid, ppid, name, exePath, cmdLine, startUtc);
        }

        public ProcessListResult ListProcesses(IEnumerable<string>? filterExeNames = null)
        {
            if (FailNextList)
                return new ProcessListResult(ProcessQueryStatus.Failed, Array.Empty<ProcessSnapshot>(), "Simulated CIM failure");

            if (filterExeNames is null)
                return new ProcessListResult(ProcessQueryStatus.Complete, _procs.Values.ToList());

            var set = filterExeNames.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return new ProcessListResult(ProcessQueryStatus.Complete, _procs.Values.Where(p => set.Contains(p.Name)).ToList());
        }

        public bool IsAlive(int pid, DateTime? expectedStartTimeUtc = null)
        {
            if (!_procs.TryGetValue(pid, out var snap))
                return false;

            if (expectedStartTimeUtc is { } expected)
            {
                if (snap.StartTimeUtc is null) return false;
                if (Math.Abs((snap.StartTimeUtc.Value - expected).TotalSeconds) > 2)
                    return false;
            }
            return true;
        }

        public bool TryGracefulClose(int pid, DateTime? expectedStartTimeUtc = null)
        {
            if (!IsAlive(pid, expectedStartTimeUtc))
                return false;

            if (pid == 101)
            {
                _procs.Remove(101);
                return true;
            }
            return false;
        }

        public bool TryKillSingle(int pid, DateTime? expectedStartTimeUtc = null, string? expectedExecutablePath = null)
        {
            if (!IsAlive(pid, expectedStartTimeUtc))
                return false;

            var snap = _procs[pid];
            if (!string.IsNullOrWhiteSpace(expectedExecutablePath) &&
                !string.Equals(snap.ExecutablePath, expectedExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            KilledSinglePids.Add(pid);
            _procs.Remove(pid);
            return true;
        }
    }
}
