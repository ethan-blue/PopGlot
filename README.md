# PopGlot

![platform](docs/badges/platform.svg)
![version](docs/badges/version.svg)
![license](docs/badges/license.svg)

Windows 桌面划词翻译。选中文字，按 `Ctrl+Alt+W`，译文出现在光标旁。面向读英文技术内容的程序员：报错、注释、命令、文档。

Select text, press `Ctrl+Alt+W`, read the translation next to the cursor. Built for programmers reading English technical content on Windows.

## 下载

两个包都自带 .NET 10 运行时，装完即用。Windows 10 / 11 x64。

[![下载安装包](docs/badges/download-setup.svg)](https://github.com/ethan-blue/PopGlot/releases/download/v0.2.0/PopGlot-v0.2.0-win-x64-setup.exe)
[![下载便携包](docs/badges/download-portable.svg)](https://github.com/ethan-blue/PopGlot/releases/download/v0.2.0/PopGlot-v0.2.0-win-x64.zip)

| 形态 | 文件 | 说明 |
| --- | --- | --- |
| 安装包 | `PopGlot-v0.2.0-win-x64-setup.exe`（约 57 MB） | 向导安装、开始菜单、卸载入口。升级直接跑新安装包，原地覆盖。 |
| 便携 zip | `PopGlot-v0.2.0-win-x64.zip`（约 84 MB） | 解压运行 `PopGlot.exe`，不写注册表。 |

安装包未签名，首次运行会有 SmartScreen 提示：点「更多信息」→「仍要运行」。校验文件完整性：

```powershell
(Get-FileHash .\PopGlot-v0.2.0-win-x64-setup.exe -Algorithm SHA256).Hash.ToLower()
```

和发布页同名附件的 `.sha256` 比对。全部版本见 [Releases](https://github.com/ethan-blue/PopGlot/releases)。

## 功能

| | |
| --- | --- |
| 划词 | 任意程序里 `Ctrl+Alt+W`。原剪贴板按序列号恢复。 |
| 截图 | `Ctrl+Alt+Space` 框选。默认本机 OCR，图片不出本机。 |
| 固定区域 | `Ctrl+Shift+G` 一键截取已选固定区域并翻译（最多 8 个预设）。 |
| 工作台 | `Ctrl+Alt+O`。上方输入原文，下方查看译文，最多可对照 6 路。 |
| 查词 | `Ctrl+Alt+Q`。支持边输边译、紧凑小窗与完整大窗切换。 |
| 引擎 | OpenAI 兼容、OpenAI Responses、Anthropic、Gemini、Ollama、LM Studio，支持自定义地址/模型/请求头，与公共翻译、自定义传统 API 分页配置。 |
| 免费线路 | 提供 Google、MyMemory、有道词典、手动 Yandex 和自动优选；Bing 为实验性，需先测速成功。另支持自建 JSON POST 翻译 API、LibreTranslate / DeepLX、DeepL 官方与彩云模板（后两者需自己的凭据）。 |
| 代理 | 支持跟随系统代理、直连、自定义 HTTP/SOCKS5，本地地址始终直连，支持国内线路直连加速。 |
| 主题 | 跟随系统 / 浅色 / 深色。 |
| 离线 | 「安全离线模式」拦截所有外发请求，本机模型地址不受影响。 |

快捷键都可以在「设置 → 快捷键」里重录，冲突时回退到保存前的组合。`Esc` 第一次取消请求，再按关闭浮窗。

## 截图识别说明

本机 OCR 用 Windows 自带的识别引擎，质量取决于系统装了哪些语言包：

- 中文 Windows 默认只带中文包，英文小字号截图识别会偏弱。版本 0.1.36 起会对小字号截图自动放大预处理，空结果自动重试。
- 识别质量不行时，到「Windows 设置 → 时间和语言 → 语言和区域」给目标语言装「光学字符识别」可选功能。
- 要更好的效果，配置视觉模型并允许截图上传（默认关闭）。

## 数据与隐私

| 数据 | 位置 |
| --- | --- |
| 配置、历史 | `%LOCALAPPDATA%\PopGlot`，不上传 |
| API Key | Windows 凭据管理器（`PopGlot/provider/<引擎id>`） |
| 日志 | 不记原文、截图、密钥 |

细节见 [docs/help/privacy-and-security.md](docs/help/privacy-and-security.md)。

## 界面

**翻译工作台**

![深色工作台，上方是英文原文，下方是多路对照译文](docs/images/v0.2.0/workbench-dark.png)

<details>
<summary>查看浅色工作台</summary>

![浅色工作台](docs/images/v0.2.0/workbench-light.png)

</details>

**划词浮窗**

![划词浮窗中的英文原文和中文译文](docs/images/v0.2.0/selection-panel-dark.png)

**引擎 → 多路对比**

![多路对比设置，每条线路可单独设为自动或手动](docs/images/v0.2.0/engine-comparison-dark.png)

截图取自 PopGlot 0.2.0，译文为演示数据。

## 上手

1. 运行 `PopGlot.exe`，程序驻留任务栏通知区。
2. 选中一段英文，按 `Ctrl+Alt+W`。第一次会走配置向导，五项选择一次做完。
3. 不配引擎也能用：免费线路默认开启，支持 Google、MyMemory、有道词典、Bing 翻译和自动优选，可在「设置 → 引擎 → 公共翻译」测速和切换；Bing 实验线路不承诺可用。
4. 要更好的质量：设置 → 引擎 → AI 与账号 → 添加 AI 引擎，填地址和 Key，测试连接后选用。
5. 要彻底断网：开「安全离线模式」，本机 Ollama / LM Studio 仍可用。

## 版本与构建

版本号 `主版本.次版本.修订号`，规则见 [docs/VERSIONING.md](docs/VERSIONING.md)，变更见 [CHANGELOG.md](CHANGELOG.md)。

构建环境：Windows 11 x64、Rust stable（msvc）、VS Build Tools 2022、.NET 10 SDK、PowerShell 7。

```powershell
./scripts/verify.ps1   # 格式 + 测试 + Clippy + WPF 构建 + 全部测试套件
./scripts/run.ps1      # 本地运行
```

代码分四块：WPF 外壳 `apps/PopGlot.Windows`，领域类型 `crates/popglot-domain`，翻译与路由 `crates/popglot-core`，C ABI `crates/popglot-ffi`。外壳可以换，翻译内核不跟着重写。结构见 [ARCHITECTURE.md](ARCHITECTURE.md)。

## 已知限制

- 只有 Windows 版。macOS / Linux 未做。
- 安装包未签名。
- 无账号、无云同步，历史只在本机。
- 免费公共线路无 SLA，重度使用请自备 Key。
- 截图视觉理解、更好的翻译质量需要自己的 API Key 或本机模型。

提需求前先看 [PRODUCT_SPEC.md](PRODUCT_SPEC.md) 的「当前未实现与明确排除」，已在计划里的不重复收。遇到问题开 Issue，贴日志前脱敏。

## 社区

- QQ 交流群：117131900
- 社区链接：[LINUX DO](https://linux.do/)

## 许可

[MIT](LICENSE)
