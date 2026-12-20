<p align="left">
  <img src="./docs/assets/aegis-divina-icon.png" alt="Aegis Divina" width="72" />
</p>

# Aegis Divina

Windows 多 VPN 端口与直连应用启动器（`.NET 8 WPF` · `Windows x64` · 零第三方 NuGet 依赖 · 单文件离线运行 · MIT License）。

---

## 一、项目定位与解决的痛点

在多代理客户端（Clash Verge / Mihomo / v2rayN / Sing-box 等）并存的 Windows 桌面环境中，经常会遇到以下问题：

- **快捷方式代理失效**：应用自动升级更换版本目录（MSIX `WindowsApps`、Squirrel `app-x.y.z`）或 `.lnk` 目标变动后，原本手写的 `--proxy-server` 参数直接失效。
- **多应用需要不同出口或直连**：希望在不开启全局 TUN、不改动 Windows 系统代理/防火墙/DNS 的前提下，为不同应用单独指定不同的本地代理端口或显式直连。
- **脚本包装与伴随插件难跟踪**：通过 `.bat` / `.cmd` 拉起的程序往往看不到真实主程序 `.exe` 的运行状态，关闭重开启动器后也会丢失已启动进程的追踪记忆。
- **退出残留子进程**：某些桌面应用或 CLI 后台关闭窗口后仍有残留进程，重新挂代理或重启时容易冲突；但直接递归强杀进程树又容易误伤共享终端或本地 VPN 核心。

**Aegis Divina** 通过轻量级启动参数注入、子进程环境变量控制、路径自愈与安全进程树清理，在一个单文件桌面启动器中集中解决上述痛点。

---

## 二、核心特性

1. **多 VPN 端口管理与内置直连**
   - 默认提供 **直连 (Direct)** 与 **Clash Verge (`127.0.0.1:7897`)**，支持自由增删改多个自定义代理端口（`http` / `socks5h` / `socks5`）。
   - 启动前冻结当前线路快照并进行短超时 TCP 连通性探测；**代理端口不通或线路已失效时立即中止启动，绝不静默回退为直连**。

2. **分区图标启动台、跨区拖拽与升级路径自愈**
   - 右侧切分为可拖放调整比例的 **多端口代理区**（按端口独立分区）与 **直连区 (`Direct`)**，无需固定投放框，直接将 `.exe`、`.lnk`、`.bat`、`.cmd` 拖入目标分区即可生效；支持同区拖动排序与跨区拖动切换代理端口或直连。
   - **极简图标交互**：主界面仅显示应用图标、名称与右上角运行状态绿点；**双击图标直接启动**，**右键图标弹出 `打开` / `编辑` / `一键隔离配置目录` / `Kill 进程` / `移除` 菜单**，完整路径、类型与参数统一收进编辑弹窗并自动去重。
   - 优先解析 `.lnk` 更新同步最新目标路径与 `--user-data-dir` 等自定义用户参数，并结构化剥离冲突的旧代理参数（代理开关缺少取值时报错中止，绝不吞掉后续参数）。
   - 支持基于发布者校验的微软商店 `WindowsApps`（MSIX）与 Squirrel `app-x.y.z` 语义版本目录升级自愈；遇到不确定同名候选时拒绝猜测，要求人工确认。

3. **精准代理与直连注入**
   - **代理线路**：为 Chromium / Electron 应用附加 `--proxy-server=...`，并向子进程注入 `HTTP_PROXY` / `HTTPS_PROXY` / `ALL_PROXY` / `NO_PROXY`。使用 `socks5h://` 时，Rust/CLI 子进程保留 `socks5h://` 实现远端解析 DNS，Chromium 应用侧自动映射为兼容的 `socks5://`。
   - **直连线路**：为 Chromium / Electron 应用附加 `--no-proxy-server`，并清空子进程的 `HTTP_PROXY` / `HTTPS_PROXY` / `ALL_PROXY` / `NO_PROXY`。

4. **`.bat` / `.cmd` 真实主程序识别与跨重启运行态持久化**
   - 拖入 `.bat` / `.cmd` 脚本时，内置 `ScriptTargetDetector` 会解析 `%~dp0`、环境变量与 `set "VAR=..."` 赋值，过滤共享运行时（`cmd.exe`、`powershell.exe`、`node.exe` 等）与受保护目标，自动定位真实主程序 `.exe`（也支持在 `⚙ 编辑` 窗口手动指定或点击 `自动识别`）。
   - 本地持久化 `%LOCALAPPDATA%\AegisDivina\runtime-state.json`（通过进程创建时间 `StartTimeUtc` 校验防止 PID 复用误判），关闭并重开 Aegis Divina 后仍能识别运行中的托管进程与脚本入口。

5. **调试端口与伴随脚本编排**
   - 在 `⚙ 编辑` 窗口点击 `✨ 填入 CDP 调试端口参数` 可一键添加 `--remote-debugging-port=58321`，并可配置伴随启动脚本与伴随延迟（ms）。
   - 真实汇报启动状态，明确区分完整启动与伴随脚本/调试端口部分成功状态。

6. **安全清理（`Kill 残留` / `All Kills`）**
   - 单应用 `Kill 残留` 与带二次确认的 `All Kills` 均在预览与执行前绑定并复核 **PID + 启动时间 (`StartTimeUtc`) + 映像路径**。
   - **绝不调用盲目递归终止整棵进程树**；按叶到根单进程逐个结束，一旦检测到子树中包含受保护进程、共享非托管运行时或不可核验后代，自动跳过整个危险祖先分支。

7. **单实例防重开、托盘最小化与三套实时切换主题**
   - 启用用户会话级单实例保护（`SingleInstanceChannel`）：再次运行 `AegisDivina.exe` 时自动唤起并前置已运行的主界面（包括隐藏在托盘或后台时），不再产生重复窗口。
   - 窗口最小化时自动收纳到 Windows 系统托盘，托盘右键菜单仅保留简洁的 **`显示界面`、`All Kills`、`退出`** 三项（双击托盘图标也可还原）。
   - 顶栏提供 **暗夜系 / 明亮系 / 护眼系** 下拉实时切换并自动持久化到配置；暗夜系适配深色窗口底与原生 DWM 暗色标题栏，浅色与护眼主按钮采用柔和浅底深字配色，避免强对比刺眼感。

---

## 三、快速上手：添加 Clash Verge 及其他 VPN 端口

启动 Aegis Divina 后，左侧「出口线路管理」默认已包含两条线路：
- **`直连 (Direct)`**：强制附加直连参数并清空代理环境变量
- **`Clash Verge (127.0.0.1:7897)`**：默认 HTTP 本地代理预设

### 添加其他 VPN 客户端端口

1. 点击左侧栏右上角 **`+ 添加端口`**。
2. 在弹窗上方可直接点击以下 5 个常用一键预设快速填表，或手动输入任意主机、端口与协议：

| 常见 VPN / 代理客户端 | 窗口预设按钮 | 默认主机与端口 | 协议 | 说明 |
| --- | --- | --- | --- | --- |
| Clash Verge / Clash Meta | `Clash Verge (7897)` | `127.0.0.1:7897` | `http` | 适合大多数 Chromium、桌面端与命令行 |
| Clash for Windows / 经典 Clash | `Clash (7890)` | `127.0.0.1:7890` | `http` | 经典 Mixed HTTP 入站端口 |
| 其他自定义 Mixed 端口（如 Mihomo / Sing-box） | `混合端口 (7899)` | `127.0.0.1:7899` | `http` | 若实际软件监听其他端口，直接修改「端口」框即可 |
| v2rayN / Xray / NekoBox（SOCKS） | `v2rayN (10808·socks5h)` | `127.0.0.1:10808` | `socks5h` | CLI/Rust 子进程走 `socks5h://` 远端解析 DNS，Chromium 自动转 `socks5://` |
| v2rayN / Xray / NekoBox（HTTP） | `v2rayN (10809)` | `127.0.0.1:10809` | `http` | 本地 HTTP 入站端口 |

3. 点击 **`保存线路`** 后，程序会自动探测端口连通性（绿色显示延迟毫秒，红色表示未启动代理或端口不可达）。
4. **设默认与跨区切换**：
   - 点击线路卡片的 **`设默认`**，可标记当前默认线路（从分区外空白处拖入文件时优先落入该线路）；
   - 直接把桌面或资源管理器里的程序拖进目标端口卡片或底部 **直连区** 即可绑定生效，也可点击分区右上角 **`+`** 浏览添加；
   - 将应用图标在同区内拖动可调整排列顺序，在各端口分区与直连区之间互相拖动即可实时切换连接方式（若应用已在运行，下次重启或 `Kill 残留` 后生效）。

---

## 四、进阶用法

### 1. 拖入 `.bat` / `.cmd` 并关联真实主程序
- 拖入批处理包装脚本后，Aegis Divina 会自动扫描脚本中调用的非系统 `.exe` 目标，并将其填入「关联真实主程序」。
- 如脚本嵌套较复杂或同时引用多个工具，可右键该应用图标 → **`⚙ 编辑`** → 在「关联真实主程序」栏点击 **`自动识别`** 或 **`浏览...`** 手动绑定。

### 2. 同浏览器多端口 / 直连双开（一键隔离配置目录）
- Chromium / Edge 默认按 `--user-data-dir` 区分实例；如果把同一浏览器拖到多个端口或直连区且共用同一个目录，后启动的窗口会继承先启动实例的出口 IP。
- 右键浏览器图标点击 **`🗂 一键隔离配置目录`**（或在 **`⚙ 编辑`** 弹窗顶部点击同按钮），Aegis Divina 会自动分配独立目录（如 `%LOCALAPPDATA%\AegisDivina\Profiles\Edge-7898`）并解绑原 `.lnk` 同步防止回退，从而支持多端口与直连同时运行互不串线。

### 3. 配置调试端口与伴随插件脚本
- 右键应用图标打开 **`⚙ 编辑`**（弹窗内自动按类型隐藏冗余字段：普通 `.exe` / `.bat` 仅显示单个合并去重的参数栏，仅 `.bat`/`.cmd` 显示「关联真实主程序」）：
  - 点击顶部 **`✨ CDP 调试端口`** 可一键填入 `--remote-debugging-port=58321`（如已包含则不会重复插入）。
  - 在「伴随启动脚本」与「伴随延迟 (ms)」中可挂载辅助脚本，并在主程序启动后自动触发。

### 4. 安全清理进程残留
- **单应用清理**：右键应用图标 → **`☠ Kill 进程`**，先弹出 `KillConfirmDialog` 预览所有待结束的 PID 与映像路径，确认后按叶到根终止。
- **全局清理**：点击主界面右上角或系统托盘右键菜单的 **`All Kills`**，对所有托管应用执行汇总预览与二次确认清理；受保护核心进程与含危险后代的父进程会被自动跳过并在结果中明确列出原因。

### 5. 本地私有保护扩展（不入库配置）
如果本机有私有保留端口或额外客户端不希望被纳入代理列表、端口探测或进程清理，可直接编辑本机配置 `%LOCALAPPDATA%\AegisDivina\config.json`（该目录完全位于本地用户配置下，不会被 Git 提交）：

```json
{
  "extraProtectedPorts": [19001, 19002],
  "extraProtectedExecutables": ["my-private-guard.exe"]
}
```

保存后重新打开 Aegis Divina 即生效。

---

## 五、安全边界与不做什么

- **不内置、不接管系统网络栈**：不内置代理内核、不开 TUN、不做 WinDivert 驱动劫持或 DLL/进程注入，不修改 Windows 系统代理、防火墙规则、NRPT 或 DNS 设置。
- **直连作用域边界**：直连模式仅清除子进程代理环境变量并向 Chromium 类应用传入 `--no-proxy-server`，**无法覆盖外部系统级或驱动级强制分流工具**（如 Proxifier 全局规则）。关于与 Proxifier 协同的详细说明，请参阅 [docs/PROXIFIER_CODEX_GUIDE.md](./docs/PROXIFIER_CODEX_GUIDE.md)。
- **内置默认保护目标**（禁止纳管、禁止作为代理目标或清理，参见 [ProtectedTargetGuard.cs](./src/AegisDivina.Core/Security/ProtectedTargetGuard.cs)）：
  - 本地常见 VPN 内核与客户端：`mihomo.exe`、`verge-mihomo.exe`、`clash-verge.exe`、`clash-meta.exe`、`clash.exe`、`sing-box.exe`、`xray.exe`、`v2ray.exe`、`v2rayn.exe`、`flclash.exe`
  - 专用客户端：`claude.exe`（`Claude.exe`）及 `\WindowsApps\Claude_`、`\AnthropicClaude\`、`\Claude-Data\`
  - 启动器自身（`aegisdivina.exe`）与 Windows 关键系统进程（`system`、`csrss`、`lsass`、`dwm`、`explorer`、`svchost`、`codex-windows-sandbox-service` 等）
  - 共享运行时（`cmd.exe`、`powershell.exe`、`pwsh.exe`、`node.exe`、`python.exe`、`wt.exe`、`conhost.exe` 等）——除非可核验为 Aegis Divina 自身启动的受控子进程，否则绝不误杀用户正在使用的普通终端或脚本。

---

## 六、本地数据与日志路径

所有用户数据默认保存在本机 `%LOCALAPPDATA%\AegisDivina\`：
- `config.json`：出口线路列表、主题偏好（`dark` / `light` / `soft`）、本地私有保护扩展及托管应用列表
- `runtime-state.json`：跨重启保留的受控子进程追踪记录（含 `StartTimeUtc` 核验时间戳）
- `crash.log`：未捕获异常诊断日志

---

## 七、项目结构

```text
Aegis Divina/
├── AegisDivina.sln                 # 解决方案入口
├── Directory.Build.props           # 全局 .NET 8 / net8.0-windows 构建配置
├── LICENSE                         # MIT 开源协议
├── README.md
├── docs/
│   ├── HANDOFF.md                  # 架构设计与验收基线
│   ├── PROXIFIER_CODEX_GUIDE.md    # 与 Proxifier 及 CLI/Agent 共存说明
│   └── assets/
│       └── aegis-divina-icon.png   # 应用徽章图标预览图
├── scripts/
│   └── publish-singlefile.ps1      # Release 编译、测试、单文件发布与冒烟脚本
├── src/
│   ├── AegisDivina.Core/           # 零 NuGet 核心库（配置、路径自愈、端口探测、环境变量、安全清理）
│   └── AegisDivina.App/            # .NET 8 WPF + 系统托盘桌面端（含多分辨率 Assets/AegisDivina.ico）
└── tests/
    └── AegisDivina.Tests/          # 零第三方依赖离线单元测试套件（16 项核心用例）
```

---

## 八、从源码编译、测试与离线单文件打包

### 环境要求
- Windows 10 / 11（x64）
- `.NET 8 SDK`（支持 WPF `net8.0-windows`）

### 一键打包命令

在仓库根目录执行：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\publish-singlefile.ps1
```

该脚本会顺序执行以下步骤，任一环节失败即中止：
1. `dotnet build AegisDivina.sln -c Release`（验证 0 警告 0 错误）
2. 运行离线核心单元测试 `tests\AegisDivina.Tests\bin\Release\net8.0-windows\AegisDivina.Tests.exe`（16 项测试）
3. 发布自包含压缩单文件至 `artifacts\dist\AegisDivina.exe`，并生成校验文件 `artifacts\dist\AegisDivina.exe.sha256`
4. 执行实机无头渲染冒烟（`AegisDivina.exe --smoke-check`），依次验证嵌入式 `.ico` 图标资源加载、暗夜/明亮/护眼三套主题画刷与全部主窗体/弹窗模板渲染

---

## 九、常见问题（FAQ）

**1. 代理端口检测失败时，为什么程序不自动帮我切到直连？**
出于防泄漏与确定性原则：如果用户明确为一个应用指定了某个 VPN 端口，端口未就绪时悄悄回退直连会导致静默直连泄漏，因此设计上强制报错中止并保留原线路标记，提示先检查代理客户端状态。

**2. 放到「直连区」启动后，为什么部分请求还是走了代理？**
Aegis Divina 的直连仅清空子进程代理环境变量并附加 `--no-proxy-server`。如果本机启用了全局 Proxifier 强制分流规则、系统全局 TUN 或第三方驱动代理，底层网络栈仍会按外部规则接管连接，请检查外部分流软件的排除规则。

**3. 关掉 Aegis Divina 后再重新打开，之前启动的程序还能显示运行中并清理吗？**
可以。`ProcessTracker` 会将托管启动的进程及其精确启动时间保存到本机 `runtime-state.json`，重启 Aegis Divina 后会结合映像路径与 `StartTimeUtc` 重新比对系统当前进程（可识别普通 `.exe`、关联主程序的 `.bat` 以及带独立 `--user-data-dir` 的 Chromium 实例）。

**4. 拖入的 `.bat` 脚本内容比较特殊，没有自动识别出真实 `.exe` 怎么办？**
右键该应用图标 → **`⚙ 编辑`**，在「关联真实主程序（.exe）」输入框右侧点击 **`浏览...`** 手动选中实际拉起的 `.exe` 即可，保存后运行状态绿点和 `Kill 残留` 会立即改用该真实 `.exe`。

**5. 拖进代理端口区后，网页壳能联网，但原生登录 / Token 刷新仍直连超时怎么办？（含 Gemini App 特殊限制）**
部分应用的原生子模块（例如内置 C++ / `libcurl` 的组件）会在代码里显式设置 `CURLOPT_NOPROXY = "*"`，优先级高于 `HTTP_PROXY` / `HTTPS_PROXY` / `ALL_PROXY` 环境变量，导致 Aegis Divina 注入的代理环境变量被忽略。
此外，**Google Gemini App** 自身还会执行启动参数安全校验，**直接拒绝接收 `--proxy-server`**（Aegis Divina 已自动为 `Gemini.exe` 保持不注入 `--proxy-server`）。
因此，在不开 TUN 的环境下让 **Google Gemini App** 正常联网登录，需要同时满足：
1. 开启 **Windows 系统代理** 并指向你的本地代理端口（其内置网页壳会随系统代理联网；直连区带 `--no-proxy-server` 的浏览器不受影响）；
2. 在终端开启原生模块代理开关 `EnableProxyResolver = 1`，然后回到 Aegis Divina 右键 **`Kill 进程`** 再重新启动：

```powershell
New-Item -Path 'HKCU:\Software\Google\GeminiApp' -Force | Out-Null
New-ItemProperty -Path 'HKCU:\Software\Google\GeminiApp' -Name 'EnableProxyResolver' -Value 1 -PropertyType DWord -Force
```

> 若不想开启 Windows 系统代理，也可改用驱动级/系统级分流工具（如 Proxifier）单独将 `Gemini.exe` 指向本地代理端口，或开启 TUN。Aegis Divina 默认不自动修改 Windows 注册表或系统网络配置。

---

## 十、开源协议

本项目基于 [MIT License](./LICENSE) 开源。
