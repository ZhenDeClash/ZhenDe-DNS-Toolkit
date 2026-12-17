<div align="center">

<img src="ZhenDeDnsBench/Assets/app_logo.png" width="96" height="96" alt="贞德DNS测速工具" />

<h1>贞德DNS测速工具</h1>

<p><strong>Windows 10 / 11 原生本机网卡绑定 DNS 全协议测速 · 污染诊断 · 断网一键修复</strong></p>

<p>
  <a href="https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit/releases/latest">
    <img src="https://img.shields.io/github/v/release/ZhenDeClash/ZhenDe-DNS-Toolkit?style=flat-square&color=0067C0&label=Release" alt="Latest Release" />
  </a>
  <a href="https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit/releases">
    <img src="https://img.shields.io/github/downloads/ZhenDeClash/ZhenDe-DNS-Toolkit/total?style=flat-square&color=15803D&label=Downloads" alt="Downloads" />
  </a>
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20x64-0078D4?style=flat-square" alt="Windows 10/11 x64" />
  <img src="https://img.shields.io/badge/.NET-8.0%20WPF-512BD4?style=flat-square" alt=".NET 8.0 WPF" />
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-MIT-F59E0B?style=flat-square" alt="MIT License" />
  </a>
</p>

<p>
  <a href="#-快速下载">快速下载</a> ·
  <a href="#-核心功能亮点">核心功能</a> ·
  <a href="#-全协议测速支持">协议支持</a> ·
  <a href="#-断网检查与一键修复">断网修复</a> ·
  <a href="#-从源码构建">源码构建</a> ·
  <a href="#-常见问题">常见问题</a>
</p>

</div>

---

## ✨ 简介

**贞德DNS测速工具（ZhenDe DNS Bench）** 是一款专为 Windows 10 / 11 打造的轻量原生桌面工具。  
它不依赖第三方网络测速库，直接通过底层原生 Socket 绑定到你指定的本机网卡，完成 **UDP / TCP / DoH / DoT / DoQ** 全协议真实域名解析测速、**DNS 污染与抢答抓包诊断**、**16 项断网检查与一键修复**，以及**主/备 DNS 一键写入与快照回滚**。

> [!TIP]
> **零广告 · 零埋点 · 零后台常驻 · 纯离线内置 385 个 DNS 节点**  
> 日常打开和测速全程普通权限运行，仅在点击“应用 DNS”或“系统级网络修复”时按需触发 Windows 标准 UAC 授权。

---

## 📦 快速下载

前往 **[Releases 页面](https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit/releases/latest)** 获取最新版本（每次发版均附带 `SHA256SUMS.txt` 校验值）：

| 版本 | 体积 | 运行环境要求 | 适用人群 |
| :--- | :---: | :--- | :--- |
| **`ZhenDe-DNS-Bench-win-x64-lite.exe`**（轻量版） | ~1.5 MB | 需安装 [.NET 8 Desktop Runtime (x64)](https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe) | 追求极致小体积、已有 .NET 8 环境的电脑 |
| **`ZhenDe-DNS-Bench-win-x64-standalone.exe`**（独立免依赖版） | ~70 MB | **无任何依赖，双击即用** | 普通用户 / 新装系统 / 拷贝到 U 盘随身带 |

---

## 🚀 核心功能亮点

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>🧭 智能网卡识别与本机详情</h3>
      <ul>
        <li>基于 Windows 原生路由表（<code>GetBestInterface</code>）、网关与活跃度综合评分，自动置顶标注 <strong>推荐 · 当前主用</strong> 设备。</li>
        <li>默认隐藏已断开与纯虚拟机网卡，保留物理网卡与活跃 VPN，支持一键显示全部设备。</li>
        <li>实时展示型号、速率、Wi-Fi SSID、IPv4/IPv6、掩码、网关、MAC 及当前 DNS（区分 DHCP 自动 / 手动指定）。</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h3>⚡ 严格绑卡 · 385 节点全协议测速</h3>
      <ul>
        <li>底层强制绑定本地 IP 与 <code>IP_UNICAST_IF</code>，确保测速报文从指定网卡真实发出。</li>
        <li>离线内置 <strong>355 个</strong>全国各省电信/联通/移动与国内外公共节点 + <strong>30 个</strong>主流加密 DNS 节点。</li>
        <li>支持多域名轮询、多轮统计（平均/最小/最大延迟、丢包率）、可选 Ping 参考、延迟升降序与「仅看有效」过滤。</li>
      </ul>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🎯 主备 DNS 一键生效与快照回滚</h3>
      <ul>
        <li>行内一键点选 <strong>主 DNS / 备 DNS</strong>，或点 <strong>选最快 Top 2</strong> 自动填入（IPv4/IPv6 独立配置）。</li>
        <li>应用前自动保存修改前快照，支持随时 <strong>一键回滚</strong> 或 <strong>恢复 DHCP 自动获取</strong>。</li>
        <li>修改后自动执行 <code>ipconfig /flushdns</code> 刷新系统缓存，加密 DNS 支持一键复制配置地址。</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h3>🛡 污染诊断 · 断网修复 · 毛玻璃 UI</h3>
      <ul>
        <li>支持 <strong>NXDOMAIN 广告劫持探测</strong>、<strong>380ms UDP/53 抢答双包捕获</strong> 与 <strong>阿里/腾讯 DoH 加密基准比对</strong>。</li>
        <li>内置 <strong>16 项全面断网检查 + QUIC/DoQ 自检</strong>，支持安全一键修复与深度网络栈重置。</li>
        <li>Win11 原生 Acrylic / Win10 流畅 BlurBehind 毛玻璃，硬件加速平滑浅/深色切换，全矢量图标无方框。</li>
      </ul>
    </td>
  </tr>
</table>

---

## 🌐 全协议测速支持

| 协议 | 标准 | 端口 | 加密防污染 | Bootstrap DNS | 典型用途 |
| :--- | :--- | :---: | :---: | :---: | :--- |
| **UDP DNS** | RFC 1035 | `UDP 53` | ✗ | 不需要 | Windows 网卡默认 DNS、延迟基准对比 |
| **TCP DNS** | RFC 1035 | `TCP 53` | ✗ | 不需要 | 排查 UDP 丢包/限速、自定义端口测速 |
| **DoH** | RFC 8484 | `TCP 443` | ✓ (HTTPS) | ✓ 自动绑卡解析 | Win11 原生 DoH、浏览器、Clash / Mihomo |
| **DoT** | RFC 7858 | `TCP 853` | ✓ (TLS 1.3) | ✓ 自动绑卡解析 | 路由器、AdGuard Home、SmartDNS、Android 私人 DNS |
| **DoQ** | RFC 9250 | `UDP 853` | ✓ (QUIC) | ✓ 自动绑卡解析 | 新一代低延迟加密 DNS、现代代理内核与自建递归 |

> [!NOTE]
> 在顶部 **「设置」** 中可自由配置 **Bootstrap DNS**（默认 `223.5.5.5, 119.29.29.29`，可选优先使用当前网卡 DNS），用于纯净解析 DoH / DoT / DoQ 域名地址；自定义节点同时支持 `IPv4 / IPv6 / tcp:// / https:// / tls:// / quic://` 及 JSON 导入导出。

---

## 🩺 断网检查与一键修复

点击顶部 **「断网/DoQ诊断」** 即可一键执行 **16 项只读排查**，并对检出的异常提供 **单项修复** 与 **一键修复**：

| 检查模块 | 检查项目 | 支持自动修复 |
| :--- | :--- | :--- |
| **断网全面检查 (8项)** | 网络硬件配置、IP/掩码/网关/APIPA、DHCP 服务、DNS 服务与实测解析、HOSTS 劫持检测、Winsock/LSP 协议栈、IE 系统代理存活探测、系统与代理环境变量 | ✓ 关失效代理、清失效代理环境变量、启动停止服务、DHCP 续约、备份还原 HOSTS、重置异常 DNS、深度重置 Winsock/TCP-IP |
| **链路与 Bootstrap (4项)** | 默认网关延迟、IPv4 TCP/443 外网出口、IPv6 真实路由、Bootstrap DNS 健康度 | ✓ 刷新系统 DNS 缓存 + 导出诊断报告 |
| **QUIC / DoQ 自检 (4项)** | 系统 `msquic` 支持、TLS 1.3 / DoT (TCP 853)、国内 DoQ (阿里云)、海外 DoQ (AdGuard) | ✓ 自动判定系统支持度与跨境 UDP/853 通断 |

---

## 🛠 从源码构建

### 环境要求
- Windows 10 (1809+) 或 Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)

```powershell
# 克隆仓库
git clone https://github.com/ZhenDeClash/ZhenDe-DNS-Toolkit.git
cd ZhenDe-DNS-Toolkit

# 直接编译运行
dotnet run --project ZhenDeDnsBench\ZhenDeDnsBench.csproj -c Release

# 打包轻量单文件版（依赖 .NET 8 Desktop Runtime，约 1.5 MB）
dotnet publish ZhenDeDnsBench\ZhenDeDnsBench.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:DebugSymbols=false -p:DebugType=None -o dist\lite

# 打包独立免依赖单文件版（内置运行库，开箱即用）
dotnet publish ZhenDeDnsBench\ZhenDeDnsBench.csproj -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugSymbols=false -p:DebugType=None -o dist\standalone
```

<details>
<summary>📂 <strong>点击展开查看项目目录结构</strong></summary>

```text
ZhenDe-DNS-Toolkit/
├── .github/workflows/release.yml       # GitHub Actions 自动编译与 Release 发布
├── ZhenDeDnsBench/
│   ├── Assets/                         # 多尺寸应用图标与 Logo
│   ├── Converters/                     # 延迟分级与污染状态转换器
│   ├── Data/builtin_dns.json           # 离线内置 355 条国内/海外/省级运营商 DNS
│   ├── Models/                         # 节点、网卡、快照与配置数据模型
│   ├── Services/
│   │   ├── NetworkAdapterService.cs    # 原生路由表/WLAN/注册表网卡识别
│   │   ├── DnsPacketBuilder.cs         # RFC 1035 报文构造与解析（支持 IDN）
│   │   ├── BootstrapDnsResolver.cs     # 绑卡 Bootstrap DNS 解析器
│   │   ├── DnsBenchmarkService.cs      # UDP / TCP / DoH / DoT / DoQ 五协议引擎
│   │   ├── DnsPollutionService.cs      # NXDOMAIN 劫持 / 抢答双包 / DoH 诊断
│   │   ├── DnsApplyService.cs          # 按需 UAC 应用 DNS 与快照回滚
│   │   ├── NetworkDiagnosticsService.cs# 16 项断网检查与 QUIC/DoQ 自检
│   │   ├── NetworkRepairService.cs     # 安全一键修复与深度网络栈重置
│   │   └── ThemeService.cs             # Win10/11 毛玻璃与 GPU 渐变主题引擎
│   ├── Themes/FluentControls.xaml      # Fluent 控件样式库
│   ├── Views/                          # 自定义节点 / 设置 / 污染诊断 / 断网诊断弹窗
│   ├── MainWindow.xaml(.cs)            # 主界面
│   └── app.manifest                    # Win10/11 兼容与 PerMonitorV2 DPI 清单
├── LICENSE                             # MIT License
└── README.md
```

</details>

---

## ❓ 常见问题

<details>
<summary><strong>Q1：为什么全量测速时，全国很多外省运营商 DNS 显示“超时”？</strong></summary>

国内各省电信/联通/移动的递归 DNS 通常开启了防 DNS 放大攻击的 ACL 策略，仅允许**本省本网**宽带访问 UDP/53，对跨省请求会直接丢弃（即使 ICMP Ping 能通也无法为你解析域名）。本软件采用与 DNS Jumper 相同的**真实 DNS 解析测速**，可勾选工具栏 **「仅看有效」** 直接筛选出当前网络真正可用且最快的 DNS。

</details>

<details>
<summary><strong>Q2：网卡已经手动设置过 DNS，测速前需要恢复自动获取吗？</strong></summary>

**不需要。** 软件底层直接构造标准 DNS 报文点对点发往每个目标服务器，完全绕过 Windows 系统当前 DNS 配置与本地缓存，测速结果不受已设 DNS 影响。

</details>

<details>
<summary><strong>Q3：为什么首次运行可能弹出 Windows SmartScreen 或杀软提示？</strong></summary>

本项目完全开源且无任何加壳混淆，但未购买商业代码签名证书，新版本 `.exe` 在陌生电脑首次运行时可能触发 SmartScreen（点「更多信息 → 仍要运行」即可）；点击「应用到当前网卡」或「网络修复」时，杀毒软件主动防御也可能提示确认修改网络配置，允许即可。

</details>

---

## 📄 开源协议

本项目基于 **[MIT License](LICENSE)** 开源，欢迎 Star、Issue 与 Pull Request！
