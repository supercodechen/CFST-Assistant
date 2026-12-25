# 上游与许可证说明

CFST 优选助手的界面封装和 `cfst-fast` 引擎沿用原项目明确采用的 **GNU GPL v3** 许可证，完整文本见 [LICENSE](LICENSE)。发布时保留现有许可证，不沿用另一个 Windows 更新控制项目的 MIT 许可。

## CloudflareSpeedTest

- 上游项目：<https://github.com/XIU2/CloudflareSpeedTest>
- 上游作者：XIU2 及贡献者。
- 参考源码版本：`50b42c7f95cfb06413740ce6e1967578ebe63380`。
- 原版许可证副本：[LICENSE-CloudflareSpeedTest.txt](LICENSE-CloudflareSpeedTest.txt)。

本项目参考其参数习惯、IP 列表和 CSV 约定，提供独立实现的 Go 引擎及 WPF 界面。项目不是 CloudflareSpeedTest 上游官方版本，也未获得 Cloudflare 官方背书。

正式便携包只分发本仓库可构建的界面、`cfst-fast.exe`、资源与说明，不捆绑原版 `cfst.exe` 或其他项目的 Git 历史。源码、自测和构建说明随仓库公开，发布版本关联对应源码标签。

## IP 地址范围与测试服务

编译后的 Go 引擎包含 Go 运行时和标准库，其 BSD 许可证文本随包保留于 [third_party/Go-LICENSE.txt](third_party/Go-LICENSE.txt)。

- 官方 IPv4 地址来源：<https://www.cloudflare.com/ips-v4>，只有用户主动点击更新时获取。
- 默认测试 URL 由引擎配置为 `https://cf.xiu2.xyz/url`，属于外部服务，可能改变、拒绝请求或不可用。
- 测试请求中的域名、证书验证及实际网络路径都可能影响结果。请使用适合自己业务且允许测速的端点。

## 文档图片

界面截图由本程序的 UI 冒烟测试生成，明确标注为合成示例，不是当前线路实测结果。微信和支付宝赞助二维码由仓库作者提供并授权公开展示，用于自愿赞助；不构成任何第三方平台背书。
