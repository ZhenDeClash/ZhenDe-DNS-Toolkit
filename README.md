<h1 align="center">
  <img src="docs/images/banner.webp" width="100%" alt="贞德 DNS 测速工具 · ZhenDe DNS Bench" />
</h1>

<p align="center">
  在 <strong>Windows 10 / 11 x64</strong> 上，用你选定的网卡查询常用域名，找出响应快、超时少的 DNS。
</p>

<p align="center">
  <a href="https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit/releases/latest/download/ZhenDe-DNS-Bench-win-x64-standalone.exe"><img src="docs/images/standalone.png" width="212" alt="下载独立版 EXE · 自带运行库 · 约 70 MB" /></a>
  <a href="https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit/releases/latest/download/ZhenDe-DNS-Bench-win-x64-lite.exe"><img src="docs/images/lite.png" width="212" alt="下载轻量版 EXE · 需要 .NET 8 桌面运行时" /></a>
</p>

<p align="center">
  <a href="#快速上手">快速上手</a> &nbsp;·&nbsp;
  <a href="#协议与节点">协议</a> &nbsp;·&nbsp;
  <a href="#网络诊断">诊断</a> &nbsp;·&nbsp;
  <a href="#常见问题">问答</a> &nbsp;·&nbsp;
  <a href="#源码构建">构建</a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/bench-dark.webp" />
  <img src="docs/images/bench-light.webp" width="100%" alt="主界面示例，已筛选国内公共 IPv4 节点，按平均延迟排序并填入主备 DNS，尚未应用" />
</picture>

<p align="center">
  <sub>网卡与测速数据均为示例 &nbsp; · &nbsp; <a href="docs/images/bench-light.webp">浅色原图</a> &nbsp; / &nbsp; <a href="docs/images/bench-dark.webp">深色原图</a></sub>
</p>

## <img src="docs/images/start.svg" width="36" align="absmiddle" alt="" />快速上手

[最新发布页](https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit/releases/latest) 提供两个版本，功能相同。

- **独立版**（约 70 MB）自带运行库，下载后双击即可。首次使用推荐选这版。
- **轻量版**（约 1.5 MB）适合已安装 [.NET 8 桌面运行时（x64）](https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe) 的电脑。

<details>
<summary>如何校验下载的文件？</summary>

在 [发布记录](https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit/releases) 中找到对应版本，下载 `SHA256SUMS.txt`。在下载目录打开 PowerShell，运行与你下载的版本对应的命令。

```powershell
# 独立版
Get-FileHash .\ZhenDe-DNS-Bench-win-x64-standalone.exe -Algorithm SHA256

# 轻量版
Get-FileHash .\ZhenDe-DNS-Bench-win-x64-lite.exe -Algorithm SHA256
```

将输出的 `Hash` 与校验文件中同名 EXE 的 SHA-256 值逐位比对。如果不一致，请勿运行该文件。

</details>

### 第一次测速

1. **选网卡。** 在「网络设备选择」中确认当前的 Wi-Fi 或以太网，留意「推荐 · 当前主用」标记。
2. **选节点。** 先选「IPv4」和「国内公共」，保留默认的 UDP，点击「开始测速」。
3. **看结果。** 测完后，列表按平均延迟从低到高排列。鼠标悬停在「状态」上可查看解析样例或失败原因。

**先看丢包率，再比平均延迟。** 默认每个节点测 3 轮。下例中，A 的平均延迟更低，B 则连续三次都成功。

| 测速示例 | 节点 A | 节点 B |
| :-- | --: | --: |
| 每轮 (ms) | 10、14、超时 | 14、15、16 |
| 平均延迟 | **12 ms** | 15 ms |
| 丢包率 | 33% | **0%** |

平均延迟只计成功的轮次，丢包率按失败轮次占比计算。勾选「仅看有效」后，**至少成功过一次的节点都会保留**。在「设置」里可以换成自己常用的域名，调整轮次、并发数和超时时间。

### 应用与恢复

在底部选择「配置 IPv4」或「配置 IPv6」，再点节点右侧的「主 DNS」和「备 DNS」。也可以点「选最快 Top 2」，让程序从当前列表中选出同一 IP 版本下最快的两个不同地址。它只按平均延迟排名，应用前记得检查丢包率。

> [!TIP]
> **测速和填入地址都不会更改系统设置。** 核对网卡、IP 版本和主备地址后，再点击「应用到当前网卡」。测速只需普通权限，修改 DNS 时 Windows 可能会请求管理员授权。

- **「回滚快照」** 恢复上一次保存的 DNS 设置。
- **「恢复自动获取」** 让网络自动分配 DNS。

应用 DNS 或恢复自动获取前，程序会保存当前设置。每张网卡的 IPv4、IPv6 各保留最近一份快照，最多记录两个地址。想找回之前手动填写的地址，请先回滚，以免覆盖旧快照。

## <img src="docs/images/nodes.svg" width="36" align="absmiddle" alt="" />协议与节点

内置 **385 条节点记录**，包括 [355 条常规 DNS 记录](ZhenDeDnsBench/Data/builtin_dns.json) 和 [30 条加密 DNS 记录](ZhenDeDnsBench/Services/DnsRepositoryService.cs)。选择「省级运营商」可以按省份和运营商筛选，也可以点「+ 自定义」添加地址。

| 协议 | 端口 | 自定义地址示例 |
| :-- | :-- | :-- |
| UDP | UDP 53 | `223.5.5.5` |
| TCP | TCP 53 | <code>tcp://<wbr>223.5.5.5:53</code> |
| DoH | TCP 443 | <code>https://<wbr>doh.pub/<wbr>dns-query</code> |
| DoT | TCP 853 | <code>tls://<wbr>dot.pub:853</code> |
| DoQ | UDP 853 | <code>quic://<wbr>dns.alidns.com<wbr>:853</code> |

**网卡的主备 DNS 栏只接受 IPv4 或 IPv6 地址。** 对于 DoH、DoT 和 DoQ，点击「复制加密地址」，再粘贴到支持相应协议的客户端中。

<details>
<summary>加密 DNS 的服务器域名由谁解析？</summary>

程序先用 Bootstrap DNS 查询服务器的 IP，默认使用 `223.5.5.5` 和 `119.29.29.29`。在「设置」里可以更改这个列表，或优先使用所选网卡的 IPv4 DNS。所有候选均失败时，程序会尝试系统解析。

</details>

## <img src="docs/images/diagnostics.svg" width="36" align="absmiddle" alt="" />网络诊断

### 只有某个网站打不开

打开「污染诊断」，输入域名，点击「开始诊断」。程序会对比当前网卡 DNS、多个 UDP 节点和阿里、腾讯的 DoH 结果。

- **同一域名返回不同 IP** 也可能与 CDN 调度有关。复测时，留意同一次查询是否收到了互相冲突的应答。
- **输错网址却跳转到广告页** 时，可点「不存在域名（测广告劫持）」，检查 DNS 是否给不存在的域名返回了 IP。

### 整机断网或 DoQ 超时

选好网卡，打开「断网/DoQ诊断」。程序会自动执行 **16 项只读检查**。

| 类别 | 项数 | 检查内容 |
| :-- | --: | :-- |
| 断网 | 8 | 网卡、IP 配置、DHCP、DNS、HOSTS、Winsock、系统代理、环境变量 |
| 链路 | 4 | 默认网关、IPv4 外网、IPv6 路由、Bootstrap DNS |
| 加密 | 4 | 系统 QUIC 支持、DoT 握手、国内和海外各一个 DoQ 节点 |

如果只有 DoQ 超时，先看系统是否支持 QUIC，再对比 DoT 和两个 DoQ 节点的结果，排查 UDP 853 连通性。

> [!WARNING]
> 先用「复制诊断报告」保留结果，再按需选择单项「修复」或「一键修复异常」。**深度重置网络栈**会重置 Winsock 和 TCP/IP，需要重启电脑才能完全生效。DNS 快照无法撤销这些系统级操作。

## <img src="docs/images/help.svg" width="36" align="absmiddle" alt="" />常见问题

<details>
<summary><strong>测速前需要把手动 DNS 改回自动获取吗？</strong></summary>

不需要。测试普通 DNS 时，程序通过所选网卡直接向目标 IP 发起查询。你可以先保留现有设置，比较结果后再决定是否更换。

</details>

<details>
<summary><strong>测速时会查询哪些域名？</strong></summary>

默认轮流查询 `www.baidu.com`、`www.qq.com`、`www.taobao.com` 的 A 记录。你可以在「设置」中修改列表，每行填一个域名。测速会把这些域名发给待测 DNS，建议只填写公开域名。

</details>

<details>
<summary><strong>为什么能 Ping 通，DNS 查询却超时？</strong></summary>

Ping 和域名查询使用不同的协议。有些运营商的 DNS 只接受特定网络的查询。可以先选本省和自己的运营商，再与「国内公共」节点对比。

</details>

<details>
<summary><strong>怎样把常用节点带到另一台电脑？</strong></summary>

先筛选出想保留的节点，点击「导出」保存当前列表为 JSON 文件。在另一台电脑点击「导入」，导入的节点会归入「自定义」。

设置、自定义节点和快照分别保存在 `%LOCALAPPDATA%\ZhenDeDnsBench\` 下的 `settings.json`、`custom_dns.json` 和 `snapshots.json`。

</details>

## <img src="docs/images/build.svg" width="36" align="absmiddle" alt="" />源码构建

在 Windows x64 上准备好 Git 和 [.NET 8 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)，然后在 PowerShell 中运行以下命令。

```powershell
git clone https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit.git
Set-Location ZhenDe-DNS-Toolkit
dotnet run --project ZhenDeDnsBench/ZhenDeDnsBench.csproj -c Release
```

<details>
<summary>打包轻量版和独立版</summary>

在仓库根目录执行。两种构建都生成单文件 `ZhenDeDnsBench.exe`，分别输出到 `dist/lite` 和 `dist/standalone`。

```powershell
$project = 'ZhenDeDnsBench/ZhenDeDnsBench.csproj'

# 轻量版
dotnet publish $project -c Release -r win-x64 --self-contained false `
  -p:DebugSymbols=false -p:DebugType=None -o dist/lite

# 独立版
dotnet publish $project -c Release -r win-x64 --self-contained true `
  -p:EnableCompressionInSingleFile=true -p:DebugSymbols=false -p:DebugType=None -o dist/standalone
```

[发布工作流](.github/workflows/release.yml) 会在上传前给两个文件分别加上 `-lite` 和 `-standalone` 标识，并生成 `SHA256SUMS.txt`。

</details>

---

<p align="center">
  <a href="LICENSE">MIT 许可证</a> &nbsp; · &nbsp;
  <a href="https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit/issues">反馈问题</a> &nbsp; · &nbsp;
  <a href="https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit/releases/latest">下载最新版</a>
</p>
