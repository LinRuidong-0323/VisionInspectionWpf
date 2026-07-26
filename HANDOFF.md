# VisionInspectionWpf 交接文档

> **最后更新**: 2026-07-13
> **编译状态**: ✅ 0 错误
> **项目路径**: `D:\06_Source Code\视觉软件（vision pro）\VisionInspectionWpf`

---

## 1. 项目概览

| 项目 | 说明 |
|------|------|
| **名称** | VisionInspectionWpf |
| **技术栈** | C# + .NET Framework 4.8 + WPF + Cognex VisionPro 9.0 |
| **AI 推理** | ONNX Runtime DirectML（YOLO11），AMD GPU 加速 |
| **定位** | 机器视觉检测系统，支持外观缺陷检测（YOLO）+ 精确定位/测量/读码（VisionPro） |
| **输出** | `VisionInspection.exe`（x64） |

### 三种检测模式

| 模式 | UI 显示名 | 说明 | 管线 |
|------|----------|------|------|
| **VisionPro** | 传统算法检测 | 传统视觉工具（定位/测量/读码） | VPP ToolBlock 运行 → 判定 |
| **YOLO** | 深度学习检测 | 深度学习外观缺陷检测 | ONNX 推理 → 逐类阈值判定 |
| **Hybrid** | 传统算法+深度学习检测 | YOLO 筛查 + VisionPro 精确测量 | YOLO 异步推理 → VPP 运行 → 综合判定 → 同图叠加显示 |

---

## 2. 目录结构

```
VisionInspectionWpf/
├── Models/
│   ├── Enums.cs              # 所有枚举（DetectionMode, RunMode, InspectionVerdict 等）
│   ├── AppSettings.cs        # 应用设置（含 Stations 列表 + StationLayoutColumns）
│   ├── StationConfig.cs      # 工位配置（Name, DetectionMode, ImageSource）
│   ├── InspectionResult.cs   # 检测结果（含 YOLO 字段 + StationIndex/StationName）
│   ├── Recipe.cs             # 配方实体
│   ├── LogEntry.cs           # 日志实体
│   ├── User.cs               # 用户实体
│   ├── CommunicationConfig.cs # TCP/串口/Modbus 配置
│   ├── CameraConfig.cs       # 相机配置
│   ├── FtpConfig.cs          # FTP 配置
│   ├── LightConfig.cs        # 光源配置
│   └── best.onnx             # YOLO11 默认模型（CopyToOutputDirectory）
├── Services/
│   ├── VisionService.cs      # VisionPro 核心：CogToolBlock 加载/保存/运行
│   ├── YoloService.cs        # YOLO ONNX 推理：预处理/后处理/Per-Class NMS/判定
│   ├── RecipeService.cs      # 配方管理：Recipes/{配方}/{工位}/DefaultJob.vpp + best.onnx
│   ├── LogService.cs         # NLog 日志服务
│   ├── SimulationImageService.cs # 仿真图像源（单张/序列/视频）
│   ├── CameraService.cs      # 相机服务（海康 MVS / 华睿 MV Viewer）
│   ├── InspectionResultService.cs # 检测结果记录 + 统计
│   ├── CsvExportService.cs   # CSV 导出
│   ├── UserService.cs        # 三级权限（操作员/工程师/管理员）
│   ├── TcpCommunicationService.cs
│   ├── SerialCommunicationService.cs
│   ├── ModbusService.cs / ModbusProtocol.cs
│   ├── LightService.cs
│   ├── FtpUploadService.cs
│   ├── SystemMonitorService.cs
│   ├── MvsCameraProvider.cs  # 海康相机 SDK 封装
│   ├── HuarvCameraProvider.cs # 华睿相机 SDK 封装
│   └── CogAcqFifoToolProvider.cs # VisionPro 采集工具
├── Views/
│   ├── MainWindow.xaml       # 主窗口（动态工位网格 + 右侧面板）
│   ├── MainWindow.xaml.cs    # 主逻辑（~2670 行）
│   ├── YoloParamWindow.xaml  # YOLO 参数设置窗口
│   ├── YoloParamWindow.xaml.cs
│   ├── ToolBlockEditorForm.cs # WinForms 独立 VPP 编辑器窗口
│   ├── LoginDialog.xaml/.cs
│   ├── SettingsWindow.xaml/.cs
│   ├── CameraDialog.xaml/.cs
│   ├── TcpWindow.xaml/.cs / SerialWindow.xaml/.cs
│   ├── ModbusWindow.xaml/.cs
│   ├── LightWindow.xaml/.cs
│   ├── FtpWindow.xaml/.cs
│   └── ResultImageViewer.xaml/.cs
├── Data/
│   └── DatabaseHelper.cs     # SQLite 数据库
├── Config/
│   ├── DefaultJob.vpp        # 默认 VPP 模板（已含 InputImage 端子）
│   └── users.ini             # 用户密码
└── VisionInspectionWpf.csproj
```

### 运行时目录结构（Recipes）

```
bin/Debug/net48/
├── Recipe/                    # 配方根目录
│   └── {配方名}/              # 如 "配方1"
│       └── {工位名}/          # 如 "工位1"、"工位2"
│           ├── *.vpp          # 该工位的 VisionPro 作业（按扩展名索引，多个选最新）
│           └── *.onnx         # 该工位的 YOLO 模型（按扩展名索引，多个选最新）
├── Config/
│   ├── app_settings.json
│   └── users.ini
├── Models/
│   └── best.onnx              # 全局默认模型
├── Data/
│   └── vision_data.db         # SQLite 检测记录
├── RawImages/                 # 相机原图（已废弃 → 改用 Image/在线模式/日期/原图/）
├── ResultImages/              # 检测效果图（已废弃 → 改用 Image/{在线|离线}模式/日期/效果图/）
├── Image/                     # 图像存储根目录（按在线/离线+日期组织）
└── Logs/                      # NLog 日志文件
```

---

## 3. 架构关键设计决策

### 3.1 多工位架构（核心）

每个工位独立持有自己的服务实例：

```csharp
// MainWindow.xaml.cs 中的字典
Dictionary<int, VisionService> _visionServices  // 每个 VPP 工位独立 VisionService
Dictionary<int, YoloService> _yoloServices      // 每个 YOLO 工位独立 YoloService（共享 ONNX 模型文件）
Dictionary<int, StationCellInfo> _stationCells  // UI 控件引用
```

**为什么 VisionService 每工位一个？** CogToolBlock.Run() 非线程安全，每个工位必须有自己的 CogToolBlock 实例。

**为什么 YoloService 每工位一个？** 每个工位可能有独立的 `best.onnx` 模型文件和独立的参数配置（阈值/上限/良品模式）。

### 3.2 兼容引用

```csharp
private VisionService _visionService;  // 始终指向 _visionServices[0]
private YoloService _yoloService;      // 始终指向 _yoloServices[0]
private CogRecordDisplay _cogDisplay;  // 始终指向 _stationCells[0].Display
```

旧代码中很多地方用这三个引用，不要删除它们。

### 3.3 配方 → 工位 目录映射

```
GetStationDir(station) → Recipe/{当前配方}/{工位名}/
GetStationVppPath(station) → Recipe/{当前配方}/{工位名}/*.vpp（按扩展名索引，多个选最新日期）
GetStationModelPath(station) → Recipe/{当前配方}/{工位名}/*.onnx（按扩展名索引，多个选最新日期）
```

如果工位目录下没有对应文件，回退到全局默认（`Config/DefaultJob.vpp` 和 `Models/best.onnx`）。

### 3.4 检测模式筛选运行

工具栏选择检测模式后，运行按钮仅执行匹配的工位：
- 传统算法检测 → 只运行 VisionPro 工位，同时禁用深度学习检测模块面板
- 深度学习检测 → 只运行 YOLO 工位，同时禁用传统算法检测模块面板
- 传统算法+深度学习检测 → 运行全部工位，两个模块面板都可用

### 3.4 图像源

| ImageSource 值 | 含义 |
|----------------|------|
| `"shared"` | 共用主图（工具栏打开的图片，所有工位显示同一张） |
| 文件路径 | 该工位独立图片（通过 `GetStationImage()` 加载） |
| 文件夹路径 | 该工位独立图片序列（取第一张） |

`RefreshAllStationDisplays(img)` — 向所有 `ImageSource == "shared"` 的工位推送图像。

---

## 4. 关键文件详解

### 4.1 MainWindow.xaml.cs（~2670 行）

**构造函数**: `LoadAppSettings()` → `InitializeServices()` → `WireEvents()`

**OnLoaded()**: 恢复配方 → 加载 VPP → `RebuildStationGrid()` → 预热 YoloService[0] → 恢复检测模式 ComboBox

**多工位核心方法**:
| 方法 | 作用 |
|------|------|
| `RebuildStationGrid()` | 清空 StationGrid，按 Stations 数量和列数重建网格 |
| `CreateStationCell(station, index)` | 创建单个工位的 UI（控制栏 + CogRecordDisplay） |
| `GetVisionService(int)` | 获取/创建工位的 VisionService，加载对应 VPP |
| `GetYoloService(int)` | 获取/创建工位的 YoloService，加载对应模型 |
| `GetStationImage(StationConfig)` | 获取工位图像（共用/独立单张/独立文件夹） |
| `EnsureStationRecipe(StationConfig)` | 确保 `Recipes/{配方}/{工位}/` 目录存在并复制默认文件 |
| `RenameStationFolder(old, new)` | 重命名工位时同步所有配方目录下的文件夹 |
| `RemoveStation(index)` | 删除工位：释放 ActiveX + 清理服务 + 重建网格 |
| `RefreshModuleStationCombos()` | 刷新右侧 VPP/YOLO 工位选择下拉框 |
| `RefreshStationDisplay()` | 配方切换后：释放所有旧服务 + 重建网格 |
| `RefreshAllStationDisplays(img)` | 共用图像源工位推送实时画面 |

**运行分发**:
| 方法 | 作用 |
|------|------|
| `RunOnce()` | 遍历 Stations，按各自 DetectionMode 分发 |
| `RunVisionProOnce(vs, image, display, station)` | 参数化版 VPP 管线 |
| `RunYoloOnce(image, display, station)` | 参数化版 YOLO 管线 |
| `RunHybridOnce()` | 混合管线（async，YOLO 推理不阻塞 UI） |

**显示策略**（Critical）:
- VisionPro 模式：`display.Record = runRecord`（VPP 自带叠加图形）
- YOLO 模式：`display.Record = null` + `display.Image = displayImage` + `InteractiveGraphics`（手动画框）
- Hybrid 模式：先清 InteractiveGraphics → 加 YOLO 框 → 最后设 Record，触发一次性渲染
  - **顺序很重要**：Record 设完后再改 InteractiveGraphics 会触发重绘，画面可能被覆盖

### 4.2 VisionService.cs（509 行）

**关键方法**:
| 方法 | 作用 |
|------|------|
| `EnsureDefaultJob(vppPath)` | 加载 VPP 或创建新作业（含 `EnsureInputImageTerminal()`） |
| `SetInputImage(ICogImage)` | 设置 ToolBlock 的 InputImage 端子 |
| `RunOnce()` | 运行 ToolBlock，收集变量+错误，判定 OK/NG |
| `EnsureInputImageTerminal()` | 自动检查并添加 ICogImage 输入端子 |
| `GetLastRunRecord()` | 返回最后一次运行的图形记录（含叠加图形） |
| `GetToolBlockVariables()` | 收集所有输入/输出端子变量 |

**VPP 保存安全机制**：
- 保存前检查 ToolBlock.Tools.Count，若为 0 则拒绝覆盖（防止空作业覆盖有效 VPP）
- 自动备份最近 5 个版本到 `.vpp_backup/` 目录

### 4.3 YoloService.cs（545 行）

**关键字段**:
```csharp
HashSet<string> NonDefectClassNames = {"liangpin"};  // 非缺陷类别
bool UseLiangpinMode;           // 良品判定模式开关
double LiangpinThreshold;       // 良品阈值（默认 0.85）
Dictionary<string, double> _classThresholds;  // 每类判定阈值
Dictionary<string, int> _classMaxCounts;      // 每类数量上限
```

**Per-Class NMS**: `PostprocessOutput()` 将检测结果按 ClassId 分组，每组独立执行 NMS，避免 liangpin 框压制缺陷框。

**关键 Bug 修复**: YOLO11 ONNX 输出的 class scores 已包含 objectness，**不需要再乘 `output[0,4,i]`**（之前这个 bug 导致只有 duojiao 被检出）。

**坐标还原**: `_lastScale/_lastPadX/_lastPadY` 在 `PreprocessImage()` 中保存，`PostprocessOutput()` 中用于 letterbox → 原图坐标转换。

**判定逻辑 `IsOK()`**:
1. 无检出 → OK
2. 良品模式 → 仅看 liangpin，有任一 ≥ LiangpinThreshold → OK
3. 缺陷模式 → 逐类检查：置信度 ≥ 阈值 的数量 ≥ 上限 → NG

### 4.4 RecipeService.cs（322 行）

**结构**: `Recipes/{配方名}/{工位名}/DefaultJob.vpp + best.onnx`

**关键方法**:
| 方法 | 作用 |
|------|------|
| `RestoreFromSettings(name)` | 恢复上次配方，不存在则自动选第一个 |
| `CreateRecipe/CopyRecipe/RenameRecipe/DeleteRecipe` | CRUD |
| `SwitchRecipe(name)` | 切换配方（触发 OnRecipeChanged 事件 → RefreshStationDisplay） |
| `GetNextRecipeName()` | 返回 "配方1", "配方2"... |
| `EnsureDefaultVpp()` | 优先返回 `Recipes/{当前配方}/工位1/DefaultJob.vpp`，否则回退 Config 模板 |

**注意**: 配方切换时 MainWindow 的 `RefreshStationDisplay()` 会释放所有 VisionService/YoloService 并重建网格。这是重量级操作。

---

## 5. UI 布局（MainWindow.xaml）

```
Row 0: 菜单栏（文件/视觉工具/配方/通讯/用户/设置/帮助）
Row 1: 工具栏（打开图片/文件夹 | 运行一次/连续/停止 | 检测模式 | +新工位 | 收起面板 | 运行模式 | 配方ComboBox）
Row 2: 主内容区
  ├── Column 0 (*): StationGrid（动态网格，代码创建 Cell）
  └── Column 1 (300px, Name="RightPanelCol"): 右侧面板
       ├── 当班统计（OK/NG/总数/良率/耗时 + YOLO 行）
       ├── 柱状图
       └── 模块操作面板
            ├── VPP 模块（工位选择 + 运行/编辑）
            └── YOLO 模块（工位选择 + 运行/编辑）
Row 3: 日志 DataGrid
Row 4: 状态栏
```

### 每个 StationCell 结构

```
Grid
├── Row 0: 控制栏 Border
│   └── StackPanel
│       ├── TextBox (工位名称，可编辑，LostFocus 时自动重命名文件夹)
│       ├── TextBlock (模式标签：VPP/YOLO)
│       ├── Button (共用/独立 切换)
│       ├── Button (📂 更换图像源)
│       └── Button (✕ 删除工位)
└── Row 1: 图像区 Border
    └── WindowsFormsHost → CogRecordDisplay
```

---

## 6. YOLO 参数窗口（YoloParamWindow）

**打开方式**: 工具栏 `CmbDetectionMode` 选 YOLO 模式 → 工具栏会出现 `⚙ YOLO参数` 按钮，或通过右侧 YOLO 模块的「✏ 编辑」按钮

**功能**:
- 良品判定模式开关 + liangpin 阈值
- 每类缺陷的行：类别名 | 判定阈值 TextBox | 数量上限 TextBox | 保存按钮
- 「全部保存」按钮（遍历所有行保存）

---

## 7. 相机配置窗口

- 左右分栏：左侧 900px CogRecordDisplay 实时预览，右侧参数面板
- SDK 开关（默认仅 Cognex，勾选展开海康/华睿）
- 序列号下拉、采集模式（连续/触发）、📷 单帧采集按钮
- 用户自定义相机名称读取（在 MVS/华睿/VisionPro 中设置的名称）

## 8. 标定模块（待开发，需求已确认）

### 8.1 需求概述

两种场景：标定轴、标定机械手（眼在手外，相机固定在上方或下方，机械手移动到视野内）

### 8.2 标定流程

**九点平移标定（9点）：**
```
机械手走3×3网格 → 每点拍图 → VPP找目标特征点 → 记录物理坐标(X,Y,R)+图像坐标(X,Y)
→ 最小二乘法 FitAffineTransform → 输出仿射矩阵（Dx, Dy, Angle, Scale）
```

**五点旋转标定（5点）：**
```
机械手绕中心旋转5个角度 → 每点拍图 → VPP找目标特征点 → 记录物理坐标+图像坐标
→ 拟合旋转圆心（Tool中心）→ 计算工具偏移 → 修正仿射矩阵
```

### 8.3 UI 布局

```
┌─ 标定窗口 1400×900 ───────────────────────────────────────────────┐
│ ┌─ 左侧：预览（*比例）──┐ ┌─ 右侧：控制面板（400px）────────────┐ │
│ │                       │ │ 工位选择：[ComboBox]                 │ │
│ │    CogRecordDisplay   │ │ 图像源：  ○ 离线导入  ○ 在线取图     │ │
│ │                       │ │ 标定类型：○ 九点标定  ○ 旋转标定     │ │
│ │                       │ │ 步距(mm)：[TextBox]  角度(°)：[TB]  │ │
│ │                       │ ├─────────────────────────────────────┤ │
│ │                       │ │ 当前点：Move3 / 9                   │ │
│ │                       │ │ 物理坐标：X=[  ] Y=[  ] R=[  ]     │ │
│ │                       │ │ [📷 取图] [▶ 运行VPP]               │ │
│ │                       │ │ [◀ 上一点] [下一点 ▶] [✏ 编辑VPP]  │ │
│ │                       │ ├─────────────────────────────────────┤ │
│ │                       │ │ 标定结果：                          │ │
│ │                       │ │ 矩阵：Dx=  Dy=  Angle=  Scale=     │ │
│ │                       │ │ RMSE：X±  Y±  um                   │ │
│ │                       │ │ [🧮 计算矩阵] [💾 保存] [📊 导出]   │ │
│ └───────────────────────┘ └─────────────────────────────────────┘ │
│ ┌─ 底部：DataGrid 历史标定记录 ──────────────────────────────────┐ │
│ │ 时间 | 工位 | 类型 | 矩阵(Dx,Dy,Angle) | 最大误差(um) | 操作人  │ │
│ └────────────────────────────────────────────────────────────────┘ │
└──────────────────────────────────────────────────────────────────┘
```

### 8.4 数据存储

**calib.json**（`Recipe/{配方}/{工位}/calib.json`）：
```json
{
  "MoveCCDList": [{X,Y}, ...],   // 9个图像坐标
  "MoveXYRList": [{X,Y,R}, ...], // 9个物理坐标
  "RotateCCDList": [{X,Y}, ...], // 5个图像坐标
  "RotateXYRList": [{X,Y,R}, ...], // 5个物理坐标
  "MatCamera": {Dx, Dy, Angle, Scale}, // 仿射矩阵
  "MatTool": {X, Y, R},           // 工具偏移
  "RMSE_X": 0.0, "RMSE_Y": 0.0, // 误差
  "CalibratedAt": "2026-07-16 23:00"
}
```

**SQLite 标定记录表**（DatabaseHelper 新增）：
```sql
CREATE TABLE CalibrationRecords (
  Id INTEGER PRIMARY KEY AUTOINCREMENT,
  Time TEXT, StationName TEXT, RecipeName TEXT,
  CalibType TEXT,  -- "NinePoint" / "Rotate"
  MatrixDx REAL, MatrixDy REAL, MatrixAngle REAL,
  RmseX REAL, RmseY REAL, Operator TEXT
)
```

### 8.5 VPP 预置

标定专用 VPP 文件：`Recipe/{配方}/{工位}/CalibJob.vpp`

创建时自动添加：
- 输入端子：`InputImage` (ICogImage) — 接收标定图像
- 输出端子：`Pt` (ICogCoordTransform 或 double[]) — 输出检测到的特征点 X/Y/R

### 8.6 待实现文件

| 文件 | 说明 |
|------|------|
| `Views/CalibrationWindow.xaml/.cs` | 标定主窗口 |
| `Services/CalibrationService.cs` | 仿射矩阵计算、圆心拟合、RMSE |
| `Models/CalibrationRecord.cs` | SQLite 表实体 |
| `Models/CalibData.cs` | calib.json 序列化实体 |
| `Services/VisionService.cs` | +CreateCalibJob() 预置输入输出端子 |
| `Data/DatabaseHelper.cs` | +CreateCalibrationTable() |
| `Views/MainWindow.xaml/.cs` | 菜单栏「视觉工具→标定」入口 |

### 8.7 参考代码

`D:\03个人文件\源码\CellAOIDet_Online20260314\ViaApp_Unload\`
- `FrmAlign_Calib.cs` — 标定窗口逻辑（自动9+5点采集流程）
- `VisionCalib.cs` — VPP 运行和显示
- `VisionAlign.cs` — 仿射矩阵计算（LeastSquareMethod.FitAffineTransform）

### 7.1 需要测试的场景
- [ ] 多工位（2-4 个）同时加载不同图像运行
- [x] 配方切换时工位配置是否正确恢复 → 配方1始终存在+启动自动去重+孤立文件夹清理
- [x] 混合模式下新增工位 → 已改为独立弹窗，不再与检测模式绑定
- [x] 工位名称包含特殊字符时文件夹重命名是否正常 → SanitizeFileName 过滤非法字符
- [x] YOLO 参数窗口修改后参数是否持久化 → v2.4.0 已持久化到 StationConfig→app_settings.json

### 7.2 代码 Debt
- [x] YOLO 参数持久化 → 已保存到 StationConfig (ClassThresholds/ClassMaxCounts/UseLiangpinMode/LiangpinThreshold)
- [ ] `MainWindow.xaml.cs` 过长（~2750 行），可拆分为多个 partial class 文件
- [ ] `_operatorDisplay`（操作员窗口）的 YOLO 显示未适配多工位
- [ ] 工位统计面板未实现（只有全局统计，没有每工位独立计数）
- [x] Hybrid 模式 `RunHybridOnce()` → 已删除，改为工位各自独立运行
- [x] VPP 编辑器保存 Bug → 已修复（_editingVisionService + GetEditedToolBlock + SyncFromEditor）
- [x] 独立图片工位不刷新 → 已修复（Image 先于 Record 设置 + _inRunCycle 防覆盖）
- [x] Recipes → Recipe 路径修正 → 已完成（扩展名索引）

### 7.3 构建注意事项
- 编译前确保没有 `VisionInspection.exe` 进程残留：`Stop-Process -Name 'VisionInspection' -Force`
- 首次运行前删除 `bin\Debug\net48\Config\app_settings.json` 以触发 YOLO 默认模式
- VisionPro 9.0 必须已安装，开发环境需要 VisionPro 开发许可证

---

## 8. 开发规范

### 自动批准规则（来自 CLAUDE.md）
以下操作**直接执行，无需确认**：
- 项目目录内的文件读写
- 小型代码修复（变量初始化、空检查、日志修正）
- 仅影响调试/统计/日志输出的代码
- Grep 搜索、Glob 匹配

以下操作**必须暂停询问**：
- 修改 UI 布局（XAML/HTML）
- 主流程逻辑改动
- 网络/IO 核心路径
- 配置文件、密钥、第三方服务调用
- 删除/注释非日志类生产代码

### 需求确认流程
修改前先列出结构化确认清单（改动范围、影响分析、回滚方案），用户确认后再编码。

---

## 9. NuGet 依赖

| 包 | 版本 | 用途 |
|----|------|------|
| NLog | 4.7.15 | 日志 |
| System.Data.SQLite.Core | 1.0.118 | 本地数据库 |
| Newtonsoft.Json | 13.0.3 | JSON 序列化 |
| Microsoft.ML.OnnxRuntime.DirectML | 1.23.0 | YOLO GPU 推理 |

## 10. 外部 DLL 引用

| DLL | 来源 |
|-----|------|
| Cognex.VisionPro.* (8个) | `C:\Program Files\Cognex\VisionPro\ReferencedAssemblies\` |
| MvCameraControl.Net.dll | `D:\软件安装\MVS\Development\DotNet\win64\` |
| MVSDK_Net.dll + CLIDelegate.dll | `D:\软件安装\MV Viewer\Development\DOTNET DLL\IMV\DOTNET_4.0\x64\` |

---

## 11. 代码修改记录

### 2026-07-26：VPP 保存安全

- 范围：仅调整 `Services/VisionService.cs` 的 `SaveJob()` 保护条件，并记录本次变更；未修改其他功能模块。
- 根因：`EnsureDefaultJob()` 会为新的 `CogToolBlock` 创建默认 `InputImage` 端子。此前保存保护额外要求“输入端子数为 0”，使“已有有效 VPP 且工具数为 0”的空作业因默认端子存在而能覆盖磁盘文件。
- 修改前 → 修改后：`diskSize > 100 && hasNoTools && hasNoInputs` → `diskSize > 100 && hasNoTools`。默认输入端子不再构成空工具块覆盖已有 VPP 的豁免条件。
- 验证：
  - 修改前的静态失败用例命中被输入端子条件绕过的保护；修改后断言通过。
  - 已执行 `dotnet build VisionInspectionWpf.sln --no-restore --configuration Debug -p:Platform="Any CPU"`，结果为 0 个错误、4 个既有 CS0414 未使用字段警告。
  - Claude Code 只读审查尚未完成：在用户确认工作区已信任后再次调用 CLI，仍同时输出本机信任提示，并因 API 账户余额不足（402 Insufficient Balance）在审查前终止；未生成审查结论，也未修改文件。根据总协调规则，本模块不单独重试审查，待全部功能改造完成后统一审查、按意见修正（如有）、复编译并确认最终提交范围。
