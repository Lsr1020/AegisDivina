# Codex Desktop 与 Proxifier 配合参考指南（通用脱敏版）

> **适用前提**：在未开启代理软件 TUN 模式时，如果某类应用的后台 Rust/CLI 子进程不完全遵从启动器注入的环境变量，可配合 Proxifier 按进程名接管。**注意：一旦在系统中启用了 Proxifier 强制分流规则，外部规则优先级高于启动器的「直连启动参数」**，后者无法在外部强制代理生效期间强行让该进程走直连。

## 1. 核心机制与进程特点

- **动态路径的后台进程**：以 `OpenAI.Codex` 桌面端为例，主程序 `ChatGPT.exe` 启动后会从用户目录 `<USERPROFILE>\AppData\Local\OpenAI\Codex\bin\<hash>\codex.exe` 拉起 `app-server` 与 `exec-server` 后台实例。
- **不要写死绝对路径**：`<hash>` 与 `WindowsApps` 版本号会随更新变化，Proxifier 规则必须按进程名匹配。
- **优先尝试启动器 `socks5h` 路由**：在 Aegis Divina 中使用支持 SOCKS5 远端 DNS 的本地端口（如 `socks5h://127.0.0.1:<PORT>`）时，子进程环境变量会保留 `socks5h://`，Chromium 主壳会自动收到兼容的 `socks5://`；仅当特定环境下子进程仍无法连通时，再辅以 Proxifier 规则。

## 2. 安全共存版 Proxifier 规则顺序参考

配置 Proxifier 时，必须保持以下优先级顺序，避免回环通信或本地 VPN 核心/受保护客户端流量被劫持：

```xml
<Options>
  <Resolve>
    <AutoModeDetection enabled="false" />
    <ViaProxy enabled="true" />
    <BlockNonATypes enabled="false" />
    <ExclusionList OnlyFromListMode="false">%ComputerName%; localhost; *.local</ExclusionList>
    <DnsUdpMode>0</DnsUdpMode>
  </Resolve>
  <ConnectionLoopDetection enabled="true" resolve="true" />
  <Udp mode="mode_bypass" />
  <ProcessServices enabled="true" />
  <HandleDirectConnections enabled="false" />
</Options>

<RuleList>
  <!-- 1. 本地回环最高优先级直连 -->
  <Rule enabled="true">
    <Name>1. Localhost Direct</Name>
    <Targets>localhost; 127.0.0.1; %ComputerName%; ::1</Targets>
    <Action type="Direct" />
  </Rule>

  <!-- 2. 保护本地 VPN 核心及受保护专用程序，绝不劫持其流量 -->
  <Rule enabled="true">
    <Name>2. Protect VPN Cores &amp; Dedicated Apps</Name>
    <Applications>mihomo.exe; verge-mihomo.exe; clash-verge.exe; sing-box.exe; xray.exe; v2rayn.exe; Claude.exe; claude.exe</Applications>
    <Action type="Direct" />
  </Rule>

  <!-- 3. 目标桌面端与后台出站进程 -->
  <Rule enabled="true">
    <Name>3. Codex Desktop &amp; Helpers</Name>
    <Applications>ChatGPT.exe; codex.exe; codex-exec-server.exe; extension-host.exe</Applications>
    <Action type="Proxy">100</Action> <!-- 指向本地 SOCKS5 代理端口，切勿填受保护保留端口 -->
  </Rule>

  <!-- 4. 其余本地 IPC/沙箱进程默认直连 -->
  <Rule enabled="true">
    <Name>4. Default</Name>
    <Action type="Direct" />
  </Rule>
</RuleList>
```

## 3. 只读状态排查命令（PowerShell）

```powershell
Get-CimInstance Win32_Process -Filter "Name = 'ChatGPT.exe' OR Name = 'codex.exe'" |
  Select-Object ProcessId, ParentProcessId, Name, ExecutablePath, CommandLine |
  Format-List
```
