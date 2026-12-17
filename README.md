<div align="center">

<img src="ZhenDeDnsBench/Assets/app_logo.png" width="88" height="88" alt="贞德DNS测速工具 Logo" />

# 贞德DNS测速工具 (ZhenDe DNS Bench)

**Windows 10 / 11 原生本机网卡绑定 DNS 全协议测速、污染诊断与断网修复工具**

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20x64-0078D4.svg)](https://github.com)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4.svg)](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)

</div>

---

## 核心特性

### 1. 本机网络设备智能识别与详情面板
- **自动锁定当前主用网卡**：结合 Windows 原生路由表（`GetBestInterface`）、默认网关与流量活跃度综合评分，自动置顶并标注「推荐 · 当前主用」。
- **干净设备筛选**：默认隐藏已断开网卡与纯虚拟机网卡（VMware / VirtualBox / Hyper-V / WSL 等），保留物理网卡与活跃 VPN，并提供「显示全部设备」开关。
- **本机网络基础信息**：实时显示网卡型号、连接状态/速率、Wi-Fi SSID（原生 `wlanapi.dll`）、IPv4/掩码、默认网关、MAC 地址、公网 IPv6 就绪状态及当前生效的 IPv4/IPv6 DNS（准确区分「自动获取 DHCP」与「手动指定」）。

### 2. 全协议真机绑卡测速（UDP / TCP / DoH / DoT / DoQ）
- **严格出口绑定**：所有测速 Socket 均绑定所选网卡本地 IP 与 `IP_UNICAST_IF` / `IPV6_UNICAST_IF`，准确测量指定网络设备的真实 DNS 响应延迟。
- **五大协议原生支持**（零第三方网络依赖，基于 `.NET 8` 原生协议栈）：
  - **UDP/53 & TCP/53**：355 个离线内置国内外公共及全国各省电信/联通/移动 IPv4 & IPv6 节点，支持工具栏一键切换 UDP/TCP 测速。
  - **DoH（RFC 8484）**：二进制 `application/dns-message` 直连测速（自动绕过系统 HTTP 代理避免干扰）。
  - **DoT（RFC 7858）**：基于 `SslStream` 的 TLS 1.3 / 853 端口测速。
  - **DoQ（RFC 9250）**：基于 `.NET 8` 原生 `System.Net.Quic`（`msquic`）的 QUIC / ALPN `doq` 测速。
- **内置 385 个离线节点**：355 个传统 IPv4/IPv6 节点 + 30 个国内外主流加密 DNS（阿里云、腾讯云 DNSPod、360、Cloudflare、Google、Quad9、AdGuard、NextDNS、ControlD、Mullvad 等），支持全协议自定义节点增删改及 JSON 导入/导出。
- **Bootstrap DNS 设置**：在「设置」中可自由配置 Bootstrap IPv4 DNS 列表，为 DoH / DoT / DoQ 域名地址提供纯净绑卡前置解析。

### 3. 主 / 备 DNS 一键配置与安全回滚
- 支持按延迟由低到高 / 由高到低排序、「仅看有效」一键过滤、行内快捷点选 **主 DNS / 备 DNS** 或点击 **「选最快 Top 2」** 自动填入。
- **普通权限启动，按需 UAC 提权**：日常查看与测速不弹 UAC；仅在点击「应用到当前网卡」「恢复自动获取」「回滚快照」时按需提权通过 Windows 原生 `netsh` 与 `ipconfig /flushdns` 生效，且修改前自动备份原配置快照。

### 4. DNS 污染 / 劫持检测与单域名深度诊断
- **测速内嵌检测**：可选开启「污染检测」，对有效节点自动运行 NXDOMAIN 随机域名广告劫持探测与 UDP/53 多包抢答监听。
- **单域名污染诊断弹窗**：输入任意域名即可并发比对当前网卡 DNS、阿里云/腾讯云加密 DoH 基准、国内与海外 UDP/53（内置 380ms 多包抢答双包捕获）。

### 5. 16 项全面断网检查、一键修复与 QUIC/DoQ 自检
- **8 项断网检查**：网络硬件配置、网络连接配置（IP/网关/APIPA）、DHCP 服务、DNS 服务与实测解析、HOSTS 文件劫持检测、Winsock/LSP 协议栈检查、IE/系统代理存活探测、系统与代理环境变量检查。
- **8 项链路与 QUIC/DoQ 专项自检**：默认网关延迟、IPv4 TCP/443 出口、IPv6 真实路由、Bootstrap 健康度、`msquic` 系统支持、TLS 1.3 (TCP 853) 基线、国内与海外 DoQ 握手实测。
- **安全一键修复**：支持免提权关闭失效系统代理 / 清理失效用户代理环境变量 / 刷新 DNS 缓存；支持按需单次 UAC 启动停止的系统服务、DHCP 续约、备份并还原默认 HOSTS、重置异常 DNS，以及独立的 **深度重置网络栈（Winsock / TCP-IP）**。

### 6. Windows 11 / 10 原生毛玻璃与零卡顿渐变主题
- Windows 11 22H2+ 原生 Acrylic 毛玻璃，Windows 10 自动适配流畅无拖拽卡顿的 BlurBehind，关闭系统透明效果或远程桌面时自动回退纯净实色背景。
- 原位硬件加速颜色渐变主题引擎（浅色 / 深色 / 跟随系统），全矢量 `<Path>` 图标无字体缺失方框。

---

## 下载与使用

前往本仓库右侧 **[Releases](../../releases)** 页面下载最新版成品：
- **轻量单文件版**（`贞德DNS测速工具.exe`，约 **1.5 MB**）：需系统已安装 [Microsoft .NET 8 Desktop Runtime (x64)](https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe)。
- **独立免安装单文件版**（`贞德DNS测速工具-独立免依赖版.exe`）：已内置运行库，Windows 10 / 11 x64 双击直接运行。

---

## 从源码构建

### 环境要求
- Windows 10 (1809+) 或 Windows 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)

### 编译命令
```powershell
# 1. 编译运行
dotnet run --project ZhenDeDnsBench\ZhenDeDnsBench.csproj -c Release

# 2. 发布轻量单文件版（依赖系统 .NET 8 Desktop Runtime，约 1.5 MB）
dotnet publish ZhenDeDnsBench\ZhenDeDnsBench.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugSymbols=false -p:DebugType=None -o publish\lite

# 3. 发布独立免依赖单文件版（内置运行库，开箱即用）
dotnet publish ZhenDeDnsBench\ZhenDeDnsBench.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugSymbols=false -p:DebugType=None -o publish\standalone
```

---

## 免责声明与安全说明
- 本软件完全开源，无任何加壳混淆、数据上报或后台驻留服务；修改网卡 DNS 与执行系统级网络修复均通过 Windows 标准 UAC 授权并调用系统原生 `netsh` / `ipconfig` / `sc`。
- 由于个人开源软件不含商业代码签名证书，部分电脑首次运行可能出现 Windows SmartScreen 提示或杀软修改网络行为确认框，均属正常安全机制。

## 开源协议
本项目基于 [MIT License](LICENSE) 开源。
