# DSH 免费翻译来源核查与独立适配

参考仓库：`nicearrack/dsh-translator`，固定提交 `4975676b2d1be6d5aa96264e00bace780ec2506b`（`src/free-translate.js`）。

## 许可与归属

`nicearrack/dsh-translator` 采用 **MIT License**（`Copyright (c) 2026 dsh-translator contributors`）。PopGlot 独立实现了适用于 C# / .NET 运行时的腾讯与火山协议适配器（`TencentPublicTranslation`、`VolcenginePublicTranslation`）以及回显/语系校验（`PublicTranslationEchoGuard`），并在源码与本文档保留原项目提交引用与 MIT 许可归属：

```text
MIT License

Copyright (c) 2026 dsh-translator contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
```

## 来源盘点与去重

| DSH 线路 | 实际来源与接口性质 | PopGlot 处理 |
| --- | --- | --- |
| `tencent` | 腾讯交互翻译网页接口 `https://transmart.qq.com/api/imt`（JSON POST，进程内随机匿名 `client_key` 与 `Referer`，非腾讯云 TMT 签名 API / 混元大模型） | 新增为手动可选实验线路 `FreeEngineProvider.Tencent`；不加入 `Auto` |
| `volcengine` | 火山翻译浏览器扩展网页接口 `https://translate.volcengine.com/crx/translate/v1/`（JSON POST，非火山方舟 / 豆包大模型 / 火山 OpenAPI 签名接口） | 新增为手动可选实验线路 `FreeEngineProvider.Volcengine`；不加入 `Auto` |
| `bing` | Microsoft Bing 网页翻译 | PopGlot 已有 Bing 公共翻译线路，不重复新增 |
| `mymemory` | MyMemory 公共接口 | PopGlot 已有 MyMemory 公共翻译线路，不重复新增 |

## 协议与适配要点

1. **请求与响应**：
   - 腾讯交互翻译：向 `transmart.qq.com/api/imt` 发送 JSON POST（`header.fn = "auto_translation"`、`type = "plain"`、`model_category = "normal"`），要求响应 `header.ret_code == "succ"` 且 `auto_translation` 为非空字符串数组；不向用户回显上游原始错误正文。
   - 火山翻译：向 `translate.volcengine.com/crx/translate/v1/` 发送 JSON POST（`source_language`、`target_language`、`text`），要求 `base_resp.status_code`（若存在）为 `0` 且 `translation` 为非空字符串。
   - 两条线路均使用 POST 请求体传输原文，不走 GET URL 拆分预算（`NeedsBatching` 返回 `false`），端点 URL 与现有线路一致保存在 `FreeEndpointCatalog` 的运行时还原表中。
2. **语言映射与源语言修正**：
   - 腾讯交互翻译仅映射并在本地校验已核对的语种：`zh-CN -> zh`、`zh-TW -> zh-tw`、`en -> en`、`ja -> ja`、`ko -> ko`、`ru -> ru`（源语言支持 `auto`），不支持语种在发包前直接拒绝。
   - 火山翻译支持 `zh-CN -> zh`、`zh-TW -> zh-Hant` 及 PopGlot 语种表其余语言（`en`、`ja`、`ko`、`fr`、`de`、`es`、`pt`、`ru`、`it`、`ar`、`hi`、`th`、`vi`）。由于其 `source_language: "auto"` 对 `zh -> en` 会原样回显中文且对部分输入异常截断，当用户选择 `auto` 时按本地文字脚本识别为显式源语言代码（`han -> zh`、`kana -> ja`、`hangul -> ko`、`cyrillic -> ru`、`latin -> en` 等）；用户显式选择源语言时直接按所选语种发送。
3. **回显判定（`PublicTranslationEchoGuard`）**：
   - 对腾讯与火山返回的译文，拦截跨语系自然语言句子的原样/同语系未翻译回显（如 `zh -> en` 返回中文原文、跨语系英文长句原样返回），避免把失败回显写入缓存或展示为成功译文。
   - 明确放行合法的原样输出：同语种请求（含 `zh-CN <-> zh-TW`）、代码块/行内代码/URL/符号、纯数字与标点，以及单个或短标题式专名/缩写（如 `GitHub`、`OpenAI`、`Visual Studio`）。
4. **超时、取消与隐私边界**：
   - 复用 PopGlot 统一出网授权（`OutboundPolicy` / `FreeEngineConsent` / `SafeDevMode` / `NetworkEnabled`）、代理与国内直连分流（`ProxyHttpClientFactory.DomesticHosts` 纳入 `transmart.qq.com` 与 `translate.volcengine.com`）、30 秒总请求超时与 `CancellationToken` 立即取消、每小时 400 次发送配额、按主机冷却与响应字节上限。
   - 单线失败时仅返回错误，**绝不把失败原文自动转发给另一家提供方**；`SelectAutoProvider` 保持既有默认行为，不会把腾讯或火山纳入 `Auto`。

## 实测与验证状态（2026-12-01）

### 实际网络探测（固定无隐私中英文合成短句）

- **火山翻译（`translate.volcengine.com/crx/translate/v1/`）**：通过 PopGlot `LiveChecks` 实际应用链路验证英中双向均返回正常译文：
  - `en -> zh-CN`（56 字符固定句）：HTTP 200，`352 ms`，1 次 POST，返回「安装更新后请重新启动计算机。」。
  - `auto -> en`（13 字符固定中文句「人工智能正在改变软件工程。」）：经本地脚本识别为 `source_language: "zh"` 发送后，HTTP 200，`101 ms`，1 次 POST，返回「Artificial intelligence is transforming software engineering.」。
  - 限制观察：直接向其发送 `source_language: "auto"` 的 `zh -> en` 请求会原样回显中文；英文与泰语偶发 HTTP 500（`en -> th` 首次探测返回 500，再次探测返回 200）；单个专名如 `GitHub` 会合法原样返回。
- **腾讯翻译（`transmart.qq.com/api/imt`）**：**未验证公网可用**。本机网络环境对 `transmart.qq.com:443` TCP 可连通，但 TLS 握手阶段远端关闭连接或超时（Python `UNEXPECTED_EOF_WHILE_READING`、curl/Schannel `failed to receive handshake`、PopGlot `LiveChecks` `2545 ms` 后归类为 `NetworkOrTimeout`）。未绕过任何访问控制，亦不将其列为已验证可用接口；仅保留协议适配与完整本地确定性测试，实际可用性取决于用户网络环境与上游服务状态。

### 本地确定性测试与回归

- `PopGlot.Windows.PureTests`：111 项全部通过（含新增腾讯/火山协议、语种映射、坏响应、回显判定、代码与专名放行、超时、取消、同意撤销、禁止跨提供方转发、`Auto` 边界、`FreeEndpointCatalog` 运行时还原、国内直连代理分流及 `LibraryAndEnginesAdapter` / 多路对照候选校验）。
- `PopGlot.Windows.CliTests --ui`：已覆盖 WPF 引擎列表（8 条内置免费线路）、`TextRouteMenu` 菜单项暴露及多路对比 UI 回归。
- `PopGlot.Windows.LogicTests`：已同步补充 `DshSourceAdapterTests`，但因本机存在运行中的用户 PopGlot 实例（遵循不关闭用户实例约束），套件事先守卫 `TestIsolation.FindConflictingAppInstancePid` 拒绝与真实实例并发启动并退出（exit code 3）。
- Rust 工作区：`cargo fmt --all -- --check`、`cargo test --workspace --locked`、`cargo clippy --workspace --all-targets --locked -- -D warnings` 均通过。

