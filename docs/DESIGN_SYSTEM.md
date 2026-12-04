# PopGlot Design System & UI/UX Guidelines (v0.1.3+)

本文档定义 PopGlot Windows 客户端的完整设计规范、色彩系统（Design Tokens）、字体层级、网格排版自适应补偿机制及地道中文（去 AI 味 / 去翻译腔）交互文案规范。

> **事实来源**：色彩 token 的唯一权威定义在 `apps/PopGlot.Windows/ThemeService.cs`（`DarkTokens` / `LightTokens`），由测试 `ThemeAuditHelper.RunAudits` 强制对比度预算。本文档是节选说明；两者不一致时以代码为准并修文档。

---

## 目录
1. [色彩体系 (Color Tokens & WCAG AA 对比度)](#一色彩体系)
2. [字体栈与排版矩阵 (Typography Hierarchy)](#二字体栈与排版矩阵)
3. [多语言排版补偿机制 (Multi-Language Layout Compensation)](#三多语言排版补偿机制)
4. [去 AI 化交互文案辞典 (De-AI Copywriting Guidelines)](#四去-ai-化交互文案辞典)
5. [核心组件结构规范 (Component Anatomy)](#五核心组件结构规范)

---

## 一、色彩体系

PopGlot 采用高对比度、低视觉噪音的暗色与亮色调色盘：中性表面为绝对主体，强调色（钢蓝 #255A9F/#6EA8E5）只出现在主操作、选中态、链接等少数位置；语义状态色（成功/警告/危险）与品牌色分开，互不借用。高对比模式开启时，全部 token 换用系统色（窗口色、窗口文字、高亮、热区），异常状态与交互态一并映射。文本 token 对相邻表面的对比度由测试强制 ≥4.5:1，关键控件边界 ≥3:1（AI-RULES §7.1）。

### 1.1 Dark Mode 设计令牌（与 ThemeService.cs 逐值一致）

| Token Name | Hex Code | 作用与语义 |
| :--- | :--- | :--- |
| `CanvasBrush` | `#1B1B1B` | 主窗口底色 |
| `SidebarBrush` | `#1E1E1E` | 侧边栏与底栏背景 |
| `SurfaceBrush` | `#242424` | 卡片容器背景 |
| `SurfaceMutedBrush` | `#202020` | 列表背景、只读卡片 |
| `SurfaceRaisedBrush` | `#2A2A2A` | 下拉浮层、二级悬浮卡片 |
| `SurfaceHoverBrush` | `#303030` | 控件悬停态 |
| `SurfacePressedBrush` | `#3D3D3D` | 控件按下态 |
| `InputBrush` | `#242424` | 文本输入区域底色 |
| `BorderSubtleBrush` | `#363636` | 次级分割线与边框 |
| `BorderStrongBrush` | `#767676` | 输入框与控件外轮廓（≥3:1） |
| `PrimaryBrush` | `#255A9F` | 主操作按钮底色（深一档品牌蓝，配白字 AA） |
| `PrimaryHoverBrush` | `#2862AA` | 主操作按钮悬停 |
| `PrimaryPressedBrush` | `#214E8A` | 主操作按钮按下 |
| `PrimaryTextBrush` | `#FFFFFF` | 主操作按钮文字（≥4.5:1，含 hover/pressed） |
| `AccentBrush` | `#6EA8E5` | 品牌高亮/链接/选中（不做按钮底色） |
| `AccentSoftBrush` | `#263345` | 徽章/高亮衬底 |
| `AccentBorderBrush` | `#7592B7` | 选中软边框 |
| `FocusBrush` | `#6EA8E5` | 焦点环（对画布/表面 ≥3:1，区别于选中软边框） |
| `TextPrimaryBrush` | `#EFEFEF` | 一级正文/标题文字 |
| `TextSecondaryBrush` | `#B0B0B0` | 次级说明/副标题 |
| `TextTertiaryBrush` | `#949494` | 占位符/元数据/时间戳（≥4.5:1） |
| `TextDisabledBrush` | `#6D6D6D` | 禁用态文本 |
| `DangerBrush` | `#EC9B9E` | 危险/删除/报错文字 |
| `DangerSoftBrush` | `#3C282A` | 危险状态衬底 |
| `DangerHoverBrush` | `#483033` | 危险按钮悬停底（配 DangerHoverText 红字，暗色不用白字压亮红） |
| `SuccessBrush` | `#91BAA0` | 成功/健康状态 |
| `SuccessSoftBrush` | `#24352B` | 成功状态衬底 |
| `WarningBrush` | `#D7B583` | 警告/未保存修改 |
| `WarningSoftBrush` | `#342C22` | 警告状态衬底 |

亮色主题对应值（Canvas `#F3F5F8`、Primary `#185ABD`、Accent `#185ABD` 等）见 `ThemeService.LightTokens`，同样由测试强制对比度。

> **输入边框与焦点**：输入边框与选中衬底维持至少 3∶1 的非文本对比度。焦点环使用独立的颜色令牌。
> **滚动条（Wave C）**：轨道加宽为 12 DIP 透明命中区，可见滑条保持 5 DIP 细条，静息不透明度 0.4 → 0.55。
> **窗口样式（Wave C）**：隐式 `Window` 样式唯一权威在 `App.xaml`（含环境色 `TextElement.Foreground`）；合并字典里的第二个 Window 样式会被直接条目遮蔽成死代码，禁止再添加。

> 当前调色盘采用 v3 原型的炭灰、冷灰和钢蓝组合，并保留系统高对比度映射。

---

## 二、字体栈与排版矩阵

### 2.1 字体栈 (Font Stack)
* **UI 界面字体**：`Segoe UI Variable Text, Segoe UI, "Microsoft YaHei UI", sans-serif`
* **等宽/代码/快捷键**：`Cascadia Mono, Consolas, "Courier New", monospace`

### 2.2 层级矩阵 (Hierarchy Matrix)

> 单位为 **DIP**（WPF 设备无关像素，96 DIP = 1 英寸），不是网页 CSS 像素或物理像素。

| 语义角色 | 字号 (DIP) | 行高 (DIP) | 字重 (Weight) | 推荐色值 (Dark) | 适用场景 |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **PageTitle (H1)** | 16 | Auto | SemiBold (600) | `#EEF0F4` | 必要的大标题；不重复侧栏导航 |
| **SectionTitle (H2)** | 13 | 18 (1.38) | SemiBold (600) | `#EEF0F4` | 模块分组标题（大写/强语义） |
| **RowTitle (Subhead)** | 13 | 19 (1.46) | Medium (500) | `#EEF0F4` | 设置项主名称、列表条目标题 |
| **Body (正文)** | 13 | 20 (1.54) | Regular (400) | `#EEF0F4` | 标准正文段落 |
| **Content Large** | 14.5 | 22 (1.51) | Regular (400) | `#EEF0F4` | 翻译结果展示区域 |
| **Caption (说明)** | 12 | 17 (1.42) | Regular (400) | `#A3A9B4` | 控件下方解释提示、空状态说明 |
| **Metadata (元数据)** | 11 | 16 (1.45) | Regular (400) | `#8A93A2` | 时间戳、字符计数、路由徽章 |
| **Kbd / Token** | 12.5 | 18 (1.44) | Medium (500) | `AccentBrush`（代码词条用 `TextSecondaryBrush`） | 快捷键录制框、保护代码词条 |

---

## 三、多语言排版补偿机制

针对中西文在排版特征上的差异，系统引入以下自适应补偿规则：

1. **中文方块字密度与行高补偿**：
   * 中文方块字字框饱满，无西文的上升部/下降部（Ascender/Descender），行高统一设定为 **1.45 ~ 1.54 倍**，防止多行文本产生粘连感。
2. **中西文混排盘古空格 (Pangu Spacing)**：
   * 中文字符与英文单词、数字之间自动保留 **0.05em 半角间隙**（如 `PopGlot 桌面翻译`、`耗时 120ms`），提升技术文档与代码报错的可读性。
3. **字符长度膨胀/缩减补偿**：
   * 中英翻译方向的长度差异随内容类型大幅波动，不存在普适换算百分比；文案与控件预算以**实测最长允许值**为准（规则名 64 字符、说明 256 字符等由 Rust 域限额约束）。
   * **EN → ZH**：中文短句通常更紧凑。操作控件使用内容与命中区域共同决定宽度，不为两字文案机械保留 72 DIP 空框。
   * **ZH → EN**：西文长句更长。单行预览一律 `TextTrimming="CharacterEllipsis"`；说明类文本最多两行（12/17 DIP 行高 × 2 = 34 DIP 封顶），状态栏采用 `Grid` 弹性列与固定列分离，严禁互相挤压重叠。

---

## 四、去 AI 化交互文案辞典

严格执行**动词先行、短句优先、剔除废话介词（基于/关于/为了/通过）、消除拟人化 AI 腔调**的原则。

| 原文 / AI 式冗余腔调 | 优化后地道文案 | 优化原则 |
| :--- | :--- | :--- |
| 配置翻译使用的 AI 模型或中转服务。配置保存后对后续翻译生效。 | 接入模型或中转接口，保存即时生效。 | 动词先行，去除啰嗦主谓说明 |
| 输入或粘贴要翻译的内容，Enter 立即翻译，Shift+Enter 换行… | 输入文本，Enter 翻译，Shift+Enter 换行… | 极简短句，提升操作引导速度 |
| 输入任意单词、长句、代码报错，回车立即翻译… | 搜索单词、句子或报错信息… | 提炼核心对象，移除废话助词 |
| 还没有配置翻译引擎。添加一个翻译引擎… | 未配置翻译引擎。<br>添加接口并设为默认即可开始翻译。 | 标题+说明分离，消除口语化“还没有” |
| 同一模型同时用于文字与图片（配置了文字模型即启用文字路线…） | 图文共用此模型<br>填入模型即启用对应功能。 | 削减 65% 废话解释，突出逻辑结果 |
| 通常无需修改；仅在中转服务使用不同接口路径时调整。 | 默认免配置；仅自建中转需修改。 | 笃定陈述，消除“通常无需”模糊词 |
| 请求头每行填写一项“名称: 值”；认证头由 PopGlot 安全管理。 | 每行格式为 Header: Value；认证头自动接管。 | 专业术语化，强化安全接管属性 |
| 点击别处自动关闭浮窗（关闭后浮窗会一直停留…） | 失焦自动关闭浮窗<br>关闭后保持常驻，需手动关闭。 | 短语结构化，去除解释性废话 |
| 翻译完成后自动复制译文（译文会写入剪贴板…） | 译后自动复制<br>翻译完成自动写入剪贴板。 | 6 字凝练动作核心 |
| 附带用法说明与语境解析（让模型在译文后方补充…） | 输出语境解析<br>补充语气、歧义与专业术语说明。 | 剔除“让模型…”拟人化 AI 腔调 |
| 保护代码标识符与变量名（翻译前自动遮蔽变量…） | 保护代码标识符<br>自动遮蔽变量与路径，译后精确还原。 | 动作提炼，突出还原确定性 |
| 总开关：开启后无论其他设置如何，都不会有任何外发请求 | 禁用一切网络请求（完全离线） | 明确最高优先级，消除口语助词 |
| 零配置兜底：只在「服务」页没有任何可用服务… | 无自定义服务时代替兜底。仅发送脱敏文本，不含截图与凭据。 | 逻辑分行阐述，严密严谨 |
| 最多 200 条，保留 90 天；疑似密钥与过大内容不记录 | 最多 200 条，保留 90 天；自动过滤密钥与超长文本。 | 将“疑似…不记录”改为主动态“自动过滤” |
| 拖动框选要翻译的区域 · Esc 或右键取消 · 按住 Shift 仅提取文字 (OCR) | 框选翻译区域 · Esc 取消 · 按住 Shift 仅提取文本 | 消除口语化“拖动”，符号化提炼快捷键 |

---

## 五、核心组件结构规范

### 5.1 圆角系统 (Corner Radii)
* **小控件 (Buttons / Inputs / Badges)**：`CornerRadius="6"`
* **容器/卡片 (Cards / Panes / Lists)**：`CornerRadius="10"`
* **独立浮窗 (Popups / Quick Search / Translation Panel)**：`CornerRadius="12"`
* **胶囊徽章 (Status Pills)**：`CornerRadius="10"` 或 `CornerRadius="15"`（圆形）
* **子层圆角契约**：WPF `Border` 不会裁切子元素——凡在圆角卡片内自绘背景的子层（目前仅剩浮窗与查词窗口），必须自己圆对应的角（内层半径 = 卡片半径 − 描边宽度；横排只圆最外侧角，接缝保持直角）。禁止用 `ClipToBounds=True` 冒充圆角裁切。WebView2 工作台中同一约定由各嵌套盒子自行设置 `border-radius` 实现。

### 5.2 间距网格 (Spacing Grid)
* 基础网格基准为 **4 DIP / 8 DIP**：
  * 微间距 (Micro): `4`, `6`, `8`（图标与文字间距、徽章内边距）
  * 组件内间距 (Component Padding): `10`, `12`, `14`, `16`
  * 模块间距 (Section Margin): `14`, `18`, `20`, `28`

### 5.3 紧凑设置与工具栏

- 设置默认 **760×500 DIP**，最小 **640×460 DIP**；内容边距为 `14,10,14,12`，普通属性行间距 10 DIP。
- 快捷键统一 28 DIP 高的录制框和行底分隔线；可用宽度低于 560 DIP 时由两组并列改为顺序单列，只有外层页面滚动。
- 页面导航已说明上下文时不重复大标题。资料库搜索框高 28 DIP、总预算不超过 240 DIP，与历史/生词切换及图标操作同行。
- 输入与正文边框用于真实交互，分组不再层层套框；只读提示词按内容高度显示，上限 140 DIP，超出才内部滚动。

### 5.4 图标优先（LobeHub / Cherry Studio 的做法）

- **两层图标体系**：UI 图标统一使用 PopGlot 同一套 24×24 约 1.6px 轮廓几何（`Themes/Controls.xaml` 中的 `Icon*`）；品牌与翻译线路图标单独一层（`IconBrand*` / `IconRoute*`，带品牌色）。两类不混用。
- **按钮一律图标优先**：`Button` 模板在设置 `local:Ui.Icon` 时渲染「13px 图标（`GhostButton` / `IconButton` 为 12px）+ 6 DIP 间距 + 文字」，`Content` 为空时只渲染图标（方形点击区），未设置图标时不预留图标位。默认 / `PrimaryButton` / `GhostButton` / `DangerButton` 共用这一规则；文字按钮里的 `←`、`+`、`✕` 等字符前缀一律换成图标。
- **设置行**：标题前放 15px `TextTertiaryBrush` 图标（`RowIcon` 样式，搭配两列 `Grid` 保证窄窗换行），标题 + 灰阶提示两行；分组标题用 `SectionTitle`（12px SemiBold 灰阶），页面标题最响、行标题次之、分组标题最轻。
- **导航行**：40 DIP 行高、16px 图标、左侧 3px 高亮轨（`NavButton`），与 LobeHub 的设置侧栏一致。
- **模型/引擎输出**一律经 `MarkdownPresenter` 渲染（译文与解释同源，`MarkdownText` 控件），列表摘要去掉行内标记。

