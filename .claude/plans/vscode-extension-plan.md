# VSCode 插件：截图 + 硅基流动识别 → Claude 分析

## 你要做的事情（流程图）

```
你截图(Ctrl+C) → 打开 VSCode 侧边栏 → 粘贴截图 → 写问题描述
→ 点"发送"按钮
→ 插件把图片发给硅基流动(Qwen2.5-VL)识别图片内容
→ 识别结果 + 你的问题描述 → 自动粘贴到 Claude Code 对话框
→ 我(Claude)收到图文信息，帮你分析解决问题
```

## 技术方案

### 新项目位置
```
D:\03个人文件\源码\视觉软件（vision pro）\vscode-siliconflow-assistant\
```
与现有 WPF 项目同级，独立的 VSCode 扩展项目。

### 项目结构
```
vscode-siliconflow-assistant/
├── package.json              # 插件配置
├── tsconfig.json             # TypeScript 配置
├── src/
│   ├── extension.ts          # 插件入口，注册侧边栏
│   ├── siliconflowClient.ts  # 硅基流动 API 调用
│   └── sidebarProvider.ts    # 侧边栏面板
├── media/
│   └── sidebar/
│       ├── index.html        # 侧边栏界面
│       ├── style.css         # 样式
│       └── main.js           # 交互逻辑
└── .vscodeignore
```

### 侧边栏界面设计

```
┌──────────────────────────┐
│  🤖 截图分析助手         │
│                          │
│  ┌──────────────────────┐│
│  │                      ││
│  │   📷 点击粘贴截图     ││
│  │   (Ctrl+V)           ││
│  │                      ││
│  └──────────────────────┘│
│                          │
│  问题描述：              │
│  ┌──────────────────────┐│
│  │ 输入你的问题...       ││
│  │                      ││
│  └──────────────────────┘│
│                          │
│  模型: [Qwen2.5-VL-72B ▾]│
│                          │
│  [    🔍 分析并发送     ]│
│                          │
│  ─── 状态 ───────────────│
│  ✅ 识别完成，结果已复制 │
│     到剪贴板，请粘贴到   │
│     Claude 对话框        │
└──────────────────────────┘
```

### 使用的模型

| 用途 | 模型 | API 地址 |
|------|------|---------|
| 图片识别 | `Qwen/Qwen2.5-VL-72B-Instruct` | `https://api.siliconflow.cn/v1/chat/completions` |

### 处理流程

1. **读取图片**：侧边栏接收粘贴事件，获取剪贴板中的图片（base64 编码）
2. **调用硅基流动**：POST 请求到 SiliconFlow API，把图片发给 Qwen2.5-VL
   - 请求内容：`"请详细描述这张截图中的内容，包括界面元素、文字信息、代码、错误提示等所有可见信息。"`
3. **组合结果**：图片识别结果 + 用户的问题描述 → 格式化文本
4. **发送给 Claude**：组合文本自动复制到剪贴板，用户粘贴到 Claude Code 对话框

### API Key 配置

用户在 VSCode 设置中配置：
```json
{
  "siliconflowAssistant.apiKey": "sk-xxxxxxxxxxxxx"
}
```

### 开发步骤

1. 初始化 VSCode 扩展项目（package.json, tsconfig.json）
2. 编写硅基流动 API 客户端（支持图片 base64 输入）
3. 编写侧边栏 Webview 界面（粘贴图片 + 文字输入 + 发送按钮）
4. 编写侧边栏 Provider（注册侧边栏、处理消息）
5. 编写 extension.ts 入口（注册命令、侧边栏）

### 涉及的 Skill
- TypeScript 开发（VSCode Extension API）
- 硅基流动 OpenAI 兼容 API
- HTML/CSS/JS Webview 界面

---

## 需要你确认的事项

1. **你有硅基流动的 API Key 吗？** 如果没有，需要先去 https://siliconflow.cn 注册获取
2. **插件放在哪里？** 我建议放在和 WPF 项目同级的新文件夹 `vscode-siliconflow-assistant`
3. **模型选择 Qwen2.5-VL-72B 可以吗？** 这是硅基流动上最强的开源视觉模型