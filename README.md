<div align="center">

# CFST 优选助手

**CFST-Assistant · 中文原生 Windows 桌面工具**

多阶段筛选，把时间花在更有价值的候选上。

![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-0078D4?logo=windows&logoColor=white)
![UI](https://img.shields.io/badge/UI-WPF%20%2B%20C%23-3867EC)
![Engine](https://img.shields.io/badge/Engine-Go-00ADD8?logo=go&logoColor=white)
[![Release](https://img.shields.io/github/v/release/supercodechen/CFST-Assistant)](https://github.com/supercodechen/CFST-Assistant/releases/latest)
[![License](https://img.shields.io/badge/License-GPLv3-238267)](LICENSE)
[![Build and test](https://github.com/supercodechen/CFST-Assistant/actions/workflows/ci.yml/badge.svg)](https://github.com/supercodechen/CFST-Assistant/actions/workflows/ci.yml)

[下载最新版](https://github.com/supercodechen/CFST-Assistant/releases/latest) · [快速开始](#快速开始) · [三种优选模式](#三种优选模式) · [常见问题](#常见问题) · [赞助作者](#赞助作者)

</div>

---

把 IP 列表、TCP 探测、下载验证、结果排序和运行日志放到一个中文界面里。选择模式、设置门槛、开始优选，只有**本轮实际完成下载验证并达到门槛**的候选才会进入推荐列表。

项目使用 WPF 界面和独立实现的 Go 引擎 `cfst-fast.exe`，参考 [CloudflareSpeedTest](https://github.com/XIU2/CloudflareSpeedTest) 的参数习惯与结果格式。**这是社区项目，不是 Cloudflare 或 CloudflareSpeedTest 的官方版本。**

## 界面预览

<p align="center">
  <img src="docs/assets/overview.png" alt="CFST 优选助手首页，展示三种模式、测速指标和结果表" width="1000">
</p>

<p align="center"><sub>截图来自实际程序的自动 UI 测试；IP、速度和耗时均为明确标注的合成示例，不是当前线路实测结果，也不是推荐 IP 榜单。</sub></p>

<table>
  <tr><th align="center">测速设置</th><th align="center">候选来源</th></tr>
  <tr>
    <td><img src="docs/assets/settings.png" alt="测速设置抽屉，支持并发、次数、延迟、下载数量和测试 URL" width="500"></td>
    <td><img src="docs/assets/sources.png" alt="候选来源页，支持本地列表、自定义列表和手动更新官方源" width="500"></td>
  </tr>
</table>

## 主要功能

| 功能 | 具体行为 |
| --- | --- |
| 三种模式 | 快速探索、完整扫描、优选复测，按需要选择覆盖范围 |
| 并发 TCP 探测 | 支持并发数、探测次数、端口、延迟与失败率门槛 |
| 提前淘汰 | 只有剩余探测已不可能达标时才提前结束；通过项仍完成规定次数 |
| 实际下载验证 | HTTP 预检仅供参考，最终按实际 GET 下载和门槛决定是否推荐 |
| 串行测带宽 | 下载逐个验证，避免多个下载同时争抢本机带宽影响排序 |
| 候选来源管理 | 支持自定义 IP 列表，手动更新并校验 Cloudflare 官方 IPv4 源 |
| 历史复测 | 最近 7 天成功候选可优先复测，旧速度不会直接沿用 |
| 结果与诊断 | 数值排序、复制 IP、CSV、每轮独立日志与失败原因 |

## 下载

前往 **[GitHub Releases](https://github.com/supercodechen/CFST-Assistant/releases/latest)** 下载：

| 文件 | 用途 |
| --- | --- |
| [`CFST-Assistant-v2.0.1-win-x64.zip`](https://github.com/supercodechen/CFST-Assistant/releases/download/v2.0.1/CFST-Assistant-v2.0.1-win-x64.zip) | 完整免安装包，解压后运行 `CFST-Assistant.exe` |
| [`SHA256SUMS.txt`](https://github.com/supercodechen/CFST-Assistant/releases/latest/download/SHA256SUMS.txt) | 校验下载文件完整性 |
| Source code | 发布标签对应的完整源码，可自行构建 |

**运行环境：**Windows 10 / 11 x64、.NET Framework 4.8。普通使用无需安装 Go、Python、Node.js 或浏览器运行时，通常也不需要管理员权限。

请解压整个 ZIP 并保留同目录的 `cfst-fast.exe`、`app.ico` 和 IP 列表，**不要只复制界面 EXE，也不要直接在压缩包内运行**。请放在自己有写入权限的目录，以便保存配置和结果。

发布程序未做商业代码签名。下载后可对照 Release 中的校验文件：

```powershell
Get-FileHash .\CFST-Assistant-v2.0.1-win-x64.zip -Algorithm SHA256
```

## 快速开始

### 1. 解压并打开

运行 `CFST-Assistant.exe`，默认显示准备状态。**仅打开界面不会自动开始测速。**

### 2. 选择候选与模式

首次使用可以保留本地 `ip.txt` 与“快速探索”。需要更广覆盖时选择“完整扫描”；已有近期成功记录时可以选择“优选复测”。

在“候选来源”中可以选择自己的列表，或点击“更新并使用官方源”。只有点击更新时才请求 `https://www.cloudflare.com/ips-v4`，更新失败会保留原文件。

### 3. 按本机网络调整设置

点击右上角 **「测速设置」**，调整并发、次数、延迟、失败率、下载数量、下载时长和测试 URL，点击保存后生效。

默认门槛是 **60 ms、零探测失败率**，部分线路在这个门槛下可能没有结果。设置页提供“填入原版参数”入口，可以填入 `-n 200 -t 4 -tl 200 -tlr 1 -dn 20` 并切换完整扫描；需要点击保存才生效。

### 4. 开始优选并查看结果

点击 **「开始优选」**，等待候选生成、TCP 探测、HTTP 预检和独立下载验证完成。双击结果可复制 IP，也可以使用“复制 IP”按钮。

测速会产生网络请求并消耗下载流量，运行期间尽量暂停其他大流量任务。目标为 10 个成功下载、每个下载 10 秒时，仅这些下载就可能接近 100 秒；失败后的后续候选尝试还会增加耗时。

## 三种优选模式

| 模式 | 候选策略 | 适合场景 | 覆盖边界 |
| --- | --- | --- | --- |
| 快速探索 | 默认预算 2048 个来源候选，结合近期成功 IP 与优秀子网补测 | 希望尽快找到可用候选 | 会漏掉未抽中的好 IP，不保证全局最优 |
| 完整扫描 | 覆盖来源文件的候选子网 | 希望扩大探索范围 | IPv4 默认每个 `/24` 抽样，并非枚举每个地址 |
| 优选复测 | 只复测最近 7 天有效成功候选 | 检查近期好 IP 是否仍然适用 | 没有有效历史时需先用其他模式探索 |

IPv6 使用有界抽样，不穷举巨大地址空间。Cloudflare Anycast 路由会随运营商、地区和时段改变，同一 IP 不存在永久最优表现。

## 默认参数

```text
-f ip.txt -n 100 -t 8 -tp 443 -tl 60 -tlr 0 -dn 10 -dt 10 -sl 0 -p 10 -o result-first.csv
```

界面默认还会为新引擎添加 `-mode fast -budget 2048 -timeout 1000` 和本地历史缓存路径。

| 参数 | 默认值 | 含义 |
| --- | --- | --- |
| `-n` / `-t` | `100` / `8` | TCP 并发候选数 / 每个候选的探测次数 |
| `-tp` / `-tl` | `443` / `60` | 测试端口 / 平均延迟上限，单位 ms |
| `-tlr` | `0` | TCP 探测失败率上限，取值 0–1，包含边界 |
| `-dn` / `-dt` | `10` / `10` | 成功下载数量上限 / 每个候选时长，单位秒 |
| `-sl` | `0` | 下载速度下限；0 表示不额外设置下限，仍需有效下载 |
| `-budget` / `-timeout` | `2048` / `1000` | 快速探索预算 / TCP 连接超时，单位 ms |
| `-url` | 留空使用引擎默认地址 | 默认外部测试入口为 `https://cf.xiu2.xyz/url` |

`-p` 为兼容参数，GUI 不按它截断已验证的结果。界面显示的 MB/s 沿用 1024² 字节换算，不等于 Mbps；算法也不承诺与原版测速数值完全相同。

## 工作方式

```mermaid
flowchart TD
    A[IP 列表 + 模式 + 参数] --> B[抽样、去重与历史候选]
    B --> C[并发 TCP 探测]
    C --> D{延迟与失败率达标?}
    D -->|否| E[排除候选并保留诊断]
    D -->|是| F[HTTP 预检，结果仅作参考]
    F --> G[按候选队列逐个做实际 GET 下载]
    G --> H{有效下载且达到速度门槛?}
    H -->|是| I[本轮推荐表、CSV 与历史缓存]
    H -->|否| J[区分请求失败与速度不足]
    I --> K[每轮独立保存参数、摘要和日志]
    J --> K
```

HEAD 预检失败不再一票否决后续 GET 下载。实际 GET 的 HTTP 403、TLS 失败或没有有效下载数据仍不会记作成功；TLS 证书验证保持开启。

## 常见问题

### TCP 延迟很低，为什么没有推荐结果？

TCP 连接成功只说明端口可达，不代表能服务测试域名或提供有效下载。请查看界面的具体结果：

| 状态 | 含义 | 排查方向 |
| --- | --- | --- |
| 没有 IP 通过延迟筛选 | TCP 延迟或失败率未达标，尚未执行下载 | 检查本机线路、输入列表及门槛 |
| 下载验证失败 | 已有 TCP 合格项，但实际下载请求失败 | 查看 HTTP 状态、TLS、超时及测试 URL |
| 速度未达标 | 已成功下载，但低于设定速度下限 | 检查带宽占用或调整业务合理门槛 |
| 已停止 / 未完成 | 取消或进程失败，本轮不作为最终推荐 | 查看日志后重试，不沿用旧速度冒充新结果 |

<p align="center"><img src="docs/assets/download-failure.png" alt="下载失败诊断示例，明确区分 TCP 合格与实际 HTTP 403 错误" width="900"></p>

<p align="center"><sub>失败界面同样来自合成测试，只用于说明状态与日志位置。</sub></p>

### 更新官方源后为什么不一定更快？

网段来源更新的是覆盖范围，不是保证可用的端点清单。下载域名、Anycast 路由、运营商和当前时段仍决定实际表现。新列表不能替代本机实测。

### 会修改 Hosts、DNS 或代理吗？

不会。当前工具只做测速和结果管理，不自动写入 Hosts、修改 DNS、系统代理或系统设置。TUN、路由器代理和实际出口仍可能影响测量路径。

### 为什么下载阶段不多开并发？

并行下载会争抢本机出口带宽，污染单个 IP 的速度排序。本项目并发做低流量探测，下载带宽验证采用串行方式，不承诺固定倍数加速。

### 缺少引擎、图标或保存失败怎么办？

重新解压完整发布包，确认 `CFST-Assistant.exe`、`cfst-fast.exe`、`app.ico` 与 IP 列表在同一目录，且目录可写。不要只复制一个 EXE。

## 本地文件与隐私

| 路径 | 用途 |
| --- | --- |
| `settings.xml` / `interface-settings.json` | 用户保存的测速参数 |
| `history-cache.json` | 最近成功候选，后续仍需重新测速 |
| `results/时间目录/result-first.csv` | 本轮下载验证成功且达标的推荐结果 |
| `results/时间目录/tcp-qualified.csv` | TCP 合格参考，不能当作最终下载推荐 |
| `results/时间目录/run-summary.json` | 本轮统计与阶段结果 |
| `results/时间目录/run.log` / `command.txt` | 日志和参数，便于复现 |

取消或失败不会覆盖根目录上次成功的 CSV；新一轮无结果时也不会把旧记录冒充本轮结果。

程序没有云端账户或遥测。点击测速和更新源时会与候选 IP、测试域名或官方列表服务通信。日志可能包含自定义 URL、个人文件路径和测速记录，公开反馈前请自行脱敏。

## 从源码构建

开发环境：Windows x64、Go **1.23 或更高版本**、系统 .NET Framework 4.8。Go 引擎仅依赖标准库，没有第三方 Go 模块。

```powershell
git clone https://github.com/supercodechen/CFST-Assistant.git
cd CFST-Assistant
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\src\build.ps1
```

构建结果在 `dist/`，运行 `dist\CFST-Assistant.exe`。`-SkipEngine` 仅重建 GUI，需要保留已经构建好的引擎。构建脚本使用固定程序名，不依赖源码目录的名字。

```powershell
# 引擎测试与静态检查，只使用模拟探测和本机测试服务器
Push-Location engine
go test -v ./...
go vet ./...
Pop-Location

# 包含参数、CSV、进程管理与取消逻辑的自测
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\smoke.ps1

# 打包便携 ZIP，生成校验文件
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\package.ps1
```

`-ExecutionPolicy Bypass` 仅用于当前 PowerShell 子进程，不修改机器全局执行策略。界面 UI 测试使用已标注的合成数据，不对公网候选做真实性能测试。

### 验证范围

- **12 个 Go 顶层测试**，包含 2000 组提前淘汰与完整序列判断对照、抽样、并发限制、取消、缓存和 CSV。
- 本地 HTTP/TLS 回归测试验证预检失败后的 GET、实际 403 拒绝、不可信证书拒绝与串行下载计量。
- **13 项 C# 基础自测断言**，覆盖默认参数、配置保存、UTF-8 子进程输出、CSV 数值及停止恢复。
- WPF UI 冒烟测试覆盖结果排序、空结果、下载失败、设置预设、取消和两种窗口尺寸。

测试用于确认逻辑与交互，不证明某条公网线路更快，也不保证全局或永久最优。详细说明见 [测试与发布说明](docs/VALIDATION.md)。

## 反馈与贡献

欢迎在 [Issues](https://github.com/supercodechen/CFST-Assistant/issues) 中提供程序版本、Windows 版本、使用模式、门槛和脱敏后的具体错误，也欢迎通过 Pull Request 改进兼容性与文档。

如果项目对你有帮助，欢迎点一个 **Star ⭐**，让更多需要的人找到它。

## 赞助作者

如果这个工具对你有帮助，欢迎请作者喝杯咖啡 ☕

赞助完全自愿，所有功能均不需要付费解锁。感谢你支持项目维护与兼容性改进。

<table align="center">
  <tr><th align="center">微信赞助</th><th align="center">支付宝赞助</th></tr>
  <tr>
    <td align="center"><img src="docs/assets/sponsor-wechat.jpg" alt="作者微信收款二维码" width="240"></td>
    <td align="center"><img src="docs/assets/sponsor-alipay.jpg" alt="作者支付宝收款二维码" width="240"></td>
  </tr>
</table>

## 许可证与致谢

本项目沿用 **[GPLv3](LICENSE)**，向 [XIU2/CloudflareSpeedTest](https://github.com/XIU2/CloudflareSpeedTest) 及其贡献者致谢。上游许可证副本与来源关系见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

作者 [@supercodechen](https://github.com/supercodechen) · 界面设计约定见 [DESIGN.md](DESIGN.md)。
