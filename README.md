# Quick AI

Windows 上的轻量快捷问答窗口。用全局快捷键呼出，打字或贴一张截图，读完收起。支持 OpenAI、DeepSeek 和自定义 OpenAI 兼容接口。

[下载 Windows 安装包](https://github.com/Alvvvvays/quick-ai/releases/latest) · [首次使用图解](docs/quickstart.png) · [查看更新](https://github.com/Alvvvvays/quick-ai/releases) · [MIT 许可证](LICENSE)

<p>
  <img src="docs/home.png" width="47%" alt="Quick AI 主窗口和常用操作">
  <img src="docs/answer.png" width="47%" alt="示例回答、表格、用量和收藏">
</p>

## 三步开始

1. 在 Windows 10 / 11 上解压发布包，运行 `QuickAI-Setup.exe`。已有旧版时，先右键托盘图标选择「退出」。当前安装包未进行 Windows 代码签名。
2. 打开 Quick AI，点「配置 API」或左下角的模型名，选服务商，填入自己的 API Key 和模型 ID，点「保存」。安装包不含共享密钥或额度，调用费用由所选服务商从你自己的 API 账户结算。
3. 按 `Ctrl + Alt + 空格` 唤起，输入问题后按 Enter。截图可直接粘贴，也可以拖入 PNG 或 JPEG 文件。

<details>
<summary>展开图文说明，跟着 DeepSeek 示例完成第一次提问</summary>

<img src="docs/quickstart.png" width="640" alt="Quick AI 快速上手，从安装、创建 DeepSeek 密钥和填写配置到发出第一问">
</details>

| 服务商 | 如何设置 |
| --- | --- |
| OpenAI | 使用 Responses API。默认模型为 `gpt-5.4-mini`，也可填项目有权限的模型 ID。[OpenAI API 平台](https://platform.openai.com/api-keys) |
| DeepSeek | 在 [DeepSeek 开放平台](https://platform.deepseek.com/api_keys) 创建自己的密钥。快捷问答默认用 `deepseek-flash`，支持图文。也可点「V4 Pro · 文字」选用 `deepseek-v4-pro`。应用向官方接口发送非思考模式参数。[模型说明](https://api-docs.deepseek.com/zh-cn/quick_start/pricing/) |
| 自定义兼容 | 填入服务商提供的 HTTPS Base URL、密钥和模型 ID，适用于 Bearer 认证、支持流式 Chat Completions 的接口。可参考 [阿里云百炼接入说明](https://help.aliyun.com/zh/model-studio/compatibility-of-openai-with-dashscope)。 |

自定义接口保留一个配置。地址既可以是类似 `https://example.com/v1` 的 Base URL，也可以是完整的 `https://example.com/v1/chat/completions`。应用会按需追加 `/chat/completions`，保留服务商所需的路径前缀。地址不能包含用户名、密码、查询参数或片段。自定义模式不支持仅提供原生 Anthropic Messages、Gemini 或 Responses 协议的服务。

只填写可信的服务地址。密钥、问题、当前会话的前文和本次所附图片都会发给所选服务。三类配置分别保存密钥和模型。更换自定义接口的主机或路径后需要重新填写密钥。切换目标地址不会自动转发旧问答或重试旧请求。已有草稿保留，确认发送前请检查当前服务商。

## 日常操作

| 操作 | 快捷键 |
| --- | --- |
| 呼出或收起 | Ctrl + Alt + 空格，可自定义 |
| 发送 / 换行 | Enter / Shift + Enter |
| 收起窗口 | Esc |
| 清空对话与草稿 | Ctrl + N |
| 提问历史 / 在历史里搜索 | Ctrl + H / Ctrl + F |
| 打开设置 | Ctrl + 逗号 |

- **快速提问**　首页的「中英互译」和「提炼要点」会给草稿添加可编辑的提示。点「看图提问」会打开图片选择器。点击发送或按 Enter 才会请求 API。
- **流式回答**　上翻时可以停在原处阅读，点下箭头返回最新内容。点方形按钮停止。中断后保留已收到的文字，可手动重试。重试会重新请求 API，可能产生费用。只有成功结束的文字问答会带入后续追问。
- **排版和用量**　支持 Markdown 标题、加粗、列表、表格、代码块、链接及常用公式，包括上下分数、根号、上下标和希腊字母。复杂公式保留原文。「复制回答」保留 Markdown 和公式源码。服务端返回用量时，文字回答右上角显示 token 总数，悬停可看明细。带图问题在下方显示输入和输出。
- **图片**　每题一张，可使用 Win + Shift + S 截图后按 Ctrl + V 粘贴。图片在本机处理至长边不超过 1600 像素。点缩略图可在适应窗口和原尺寸间切换。建议先裁出需要辨认的小字区域。追问不会自动重发之前的图片，需要时请重新附图。重试带图问题会重新发送该图。
- **问完即走**　生成时收起，回答会在后台继续，下次打开仍能看到它。看完完整回答且无草稿时再收起，下次就是新对话。未发送的文字、待发送图片和未完成的回答会保留在当前窗口。
- **历史与收藏**　右上角时钟打开历史。可在本机搜索问题、回答和模型，按收藏筛选。点回答末尾或历史页的星标可收藏或取消。删除会同时移除该条本地记录和附图，已经打开的主窗口对话仍可继续。
- **悬浮球**　单击打开，拖动改变位置。后台生成时显示金色圆点，完成后为绿色，中断时为橙色。默认在同一显示器的前台应用进入全屏时隐藏，退出全屏后恢复。
- **设置**　点左下角模型名，可录制快捷键，切换登录自启、显示悬浮球和全屏自动隐藏，调整直径（28–96 个逻辑像素）与不透明度（10%–100%）。关闭悬浮球后仍可用快捷键和托盘。点右下角的单词可换词。

## 数据与升级

程序直接通过 HTTPS 请求所选服务商。OpenAI 预设会传递 `store: false`，其他服务的数据处理方式以各服务商的规则为准。请仅发送允许外发的内容。程序不会因配置失败自动切换其他服务商或自动重发请求。

API 配置和历史使用当前 Windows 账户的 DPAPI 加密。本机设置位于 `%LOCALAPPDATA%\QuickAI\settings.dat`，问答及附图保存在 `%LOCALAPPDATA%\QuickAI\history`，草稿仅保存在内存中。DPAPI 无法保护数据免受同一账户下运行的所有程序读取，请勿共享个人配置目录。

安装到 `%LOCALAPPDATA%\Programs\QuickAI`，首次安装可选择登录时自动启动。手动从开始菜单打开会显示主窗口，登录自启时停留在托盘或显示悬浮球。升级会沿用原设置和历史，旧版密钥仅归入 OpenAI 配置。在 Windows 已安装的应用中卸载后，设置和历史仍保留在当前账户下。

## 从源码构建

项目使用 C#、WPF 和 .NET Framework 4.8。在 Windows PowerShell 中进入项目目录，运行以下命令。构建产物默认保存在 `bin`，无需配置 API Key。

```powershell
.\build.ps1
.\tests\CheckApi.ps1
.\installer\BuildSetup.ps1
```

接口测试使用模拟传输，覆盖流式解析、取消、错误处理、图片与多服务商请求格式。安装器支持 `/quiet` 静默安装。

托盘和全局快捷键的交互借鉴了 [FloatingAI](https://github.com/flashthb/FloatingAI)。
