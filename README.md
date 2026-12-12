# PopGlot

![platform](docs/badges/platform.svg)
![version](docs/badges/version.svg)
![license](docs/badges/license.svg)

Windows 划词翻译工具。选中文字，连按两次 `Ctrl+C`（`Ctrl+C+C`），译文显示在光标旁边。主要给读英文技术内容的程序员用：报错信息、代码注释、命令行帮助、文档。

Select text, double-press `Ctrl+C` (`Ctrl+C+C`), and the translation appears next to the cursor. Built for programmers who read English technical content on Windows.

## 下载

两个包都自带 .NET 10 运行时，Windows 10 / 11 x64 可直接运行。

[![下载安装包](docs/badges/download-setup.svg)](https://github.com/ethan-blue/PopGlot/releases/download/v0.2.2/PopGlot-v0.2.2-win-x64-setup.exe)
[![下载便携包](docs/badges/download-portable.svg)](https://github.com/ethan-blue/PopGlot/releases/download/v0.2.2/PopGlot-v0.2.2-win-x64.zip)

| 形态 | 文件 | 说明 |
| --- | --- | --- |
| 安装包 | `PopGlot-v0.2.2-win-x64-setup.exe` | 安装向导、开始菜单和卸载入口。升级时直接运行新安装包，会原地覆盖旧版本。 |
| 便携 zip | `PopGlot-v0.2.2-win-x64.zip` | 解压后运行 `PopGlot.exe`，不写注册表。 |

安装包没有数字签名，首次运行会出现 SmartScreen 提示，点「更多信息」→「仍要运行」。文件大小和 SHA256 以发布页为准，可以用下面的命令核对：

```powershell
(Get-FileHash .\PopGlot-v0.2.2-win-x64-setup.exe -Algorithm SHA256).Hash.ToLower()
```

结果和发布页同名的 `.sha256` 文件比对。历史版本见 [Releases](https://github.com/ethan-blue/PopGlot/releases)。

## 功能

| | |
| --- | --- |
| 划词翻译 | 任意程序里选中文字后双击 `Ctrl+C`（`Ctrl+C+C`，默认开启；备用快捷键 `Ctrl+Alt+Shift+D`）。 |
| 截图翻译 | `Ctrl+Alt+Shift+S` 框选屏幕。默认用 Windows 自带 OCR 在本机识别，图片不出本机。 |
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

本机 OCR 用的是 Windows 自带引擎，效果取决于系统装了哪些语言包：

- 中文版 Windows 默认只有中文包，英文小字号识别会差一些。从 0.1.36 起，小字号截图会先放大再识别，空结果会自动重试一次。
- 识别不好时，到「Windows 设置 → 时间和语言 → 语言和区域」，给目标语言加装「光学字符识别」可选功能。
- 想要更好的效果，配置一个视觉模型，并在「设置 → 隐私与数据」里允许上传截图（默认关闭）。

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

## 0.2.2 的变化

- **AI 傻瓜一键配置**：内置「3 秒接入 AI 精译」快捷入口，官方服务商只需粘贴 API Key 点「测试并启用」一步完成；支持密钥前缀自动识别、明文/密文切换、本机 Ollama 自动拉取已装模型，以及自定义主题化可搜索模型下拉框。
- **更快的默认思考策略**：新增 Qwen3、豆包 Seed、Kimi K2.5、Grok 3 Mini 与中转站跨协议思考识别；混合思考模型默认自动选「极速(关)」或最低思考档位，翻译响应明显提速。
- **默认 `Ctrl+C+C` 划词与极简快捷键页**：默认开启双击 `Ctrl+C` 划词翻译；快捷键采用防冲突默认值，首屏只铺核心入口，其余全部 16 项键位收进折叠区。
- **简洁状态报错与无遮挡截图**：翻译/API 失败提示收口为简洁状态 + `重试 / 换引擎` + 可折叠 `详情 ▾`；截图提示条顶边变暗半透明并在光标靠近时自动淡出；帮助整合进「设置 → 帮助」。
- **轻量化与热唤醒提速**：彻底移除废弃的 Codex CLI / OMP / ChatGPT 直连与原生 SQLite 依赖，净删 6,500+ 行代码、裁剪 13 组无用语言包（文件数减少 42%）；改用 Win32 消息窗口热键与同帧 WebView2 快照合并，并修复 `Ctrl+C+C` 划词浮窗偶发极窄的问题。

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
