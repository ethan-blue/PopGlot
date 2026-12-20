# PopGlot

![platform](docs/badges/platform.svg)
![version](docs/badges/version.svg)
![license](docs/badges/license.svg)

Windows 划词翻译工具。选中文字，连按两次 `Ctrl+C`（`Ctrl+C+C`），译文显示在光标旁边。主要给读英文技术内容的程序员用：报错信息、代码注释、命令行帮助、文档。

Select text, double-press `Ctrl+C` (`Ctrl+C+C`), and the translation appears next to the cursor. Built for programmers who read English technical content on Windows.

## 下载

两个包都自带 .NET 10 运行时，Windows 10 / 11 x64 可直接运行。

[![下载安装包](docs/badges/download-setup.svg)](https://github.com/ethan-blue/PopGlot/releases/download/v0.2.4/PopGlot-v0.2.4-win-x64-setup.exe)
[![下载便携包](docs/badges/download-portable.svg)](https://github.com/ethan-blue/PopGlot/releases/download/v0.2.4/PopGlot-v0.2.4-win-x64.zip)

| 形态 | 文件 | 说明 |
| --- | --- | --- |
| 安装包 | `PopGlot-v0.2.4-win-x64-setup.exe` | 安装向导、开始菜单和卸载入口。升级时直接运行新安装包，会原地覆盖旧版本。 |
| 便携 zip | `PopGlot-v0.2.4-win-x64.zip` | 解压后运行 `PopGlot.exe`，不写注册表。 |

安装包没有数字签名，首次运行会出现 SmartScreen 提示，点「更多信息」→「仍要运行」。文件大小和 SHA256 以发布页为准，可以用下面的命令核对：

```powershell
(Get-FileHash .\PopGlot-v0.2.4-win-x64-setup.exe -Algorithm SHA256).Hash.ToLower()
```

结果和发布页同名的 `.sha256` 文件比对。历史版本见 [Releases](https://github.com/ethan-blue/PopGlot/releases)。

## 功能

| | |
| --- | --- |
| 划词翻译 | 任意程序里选中文字后双击 `Ctrl+C`（`Ctrl+C+C`，默认开启；备用快捷键 `Ctrl+Alt+Shift+D`）。 |
| 截图翻译 | `Ctrl+Alt+Shift+S` 框选屏幕。默认用内置 PP-OCRv6 中英双语引擎在本机直接识别，免装语言包，图片不出本机。 |
| 固定区域截图 | `Ctrl+Alt+Shift+F` 直接截取之前框好的固定区域（最多 8 个预设），适合字幕、固定提示框。 |
| 工作台 | `Ctrl+Alt+Shift+O`。上方输入原文，下方看译文，可以同时对照最多 6 个引擎。 |
| 极速查词 | `Ctrl+Alt+Shift+Q`。边输边译，紧凑小窗和完整窗口之间切换。 |
| 引擎 | OpenAI 兼容、OpenAI Responses、Anthropic、Gemini 协议；Ollama、LM Studio 等本机模型；支持自定义地址、模型、请求头。 |
| 公共翻译 | Google、MyMemory、Bing（需先测速）、Yandex，以及实验性的腾讯翻译、火山翻译。免 Key，默认开启，可以「自动优选」。 |
| 自定义翻译 API | 自建 JSON POST 接口。提供 LibreTranslate / DeepLX 模板，以及需要自己凭据的 DeepL 官方、彩云模板。 |
| 术语表 | CSV 导入导出，译文里自动高亮替换。 |
| 代理 | 跟随系统、直连、自定义 HTTP/SOCKS5。本机地址永远直连，国内线路可以设置直连加速。 |
| 主题 | 跟随系统、浅色、深色。 |
| 离线 | 「安全离线模式」拦截所有外发请求，本机模型地址不受影响。 |

快捷键都能在「设置 → 快捷键」里改，冲突时保留改动前的组合。请求进行中按 `Esc` 取消，再按一次关闭浮窗。

## 截图识别

本机默认使用内置的纯 .NET SIMD 离线中英双语 OCR（PP-OCRv6），无需安装任何 Windows OCR 语言包：

- 开箱同时支持简体中文、繁体中文、英文、日文、拉丁字母、数字标点及中英混排，选区位图直接在内存中识别，不落盘、不经二次 PNG 编解码。
- 首次截图时懒加载模型，平时不占额外启动时间；显式指定韩/俄/阿等语种时自动优先调用已装的 Windows OCR 语言包。
- 想要更好的复杂排版/公式效果，可配置视觉模型，并在「设置 → 隐私与数据」里允许上传截图（默认关闭）。

## 数据与隐私

| 数据 | 位置 |
| --- | --- |
| 配置、历史记录 | `%LOCALAPPDATA%\PopGlot`，不上传 |
| API Key | Windows 凭据管理器（`PopGlot/provider/<引擎 id>`） |
| 日志 | 不记录原文、截图和密钥 |

公共翻译只会把当前这段文字发给你选中的那一条线路，不会自动转发给别家。细节见 [隐私与数据](docs/help/privacy-and-security.md)。

## 界面

工作台，深色主题，三路对照：

![工作台，上方英文原文，下方三路对照译文](docs/images/v0.2.1/workbench-dark.png)

<details>
<summary>浅色工作台</summary>

![工作台，浅色主题](docs/images/v0.2.1/workbench-light.png)

</details>

划词浮窗：

![划词浮窗中的英文原文和中文译文](docs/images/v0.2.1/selection-panel-dark.png)

引擎页的多路对比设置，每条线路可以单独设成自动或手动：

![引擎页多路对比设置](docs/images/v0.2.1/engine-comparison-dark.png)

截图取自 PopGlot 0.2.1，译文是演示数据。

## 上手

1. 运行 `PopGlot.exe`，程序驻留在任务栏通知区。
2. 选中一段英文，按 `Ctrl+Alt+W`。第一次会进入配置向导，五项选择一次做完。
3. 不配置引擎也能用：公共翻译默认开启，可以到「引擎 → 已配服务 → 公共翻译」测速、切换线路。实验线路不承诺可用。
4. 想要更好的质量：到「引擎 → + 添加」选服务商预设，填地址和 Key，测试通过后保存。
5. 想彻底断网：打开「安全离线模式」，本机的 Ollama / LM Studio 照常可用。

## 0.2.4 的变化

- **快捷键呼出零闪烁与热路径提速**：划词浮窗与极速查词启用 DWM Cloak 隐身渲染、后台错峰预热与静态外壳缓存，消除呼出闪白与尺寸跳变；引入 UIA 优先划词取字、单线程常驻剪贴板工作器、独立低级钩子线程、`ShellSettings`/`Credential`/`Glossary` 零磁盘 I/O 缓存、直接内存位图 OCR 以及事件驱动 0 ms 首字流式输出。
- **AI 传输层稳定性升级与原生协议栈瘦身**：移除 `vendor/genai` 源码快照并改为原生四协议 JSON 构建（净删减 33,000+ 行代码）；启用 HTTP/2 多路复用与保活、修复僵尸连接 `is_request()` 及空流早断/Cloudflare `520–524` 重试、流式显式禁用代理压缩缓冲（`Accept-Encoding: identity`）、优化系统提示词前缀缓存命中率，并在耗时悬浮提示中拆解响应头与首字耗时。
- **隐私与可靠性加固**：修复位图 OCR 切语种时的隐私策略判断与句柄释放，为历史与生词损坏隔离增加 SHA-256 去重并兼容 UTF-16 BOM。

详细条目见 [CHANGELOG.md](CHANGELOG.md)。

## 版本与构建

版本号格式是 `主版本.次版本.修订号`，规则见 [docs/VERSIONING.md](docs/VERSIONING.md)，变更记录见 [CHANGELOG.md](CHANGELOG.md)。

构建环境：Windows 11 x64、Rust stable（msvc）、VS Build Tools 2022、.NET 10 SDK、PowerShell 7。

```powershell
./scripts/verify.ps1   # 格式 + 测试 + Clippy + 构建 + 全部测试套件
./scripts/run.ps1      # 本地运行
```

代码分四块：WPF 外壳 `apps/PopGlot.Windows`，领域类型 `crates/popglot-domain`，翻译与路由 `crates/popglot-core`，C ABI `crates/popglot-ffi`。结构见 [ARCHITECTURE.md](ARCHITECTURE.md)。

## 已知限制

- 只有 Windows 版，macOS / Linux 没做。
- 安装包未签名。
- 没有账号和云同步，历史只存在本机。
- 免费公共线路没有 SLA，用得多请自备 Key。
- Codex / OMP / ChatGPT 账号直连的添加与登录入口本版暂缺，见上面的说明。

提需求前先看 [PRODUCT_SPEC.md](PRODUCT_SPEC.md) 里「当前未实现与明确排除」一节，已在计划里的不重复收。遇到问题开 Issue，贴日志前记得脱敏。

## 社区

- QQ 交流群：117131900
- [LINUX DO](https://linux.do/)

## 许可

[MIT](LICENSE)
