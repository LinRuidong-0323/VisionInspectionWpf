using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Forms.Integration;
using System.Windows.Media;
using Cognex.VisionPro;
using Cognex.VisionPro.Display;
using VisionInspection.Data;
using VisionInspection.Models;
using VisionInspection.Services;

namespace VisionInspection.Views
{
    public partial class MainWindow : Window
    {
        // ============ 服务 ============
        private LogService _logService;
        private VisionService _visionService;  // 兼容旧代码，指向默认工位的 VisionService
        private SimulationImageService _simImageService;
        private TcpCommunicationService _tcpService;
        SerialCommunicationService _serialService;
        private UserService _userService;
        private SystemMonitorService _systemMonitor;
        private InspectionResultService _resultService;
        private RecipeService _recipeService;
        private CsvExportService _csvExportService;
        private CameraService _cameraService;
        private ModbusService _modbusService;
        private LightService _lightService;
        private FtpUploadService _ftpService;
        private YoloService _yoloService;
        private DatabaseHelper _db;
        private TcpConfig _tcpConfig;
        private SerialConfig _serialConfig;
        private AppSettings _appSettings;

        // ============ 多工位 ============
        private Dictionary<int, VisionService> _visionServices = new Dictionary<int, VisionService>();
        private Dictionary<int, YoloService> _yoloServices = new Dictionary<int, YoloService>();
        private Dictionary<int, StationCellInfo> _stationCells = new Dictionary<int, StationCellInfo>();

        // ============ VisionPro 控件 ============
        private CogRecordDisplay _cogDisplay;  // 兼容旧代码，指向第一个工位的 Display

        // ============ 子窗口 ============
        private TcpWindow _tcpWindow;
        private SerialWindow _serialWindow;
        private ToolBlockEditorForm _editorForm;

        // ============ 日志 ============
        private ObservableCollection<LogRow> _logRows = new ObservableCollection<LogRow>();
        private bool _logPaused;
        private bool _filterInfo = true, _filterWarn = true, _filterError = true, _filterDebug = false;
        private bool _saveImageEnabled = true;
        private bool _saveRawImage = true;

        // ============ 状态 ============
        private bool _isRunning;
        private bool _inRunCycle;  // 正在执行 RunOnce 循环中，禁止自动刷新画面
        private bool _folderFirstRun = true; // 文件夹模式下，第一次运行不切图
        private string _lastImagePath;
        private string _lastFolderPath;
        private readonly List<string> _notifications = new List<string>();
        private System.Timers.Timer _lockTimer;

        // ============ YOLO 统计累加 ============
        private int _yoloOkCount;
        private int _yoloNgCount;
        private double _lastYoloCycleTimeMs;
        private string _lastYoloDefectTypes = "--";

        // ============ VPP 编辑器跟踪 ============
        private VisionService _editingVisionService;  // 当前正在编辑的 VisionService（修复保存到错误工位的 Bug）

        // ================================================================
        // 多工位：VisionService 管理
        // ================================================================

        /// <summary>获取指定工位的 VisionService，如不存在则自动创建并加载工位 VPP</summary>
        private VisionService GetVisionService(int stationIndex)
        {
            if (!_visionServices.TryGetValue(stationIndex, out var svc))
            {
                svc = new VisionService(_logService);
                _visionServices[stationIndex] = svc;

                // 加载该工位的 VPP（Recipes/{工位名}/DefaultJob.vpp）
                var station = _appSettings.Stations?.Find(s => s.Index == stationIndex);
                string vppPath = GetStationVppPath(station);
                try
                {
                    svc.EnsureDefaultJob(vppPath);
                }
                catch { }

                // 同步事件到默认的 _visionService（保持兼容）
                if (stationIndex == 0)
                {
                    _visionService = svc;
                    svc.OnJobChanged += () =>
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            StsJob.Text = "VPP: " + svc.CurrentJobName;
                            if (_editorForm != null && !_editorForm.IsDisposed)
                            {
                                _editorForm.UpdateToolBlock(svc.GetToolBlock());
                                StsJob.Text = "VPP: " + svc.CurrentJobName;
                            }
                        }));
                }
            }
            return svc;
        }

        /// <summary>获取指定工位的 YoloService，如不存在则自动创建并加载该工位模型</summary>
        private YoloService GetYoloService(int stationIndex)
        {
            if (!_yoloServices.TryGetValue(stationIndex, out var svc))
            {
                svc = new YoloService(_logService);
                _yoloServices[stationIndex] = svc;

                var station = _appSettings.Stations?.Find(s => s.Index == stationIndex);
                string modelPath = GetStationModelPath(station);
                svc.LoadModel(modelPath);

                // 从 StationConfig 恢复持久化的 YOLO 参数
                if (station != null)
                {
                    svc.UseLiangpinMode = station.UseLiangpinMode;
                    svc.LiangpinThreshold = station.LiangpinThreshold;
                    if (station.ClassThresholds != null)
                        foreach (var kv in station.ClassThresholds)
                            svc.SetClassThreshold(kv.Key, kv.Value);
                    if (station.ClassMaxCounts != null)
                        foreach (var kv in station.ClassMaxCounts)
                            svc.SetClassMaxCount(kv.Key, kv.Value);
                }

                if (stationIndex == 0)
                    _yoloService = svc;
            }
            return svc;
        }

        /// <summary>当前配方下某工位的目录</summary>
        private string GetStationDir(StationConfig station)
        {
            string recipe = _recipeService.CurrentRecipeName;
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Recipe", recipe, station?.Name ?? "未知");
        }

        /// <summary>获取工位模型路径: Recipe/{配方}/{工位}/*.onnx（多个选最新）</summary>
        private string GetStationModelPath(StationConfig station)
        {
            if (station == null) return GetDefaultModelPath();
            string dir = GetStationDir(station);
            string found = RecipeService.FindOnnxFile(dir);
            return found ?? GetDefaultModelPath();
        }

        /// <summary>获取工位 VPP 路径: Recipe/{配方}/{工位}/*.vpp（多个选最新）</summary>
        private string GetStationVppPath(StationConfig station)
        {
            if (station == null) return _recipeService.EnsureDefaultVpp();
            string dir = GetStationDir(station);
            string found = RecipeService.FindVppFile(dir);
            if (!string.IsNullOrEmpty(found)) return found;
            return _recipeService.EnsureDefaultVpp();
        }

        /// <summary>获取全局默认模型路径</summary>
        private string GetDefaultModelPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Models", "best.onnx");
        }

        /// <summary>确保工位配方文件夹存在: Recipe/{当前配方}/{工位名}/</summary>
        private void EnsureStationRecipe(StationConfig station)
        {
            if (station == null) return;
            string dir = GetStationDir(station);
            try
            {
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                    _logService?.Info(LogCategory.SYSTEM, "System",
                        string.Format("创建工位配方目录: {0}", dir));
                }

                // 如果目录下没有任何 .vpp 文件，复制默认模板（用工位名作为文件名前缀）
                string foundVpp = RecipeService.FindVppFile(dir);
                if (string.IsNullOrEmpty(foundVpp))
                {
                    string defaultVpp = _recipeService.EnsureDefaultVpp();
                    if (File.Exists(defaultVpp))
                    {
                        // 用工位名做前缀，如 "工位1_DefaultJob.vpp"，区分不同工位
                        string safeName = SanitizeFileName(station.Name);
                        string destVpp = Path.Combine(dir, safeName + "_DefaultJob.vpp");
                        File.Copy(defaultVpp, destVpp, false);
                        _logService?.Info(LogCategory.SYSTEM, "System",
                            string.Format("已复制默认 VPP 到: {0}", destVpp));
                    }
                }

                // 如果目录下没有任何 .onnx 文件，复制默认模型（用前缀区分）
                string foundOnnx = RecipeService.FindOnnxFile(dir);
                if (string.IsNullOrEmpty(foundOnnx))
                {
                    string defaultModel = GetDefaultModelPath();
                    if (File.Exists(defaultModel))
                    {
                        string safeName = SanitizeFileName(station.Name);
                        string destModel = Path.Combine(dir, safeName + "_best.onnx");
                        File.Copy(defaultModel, destModel, false);
                        _logService?.Info(LogCategory.SYSTEM, "System",
                            string.Format("已复制默认模型到: {0}", destModel));
                    }
                }
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.SYSTEM, "System",
                    string.Format("创建工位配方失败 [{0}]: {1}", station.Name, ex.Message));
            }
        }

        /// <summary>重命名工位文件夹（在所有配方目录下执行）</summary>
        private void RenameStationFolder(string oldName, string newName)
        {
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) || oldName == newName)
                return;
            string baseDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Recipe");
            try
            {
                foreach (var recipeDir in Directory.GetDirectories(baseDir))
                {
                    string oldDir = Path.Combine(recipeDir, oldName);
                    string newDir = Path.Combine(recipeDir, newName);
                    if (Directory.Exists(oldDir) && !Directory.Exists(newDir))
                        Directory.Move(oldDir, newDir);
                }
                _logService?.Info(LogCategory.SYSTEM, "System",
                    string.Format("工位文件夹已重命名: {0} → {1}", oldName, newName));
            }
            catch (Exception ex)
            {
                _logService?.Warn(LogCategory.SYSTEM, "System",
                    string.Format("重命名工位文件夹失败: {0}", ex.Message));
            }
        }

        // ================================================================
        // 多工位：动态网格构建
        // ================================================================

        /// <summary>根据 Stations 配置重建工位网格</summary>
        private void RebuildStationGrid()
        {
            // 确保至少有一个默认工位，且名称唯一
            if (_appSettings.Stations == null || _appSettings.Stations.Count == 0)
            {
                _appSettings.Stations = new System.Collections.Generic.List<StationConfig>
                {
                    new StationConfig { Index = 0, Name = "工位1", DetectionMode = _appSettings.DetectionMode, ImageSource = "shared" }
                };
            }

            // 修复重复名称（历史遗留问题）
            var usedNames = new HashSet<string>();
            foreach (var st in _appSettings.Stations)
            {
                if (!usedNames.Add(st.Name))
                {
                    // 名称重复，自动重命名
                    int suffix = 2;
                    string newName;
                    do { newName = st.Name + "_" + (suffix++); }
                    while (usedNames.Contains(newName));
                    _logService?.Warn(LogCategory.SYSTEM, "System",
                        string.Format("工位名 '{0}' 重复，自动重命名为 '{1}'", st.Name, newName));
                    st.Name = newName;
                    usedNames.Add(newName);
                }
            }

            // 确保每个工位的配方文件夹存在
            foreach (var station in _appSettings.Stations)
                EnsureStationRecipe(station);

            int count = _appSettings.Stations.Count;

            // 确定网格行列
            int cols = _appSettings.StationLayoutColumns > 0
                ? _appSettings.StationLayoutColumns
                : count <= 1 ? 1 : count <= 2 ? 2 : count <= 4 ? 2 : 3;
            int rows = (count + cols - 1) / cols;

            // 清理旧控件（释放 ActiveX 资源）
            foreach (var cell in _stationCells.Values)
            {
                try
                {
                    cell.Host.Child = null;
                    cell.Display?.Dispose();
                }
                catch { }
            }
            _stationCells.Clear();

            StationGrid.Children.Clear();
            StationGrid.RowDefinitions.Clear();
            StationGrid.ColumnDefinitions.Clear();

            for (int r = 0; r < rows; r++)
                StationGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            for (int c = 0; c < cols; c++)
                StationGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            for (int i = 0; i < count; i++)
            {
                var station = _appSettings.Stations[i];
                int row = i / cols;
                int col = i % cols;

                var cell = CreateStationCell(station, i);
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, col);
                StationGrid.Children.Add(cell);
            }

            // 更新兼容引用（确保指向 index 0 的服务）
            if (_appSettings.Stations.Count > 0)
            {
                var st0 = _appSettings.Stations[0];
                if (st0.DetectionMode == DetectionMode.VisionPro)
                    _visionService = GetVisionService(0);
                else if (st0.DetectionMode == DetectionMode.Yolo)
                    _yoloService = GetYoloService(0);
            }
            if (_stationCells.TryGetValue(0, out var firstCell))
                _cogDisplay = firstCell.Display;

            RefreshModuleStationCombos();
            SaveAppSettings();
        }

        /// <summary>创建单个工位的 UI Cell（含控制栏 + 图像区）</summary>
        private Grid CreateStationCell(StationConfig station, int index)
        {
            var cellGrid = new Grid();
            cellGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });   // 控制栏
            cellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 图像区

            // ---- Row 0: 控制栏 ----
            var headerBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0xE8, 0xE8, 0xE8)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xCC, 0xCC, 0xCC)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 2, 4, 2)
            };
            var headerPanel = new StackPanel { Orientation = Orientation.Horizontal };

            // 工位名称（可编辑）
            var txtName = new TextBox
            {
                Text = station.Name,
                Width = 80,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                VerticalContentAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            int capturedIndex = index;
            string oldName = station.Name;
            txtName.LostFocus += (s, e) =>
            {
                string newName = txtName.Text.Trim();
                if (string.IsNullOrEmpty(newName) || newName == oldName) return;
                RenameStationFolder(oldName, newName);
                station.Name = newName;
                oldName = newName; // 下次修改用新名做 oldName
                SaveAppSettings();
            };
            headerPanel.Children.Add(txtName);

            // 工位模式标签（只读，由新增工位时决定）
            string modeLabel = station.DetectionMode == DetectionMode.Yolo ? "深度学习" : "传统算法";
            var txtMode = new TextBlock
            {
                Text = modeLabel,
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = station.DetectionMode == DetectionMode.Yolo
                    ? new SolidColorBrush(Color.FromRgb(0x6A, 0x0D, 0xAD))
                    : new SolidColorBrush(Color.FromRgb(0x00, 0x78, 0xD7)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0),
                MinWidth = 35
            };
            headerPanel.Children.Add(txtMode);

            // 图像源：先声明 📂 按钮（toggle 事件中需要引用）
            bool isShared = station.ImageSource == "shared";
            var btnPickImage = new Button
            {
                Content = "📂",
                Width = 32,
                Height = 24,
                FontSize = 12,
                Padding = new Thickness(2),
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = "更换独立图像源（单张图片或文件夹）",
                Visibility = isShared ? Visibility.Collapsed : Visibility.Visible
            };
            btnPickImage.Click += (s, e) =>
            {
                var dlg = new ImageSourceDialog(station.ImageSource)
                {
                    Owner = this,
                    LastImagePath = _lastImagePath,
                    LastFolderPath = _lastFolderPath
                };
                if (dlg.ShowDialog() == true)
                {
                    station.ImageSource = dlg.ImageSource;
                    station.FolderImageIndex = 0; // 重新选择后重置索引

                    // 更新记忆路径
                    if (!string.IsNullOrEmpty(dlg.ImageSource) && dlg.ImageSource != "shared")
                    {
                        if (dlg.IsFolder)
                            _lastFolderPath = dlg.ImageSource;
                        else
                            _lastImagePath = dlg.ImageSource;
                    }

                    _logService?.Info(LogCategory.CAMERA, "System",
                        string.Format("{0}: 独立图像源 = {1}", station.Name, dlg.ImageSource));
                    SaveAppSettings();
                }
            };

            // 图像源：共用/独立 状态显示 + 点击弹出设置弹窗
            var btnToggleSource = new Button
            {
                Content = isShared ? "🔗 共用" : "📷 独立",
                FontSize = 10,
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(0, 0, 2, 0),
                ToolTip = "点击设置图像源（共用/独立）"
            };
            btnToggleSource.Click += (s, e) =>
            {
                var dlg = new ImageSourceDialog(station.ImageSource)
                {
                    Owner = this,
                    LastImagePath = _lastImagePath,
                    LastFolderPath = _lastFolderPath
                };
                if (dlg.ShowDialog() == true)
                {
                    station.ImageSource = dlg.ImageSource;
                    station.FolderImageIndex = 0; // 重新选择图像源后重置索引
                    isShared = station.ImageSource == "shared";
                    btnToggleSource.Content = isShared ? "🔗 共用" : "📷 独立";
                    btnPickImage.Visibility = isShared ? Visibility.Collapsed : Visibility.Visible;

                    // 更新记忆路径
                    if (!isShared)
                    {
                        if (dlg.IsFolder)
                            _lastFolderPath = dlg.ImageSource;
                        else
                            _lastImagePath = dlg.ImageSource;
                    }

                    _logService?.Info(LogCategory.CAMERA, "System",
                        string.Format("{0}: 图像源 = {1}", station.Name,
                        isShared ? "共用" : dlg.ImageSource));
                    SaveAppSettings();
                }
            };
            headerPanel.Children.Add(btnToggleSource);
            headerPanel.Children.Add(btnPickImage);

            // 删除按钮（至少保留 1 个）
            var btnRemove = new Button
            {
                Content = "✕",
                Width = 24,
                Height = 24,
                FontSize = 12,
                Foreground = Brushes.Red,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = "删除此工位",
                HorizontalAlignment = HorizontalAlignment.Right
            };
            btnRemove.Click += (s, e) =>
            {
                if (_appSettings.Stations.Count <= 1)
                {
                    MessageBox.Show("至少保留一个工位", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                RemoveStation(capturedIndex);
            };
            headerPanel.Children.Add(btnRemove);

            headerBorder.Child = headerPanel;
            Grid.SetRow(headerBorder, 0);

            // ---- Row 1: 图像显示区 ----
            var imageBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)),
                Margin = new Thickness(0)
            };
            var host = new System.Windows.Forms.Integration.WindowsFormsHost();
            var display = new CogRecordDisplay { Dock = System.Windows.Forms.DockStyle.Fill };
            display.HandleCreated += (s2, ev2) => { display.AutoFit = true; };
            host.Child = display;
            imageBorder.Child = host;
            Grid.SetRow(imageBorder, 1);

            cellGrid.Children.Add(headerBorder);
            cellGrid.Children.Add(imageBorder);

            // 存入字典
            _stationCells[index] = new StationCellInfo
            {
                Host = host,
                Display = display,
                NameTextBox = txtName,
            };

            return cellGrid;
        }

        /// <summary>新增工位（弹窗选择模式和图像源）</summary>
        private void BtnAddStation_Click(object sender, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户点击新增工位按钮");
            var dlg = new NewStationDialog { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                int newIndex = _appSettings.Stations.Count;

                // ★ 确保工位名唯一（避免删加工位后命名重复导致共享 VPP 文件）
                int maxNum = 0;
                foreach (var s in _appSettings.Stations)
                {
                    if (s.Name.StartsWith("工位") && int.TryParse(s.Name.Substring(2), out int n) && n > maxNum)
                        maxNum = n;
                }
                string uniqueName = "工位" + (maxNum + 1);

                var newStation = new StationConfig
                {
                    Index = newIndex,
                    Name = uniqueName,
                    DetectionMode = dlg.SelectedMode,
                    ImageSource = dlg.SelectedImageSource,
                    Addresses = dlg.Addresses ?? new System.Collections.Generic.List<string>(),
                    FolderImageIndex = 0
                };
                _appSettings.Stations.Add(newStation);

                // 如果选择了独立图片，弹出图像源选择
                if (newStation.ImageSource != "shared")
                {
                    var imgDlg = new ImageSourceDialog("")
                    {
                        Owner = this,
                        LastImagePath = _lastImagePath,
                        LastFolderPath = _lastFolderPath
                    };
                    if (imgDlg.ShowDialog() == true)
                    {
                        newStation.ImageSource = imgDlg.ImageSource;
                        newStation.FolderImageIndex = 0; // 重新导入重置索引
                        // 更新记忆路径
                        if (imgDlg.IsFolder)
                            _lastFolderPath = imgDlg.ImageSource;
                        else
                            _lastImagePath = imgDlg.ImageSource;
                    }
                }

                // 创建配方文件夹
                EnsureStationRecipe(newStation);

                RebuildStationGrid();
                _logService?.Info(LogCategory.SYSTEM, "System",
                    string.Format("已添加工位: {0} ({1})", uniqueName, dlg.SelectedMode));
            }
        }

        /// <summary>删除工位</summary>
        private void RemoveStation(int index)
        {
            _logService?.Info(LogCategory.SYSTEM, "System",
                string.Format("删除工位 index={0}, 当前共{1}个工位", index, _appSettings.Stations.Count));
            // 释放 ActiveX 资源
            if (_stationCells.TryGetValue(index, out var cell))
            {
                try
                {
                    cell.Host.Child = null;
                    cell.Display?.Dispose();
                }
                catch { }
                _stationCells.Remove(index);
            }

            // 释放 VisionService
            if (_visionServices.TryGetValue(index, out var vs))
            {
                vs.Dispose();
                _visionServices.Remove(index);
            }

            // 释放 YoloService
            if (_yoloServices.TryGetValue(index, out var ys))
            {
                ys.Dispose();
                _yoloServices.Remove(index);
            }

            // 移除配置
            _appSettings.Stations.RemoveAll(s => s.Index == index);

            // 重新索引
            for (int i = 0; i < _appSettings.Stations.Count; i++)
                _appSettings.Stations[i].Index = i;

            // ★ 关键修复：清除所有服务字典（索引已变，旧服务必须释放重建）
            foreach (var kv in _visionServices) kv.Value.Dispose();
            foreach (var kv in _yoloServices) kv.Value.Dispose();
            _visionServices.Clear();
            _yoloServices.Clear();
            // 清除兼容引用，强制 RebuildStationGrid 后重新创建
            _visionService = null;
            _yoloService = null;
            _editingVisionService = null;

            RebuildStationGrid();
            _logService?.Info(LogCategory.SYSTEM, "System", string.Format("已删除工位 {0}", index));
        }

        /// <summary>收起/展开右侧面板</summary>
        private void BtnToggleRightPanel_Click(object sender, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 切换右侧面板");
            if (RightPanelCol.Width.Value > 0)
            {
                RightPanelCol.Width = new GridLength(0);
                BtnToggleRightPanel.Content = "◀ 展开面板";
            }
            else
            {
                RightPanelCol.Width = new GridLength(300);
                BtnToggleRightPanel.Content = "▶ 收起面板";
            }
        }

        /// <summary>刷新右侧 VPP/YOLO 工位选择 ComboBox</summary>
        private void RefreshModuleStationCombos()
        {
            CmbVppStation.Items.Clear();
            CmbYoloStation.Items.Clear();
            if (_appSettings.Stations == null) return;

            foreach (var st in _appSettings.Stations)
            {
                var item = new ComboBoxItem { Content = st.Name, Tag = st.Index };
                if (st.DetectionMode == DetectionMode.VisionPro)
                    CmbVppStation.Items.Add(item);
                else
                    CmbYoloStation.Items.Add(item);
            }
            if (CmbVppStation.Items.Count > 0) CmbVppStation.SelectedIndex = 0;
            if (CmbYoloStation.Items.Count > 0) CmbYoloStation.SelectedIndex = 0;
        }

        /// <summary>VPP 模块 - 运行选中工位</summary>
        private void BtnVppRun_Click(object sender, RoutedEventArgs e)
        {
            var sel = CmbVppStation.SelectedItem as ComboBoxItem;
            if (sel == null) return;
            int idx = (int)sel.Tag;
            var station = _appSettings.Stations.Find(s => s.Index == idx);
            if (station == null || !_stationCells.TryGetValue(idx, out var cell)) return;
            _logService?.Info(LogCategory.JOB, "System",
                string.Format("用户操作: {0} 单独运行传统算法", station.Name));
            var image = GetStationImage(station);
            if (image == null) { ShowInfo("请先加载图片"); return; }
            RunVisionProOnce(GetVisionService(idx), image, cell.Display, station);
        }

        /// <summary>VPP 模块 - 编辑选中工位的 VPP</summary>
        private void BtnVppEdit_Click(object sender, RoutedEventArgs e)
        {
            var sel = CmbVppStation.SelectedItem as ComboBoxItem;
            if (sel == null) return;
            int idx = (int)sel.Tag;
            var vs = GetVisionService(idx);
            if (!vs.IsJobLoaded) { ShowInfo("VPP 未加载"); return; }

            var stationName = _appSettings.Stations.Find(s => s.Index == idx)?.Name ?? "?";
            _logService?.Info(LogCategory.JOB, "System",
                string.Format("用户操作: {0} 打开VPP编辑器, 路径={1}", stationName, vs.CurrentJobPath));

            _editingVisionService = vs; // ★ 记录正在编辑的 VisionService

            if (_editorForm == null || _editorForm.IsDisposed)
            {
                _editorForm = new ToolBlockEditorForm(vs.GetToolBlock());
                SetupEditorCallbacks();
            }
            _editorForm.UpdateToolBlock(vs.GetToolBlock());
            _editorForm.Text = "VPP 编辑器 - " + stationName;
            _editorForm.Show();
            _editorForm.Activate();
        }

        /// <summary>YOLO 模块 - 运行选中工位</summary>
        private void BtnYoloRun_Click(object sender, RoutedEventArgs e)
        {
            var sel = CmbYoloStation.SelectedItem as ComboBoxItem;
            if (sel == null) return;
            int idx = (int)sel.Tag;
            var station = _appSettings.Stations.Find(s => s.Index == idx);
            if (station == null || !_stationCells.TryGetValue(idx, out var cell)) return;
            _logService?.Info(LogCategory.JOB, "System",
                string.Format("用户操作: {0} 单独运行深度学习", station.Name));
            var image = GetStationImage(station);
            if (image == null) { ShowInfo("请先加载图片"); return; }
            RunYoloOnce(image, cell.Display, station);
        }

        /// <summary>保存 YOLO 参数到 StationConfig 并持久化到文件</summary>
        public void SaveYoloParamsToStationConfig(int stationIndex, YoloService svc)
        {
            var station = _appSettings.Stations?.Find(s => s.Index == stationIndex);
            if (station == null || svc?.ClassNames == null) return;
            station.UseLiangpinMode = svc.UseLiangpinMode;
            station.LiangpinThreshold = svc.LiangpinThreshold;
            station.ClassThresholds = new System.Collections.Generic.Dictionary<string, double>();
            station.ClassMaxCounts = new System.Collections.Generic.Dictionary<string, int>();
            foreach (var name in svc.ClassNames)
            {
                station.ClassThresholds[name] = svc.GetClassThreshold(name);
                station.ClassMaxCounts[name] = svc.GetClassMaxCount(name);
            }
            SaveAppSettings();
            _logService?.Info(LogCategory.SETTING, "System",
                string.Format("{0}: YOLO 参数已持久化 (良品模式={1})", station.Name, svc.UseLiangpinMode));
        }

        /// <summary>YOLO 模块 - 打开参数编辑窗口</summary>
        private void BtnYoloEdit_Click(object sender, RoutedEventArgs e)
        {
            var sel = CmbYoloStation.SelectedItem as ComboBoxItem;
            if (sel == null) return;
            int idx = (int)sel.Tag;
            var station = _appSettings.Stations.Find(s => s.Index == idx);
            if (station == null) return;

            var yoloSvc = GetYoloService(idx);
            var win = new YoloParamWindow(yoloSvc, station.Name, idx, this);
            win.Owner = this;
            win.ShowDialog();
        }

        /// <summary>刷新配方 ComboBox（列出所有配方 + 新建配方选项）</summary>
        private void RefreshRecipeComboBox()
        {
            CmbRecipe.Items.Clear();
            var recipes = _recipeService.GetAllRecipes();
            foreach (var r in recipes)
                CmbRecipe.Items.Add(r.Name);
            CmbRecipe.Items.Add("＋ 新建配方...");

            // 选中当前配方
            int idx = recipes.FindIndex(r => r.Name == _recipeService.CurrentRecipeName);
            CmbRecipe.SelectedIndex = idx >= 0 ? idx : 0;
        }

        /// <summary>配方切换后刷新所有工位（重载 VPP + 模型）</summary>
        private void RefreshStationDisplay()
        {
            // 释放旧服务
            foreach (var vs in _visionServices.Values) vs.Dispose();
            foreach (var ys in _yoloServices.Values) ys.Dispose();
            _visionServices.Clear();
            _yoloServices.Clear();
            // 重建
            RebuildStationGrid();
        }

        /// <summary>向所有使用共用图像源的工位推送实时画面</summary>
        private void RefreshAllStationDisplays(ICogImage img)
        {
            if (img == null || _appSettings.Stations == null) return;
            foreach (var station in _appSettings.Stations)
            {
                if (station.ImageSource == "shared" && _stationCells.TryGetValue(station.Index, out var cell))
                {
                    try { cell.Display.Image = img; } catch { }
                }
            }
        }

        /// <summary>获取指定工位的图像（支持单张图片 / 文件夹序列）</summary>
        /// <param name="advanceIndex">是否推进文件夹索引（RunOnce/连续运行=true，模块运行=false）</param>
        private ICogImage GetStationImage(StationConfig station, bool advanceIndex = false)
        {
            if (station.ImageSource == "shared" || string.IsNullOrEmpty(station.ImageSource))
                return GetCurrentInspectionImage();

            string source = station.ImageSource;

            // 判断是文件夹还是单张图片
            if (Directory.Exists(source))
            {
                try
                {
                    var files = Directory.GetFiles(source)
                        .Where(f =>
                        {
                            string ext = Path.GetExtension(f).ToLower();
                            return ext == ".bmp" || ext == ".jpg" || ext == ".jpeg" ||
                                   ext == ".png" || ext == ".tif" || ext == ".tiff";
                        })
                        .OrderBy(f => f)
                        .ToList();
                    if (files.Count == 0)
                    {
                        _logService?.Warn(LogCategory.CAMERA, "System",
                            string.Format("{0}: 文件夹 '{1}' 中无图片文件", station.Name, source));
                        return null;
                    }

                    // 使用工位独立的文件夹索引
                    int idx = station.FolderImageIndex;
                    if (idx >= files.Count || idx < 0)
                        idx = 0;

                    var tool = new Cognex.VisionPro.ImageFile.CogImageFileTool();
                    tool.Operator.Open(files[idx], Cognex.VisionPro.ImageFile.CogImageFileModeConstants.Read);
                    tool.Run();

                    // 推进索引（仅 RunOnce/连续运行）
                    if (advanceIndex)
                    {
                        station.FolderImageIndex = (idx + 1) % files.Count;
                    }

                    return tool.OutputImage;
                }
                catch (Exception ex)
                {
                    _logService?.Warn(LogCategory.CAMERA, "System",
                        string.Format("{0}: 加载文件夹图片失败: {1}", station.Name, ex.Message));
                    return null;
                }
            }

            // 单张图片
            if (!File.Exists(source))
            {
                _logService?.Warn(LogCategory.CAMERA, "System",
                    string.Format("{0}: 图像文件不存在: {1}", station.Name, source));
                return null;
            }
            try
            {
                var tool = new Cognex.VisionPro.ImageFile.CogImageFileTool();
                tool.Operator.Open(source, Cognex.VisionPro.ImageFile.CogImageFileModeConstants.Read);
                tool.Run();
                return tool.OutputImage;
            }
            catch (Exception ex)
            {
                _logService?.Warn(LogCategory.CAMERA, "System",
                    string.Format("{0}: 加载图片失败: {1} - {2}", station?.Name ?? "?", source, ex.Message));
                return null;
            }
        }

        // ================================================================
        // 构造函数
        // ================================================================
        public MainWindow()
        {
            InitializeComponent();
            LoadAppSettings();
            InitializeServices();
            WireEvents();
            _saveImageEnabled = _appSettings.ImageSaveEnabled;
            _saveRawImage = _appSettings.RawImageEnabled;
            RunCleanup(); // 启动时执行一次清理
        }

        // ================================================================
        // 服务初始化
        // ================================================================
        private void InitializeServices()
        {
            string basePath = AppDomain.CurrentDomain.BaseDirectory;

            _logService = new LogService(basePath, _appSettings.LogMaxFileSizeMB, _appSettings.LogRetentionDays);
            _db = new DatabaseHelper(Path.Combine(basePath, "Data", "vision_data.db"));
            _userService = new UserService(_logService, _appSettings.AutoLockTimeoutSec);
            _recipeService = new RecipeService(basePath, _logService);  // 必须在 GetVisionService 之前，VPP 加载需要 recipe
            _visionService = GetVisionService(0);  // 默认工位的 VisionService
            _simImageService = new SimulationImageService(_logService);
            _systemMonitor = new SystemMonitorService(1000);
            _resultService = new InspectionResultService(_db, _logService);
            _csvExportService = new CsvExportService(_db, _logService);
            _cameraService = new CameraService(_logService);
            _cameraService.SetConfig(_appSettings.CameraConfig ?? new CameraConfig());

            _ftpService = new FtpUploadService(_logService);
            _ftpService.SetConfig(_appSettings.FtpConfig ?? new FtpConfig());

            var modbusCfg = _appSettings.Modbus ?? new ModbusConfig();
            _modbusService = new ModbusService(_logService, modbusCfg);

            _tcpConfig = new TcpConfig
            {
                Role = TcpRole.Server,
                IPAddress = "127.0.0.1",
                Port = 2000,
                TimeoutMs = 3000,
                ByteOrder = ByteOrder.BigEndian,
                Encoding = "ASCII",
                AutoReplyEnabled = true,
                AutoReplyMessage = "{Result}"
            };
            _tcpService = new TcpCommunicationService(_logService, _tcpConfig);

            _serialConfig = new SerialConfig
            {
                PortName = "COM1",
                BaudRate = 115200,
                DataBits = 8,
                StopBits = System.IO.Ports.StopBits.One,
                Parity = System.IO.Ports.Parity.None
            };
            _serialService = new SerialCommunicationService(_logService, _serialConfig);

            var lightCfg = _appSettings.LightConfig ?? new LightConfig();
            _lightService = new LightService(_logService, lightCfg);


            _logService.Info(LogCategory.SYSTEM, "System", "程序启动 — 默认操作员模式 (WPF)");
        }

        // ================================================================
        // 事件绑定
        // ================================================================
        private void WireEvents()
        {
            // 模式切换
            CmbRunMode.SelectionChanged += (s, e) =>
            {
                _logService?.Info(LogCategory.SYSTEM, "System",
                    "运行模式切换: " + (CmbRunMode.SelectedIndex == 1 ? "在线模式" : "离线模式"));
                if (CmbRunMode.SelectedIndex == 1)
                {
                    // 在线模式：启动相机
                    if (!_cameraService.IsRunning)
                        _cameraService.Start();
                }
                else
                {
                    // 离线模式：停止相机
                    if (_cameraService.IsRunning)
                        _cameraService.Stop();
                }
            };

            // 检测模式切换
            CmbDetectionMode.SelectionChanged += (s, e) =>
            {
                if (CmbDetectionMode.SelectedIndex < 0) return;
                var tag = ((ComboBoxItem)CmbDetectionMode.SelectedItem).Tag?.ToString();
                if (tag == "VisionPro") _appSettings.DetectionMode = DetectionMode.VisionPro;
                else if (tag == "Yolo") _appSettings.DetectionMode = DetectionMode.Yolo;
                else if (tag == "Hybrid") _appSettings.DetectionMode = DetectionMode.Hybrid;
                SaveAppSettings();
                RefreshStatsByMode();

                // 根据检测模式启用/禁用右侧模块面板
                UpdateModulePanelState();

                _logService?.Info(LogCategory.SYSTEM, "System",
                    "检测模式切换: " + DetectionModeDisplayName(_appSettings.DetectionMode));
            };

            // 相机事件
            _cameraService.OnImageReady += img =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_appSettings.RunMode == RunMode.Online)
                        RefreshAllStationDisplays(img);
                    StsFrame.Text = string.Format("帧率: {0:F1} FPS", _cameraService.FrameRate);
                }));
            _cameraService.OnConnectionChanged += connected =>
                Dispatcher.BeginInvoke(new Action(() =>
                    StsMode.Text = connected ? "  在线模式  " : "  离线模式  "));
            _cameraService.OnError += errMsg =>
                Dispatcher.BeginInvoke(new Action(() =>
                    _logService.Error(LogCategory.CAMERA, "System", "相机错误: " + errMsg)));

            // 视觉服务事件：运行期间禁止自动刷新（在排队前检查，而非执行时检查）
            _simImageService.OnImageReady += img =>
            {
                if (_inRunCycle) return; // ★ 排队前检查，运行中直接跳过不排队
                Dispatcher.BeginInvoke(new Action(() => RefreshAllStationDisplays(img)));
            };

            _visionService.OnJobChanged += () =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    StsJob.Text = "VPP: " + _visionService.CurrentJobName;
                    // 更新独立编辑器窗口
                    if (_editorForm != null && !_editorForm.IsDisposed)
                    {
                        _editorForm.UpdateToolBlock(_visionService.GetToolBlock());
                        StsJob.Text = "VPP: " + _visionService.CurrentJobName;
                    }
                }));

            // TCP 状态
            _tcpService.OnStatusChanged += running =>
                Dispatcher.BeginInvoke(new Action(() =>
                    StsTcp.Text = running ? "  TCP: 已连接  " : "  TCP: 未连接  "));

            // 串口状态
            _serialService.OnStatusChanged += running =>
                Dispatcher.BeginInvoke(new Action(() =>
                    StsSerial.Text = running ? "  COM: 已连接  " : "  COM: 未连接  "));

            // 用户
            _userService.OnUserLogin += user =>
                Dispatcher.BeginInvoke(new Action(() =>
                    StsUser.Text = "  用户: " + user.RoleName + "  "));

            _userService.OnUserLocked += () =>
                Dispatcher.BeginInvoke(new Action(() => ShowUnlockDialog()));

            // 配方
            _recipeService.OnRecipeChanged += r =>
                Dispatcher.BeginInvoke(new Action(RefreshRecipeDisplay));

            // 统计
            _resultService.OnStatisticsChanged += () =>
                Dispatcher.BeginInvoke(new Action(RefreshStatistics));

            // 日志
            _logService.OnLogAdded += entry =>
            {
                if (!_logPaused && PassLogFilter(entry))
                    Dispatcher.BeginInvoke(new Action(() => AddLogRow(entry)));
                // 错误级别自动进通知中心
                if (entry.Level == LogLevel.ERROR)
                    Dispatcher.BeginInvoke(new Action(() => AddNotification(entry.Message)));
            };

            // 日志筛选
            ChkLogInfo.Checked += (s, e) => { _filterInfo = true; RefreshLogFilter(); };
            ChkLogInfo.Unchecked += (s, e) => { _filterInfo = false; RefreshLogFilter(); };
            ChkLogWarn.Checked += (s, e) => { _filterWarn = true; RefreshLogFilter(); };
            ChkLogWarn.Unchecked += (s, e) => { _filterWarn = false; RefreshLogFilter(); };
            ChkLogError.Checked += (s, e) => { _filterError = true; RefreshLogFilter(); };
            ChkLogError.Unchecked += (s, e) => { _filterError = false; RefreshLogFilter(); };
            ChkLogDebug.Checked += (s, e) => { _filterDebug = true; RefreshLogFilter(); };
            ChkLogDebug.Unchecked += (s, e) => { _filterDebug = false; RefreshLogFilter(); };

            // 系统监控
            _systemMonitor.OnDataRefreshed += () =>
                Dispatcher.BeginInvoke(new Action(() =>
                    StsSysInfo.Text = string.Format("CPU {0:F0}%  RAM {1}  D: {2}",
                        _systemMonitor.CpuUsage,
                        _systemMonitor.GetMemoryInfo(),
                        _systemMonitor.GetDriveFreeSpace("D"))));

            // 键盘快捷键
            this.KeyDown += (s, e) =>
            {
                if (e.Key == Key.F5) RunOnce();  // 根据当前检测模式自动选择管线
                else if (e.Key == Key.F6) StartContinuousRun();
                else if (e.Key == Key.F7) StopContinuousRun();
            };

            // 活动刷新
            this.MouseMove += (s, e) => _userService.RefreshActivity();
            this.KeyDown += (s, e) => _userService.RefreshActivity();

            // 关闭
            this.Closing += (s, e) =>
            {
                var result = MessageBox.Show("确定要退出程序吗？", "确认退出",
                    MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (result == MessageBoxResult.No)
                {
                    e.Cancel = true;
                    return;
                }

                // ---- 释放所有服务（停止后台线程/Timer/COM） ----
                _simImageService?.StopPlayback();
                _cameraService?.Dispose();
                _modbusService?.Dispose();
                _lightService?.Dispose();
                _tcpService?.Stop();
                _serialService?.Dispose();
                _systemMonitor?.Dispose();
                _lockTimer?.Stop();
                _lockTimer?.Dispose();

                // ---- 释放所有工位的 CogRecordDisplay ActiveX COM 控件 ----
                foreach (var cell in _stationCells.Values)
                {
                    try
                    {
                        cell.Host.Child = null;
                        cell.Display?.Dispose();
                    }
                    catch { }
                }
                _stationCells.Clear();

                // ---- 释放操作员窗口的 CogRecordDisplay ----
                try { _operatorDisplay?.Dispose(); } catch { }
                _operatorDisplay = null;

                // ---- 释放 VPP 编辑器窗口 ----
                try { _editorForm?.Dispose(); } catch { }

                _logService?.Info(LogCategory.SYSTEM, "System", "程序退出");
            };

            // 加载完成
            this.Loaded += (s, e) => OnLoaded();
        }

        // ================================================================
        // 加载完成后初始化
        // ================================================================
        private void OnLoaded()
        {
            // 绑定日志 DataGrid
            LogGrid.ItemsSource = _logRows;

            // 创建独立 WinForms 编辑器窗口（默认隐藏，用户通过按钮或菜单打开）
            _editorForm = new ToolBlockEditorForm(null);
            SetupEditorCallbacks();
            _editorForm.Hide();

            // 清理孤立工位文件夹（对应工位已删除但文件夹残留）
            CleanOrphanStationFolders();

            // 恢复上次使用的配方（若存在）
            _recipeService.RestoreFromSettings(_appSettings.CurrentRecipe);

            // 加载默认 VPP
            string vppPath = _recipeService.EnsureDefaultVpp();
            _visionService.EnsureDefaultJob(vppPath);

            // 构建工位网格（自动创建默认工位的 CogRecordDisplay + 控制栏）
            RebuildStationGrid();

            // 更新编辑器窗口的 ToolBlock
            _editorForm.UpdateToolBlock(_visionService.GetToolBlock());
            StsJob.Text = "VPP 已加载 — 点击下方按钮打开编辑器";

            // YOLO 模型改为每工位独立加载（Recipes/{工位名}/best.onnx），
            // 这里只预热默认工位的 YoloService
            GetYoloService(0);

            // 配方 ComboBox：列出所有配方 + 新建配方选项
            RefreshRecipeComboBox();
            CmbRecipe.SelectionChanged += (s2, ev2) =>
            {
                if (CmbRecipe.SelectedIndex < 0) return;
                string sel = CmbRecipe.SelectedItem?.ToString();
                if (sel == "＋ 新建配方...")
                {
                    string input = Microsoft.VisualBasic.Interaction.InputBox(
                        "新配方名称:", "新建配方", _recipeService.GetNextRecipeName());
                    if (!string.IsNullOrWhiteSpace(input))
                    {
                        try
                        {
                            _recipeService.CreateRecipe(input);
                            _recipeService.SwitchRecipe(input);
                            _appSettings.CurrentRecipe = input;
                            SaveAppSettings();
                            RefreshRecipeComboBox();
                            RebuildStationGrid();
                        }
                        catch (Exception ex) { ShowError(ex.Message); }
                    }
                    else RefreshRecipeComboBox();
                }
                else if (sel != _recipeService.CurrentRecipeName)
                {
                    if (_recipeService.SwitchRecipe(sel))
                    {
                        _appSettings.CurrentRecipe = sel;
                        SaveAppSettings();
                        RebuildStationGrid();
                        _logService?.Info(LogCategory.RECIPE, "System", "配方切换: " + sel);
                    }
                }
            };

            // 恢复检测模式 ComboBox（首次运行默认 YOLO）
            switch (_appSettings.DetectionMode)
            {
                case DetectionMode.VisionPro: CmbDetectionMode.SelectedIndex = 0; break;
                case DetectionMode.Yolo: CmbDetectionMode.SelectedIndex = 1; break;
                case DetectionMode.Hybrid: CmbDetectionMode.SelectedIndex = 2; break;
            }
            RefreshStatsByMode();
            UpdateModulePanelState(); // 初始化模块面板启用状态

            // 自动清零定时器：每秒检查是否到达设定的清零时间
            var resetTimer = new System.Timers.Timer(1000);
            resetTimer.Elapsed += (s2, ev) =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    string targetTime = _appSettings.AutoResetCounterTime;
                    if (string.IsNullOrEmpty(targetTime)) return;
                    string now = DateTime.Now.ToString("HH:mm");
                    if (now == targetTime)
                    {
                        string today = DateTime.Now.ToString("yyyy-MM-dd");
                        if (_appSettings.LastCounterResetDate != today)
                        {
                            _resultService?.ResetCounters();
                            _yoloOkCount = 0;
                            _yoloNgCount = 0;
                            _lastYoloCycleTimeMs = 0;
                            _lastYoloDefectTypes = "--";
                            _appSettings.LastCounterResetDate = today;
                            SaveAppSettings();
                            RefreshStatistics();
                            _logService?.Info(LogCategory.SYSTEM, "System",
                                string.Format("计数器自动清零 ({0})", targetTime));
                        }
                    }
                }));
            resetTimer.Start();

            // 锁定检查定时器
            _lockTimer = new System.Timers.Timer(5000);
            _lockTimer.Elapsed += (s2, ev) =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_userService.ShouldAutoLock())
                    {
                        // 若 WinForms 编辑器正在拖拽/捕获鼠标，ShowDialog 会崩溃
                        // 延迟 1 秒后再尝试，避开冲突
                        _userService.Lock();
                        Dispatcher.BeginInvoke(new Action(() =>
                        {
                            try { ShowUnlockDialog(); }
                            catch (Exception ex)
                            {
                                _logService.Debug(LogCategory.SYSTEM, "System",
                                    "自动锁定弹窗延迟: " + ex.Message);
                            }
                        }), System.Windows.Threading.DispatcherPriority.Background);
                    }
                }));
            _lockTimer.Start();

            // 版本号显示在标题栏
            this.Title = string.Format("VisionInspection - 机器视觉检测系统 {0}", BuildInfo.FullVersion);

            _logService.Info(LogCategory.SYSTEM, "System",
                string.Format("程序就绪 {0} — 配方路径: {1}", BuildInfo.FullVersion, _recipeService.CurrentRecipePath));
        }

        // ================================================================
        // 菜单/工具栏事件处理
        // ================================================================
        private void MenuOpenImage_Click(object s, RoutedEventArgs e) => OpenImage();
        private void MenuOpenFolder_Click(object s, RoutedEventArgs e) => OpenImageFolder();
        private void MenuLoadVpp_Click(object s, RoutedEventArgs e) => LoadVpp();
        private void MenuSaveVpp_Click(object s, RoutedEventArgs e) => SaveVpp();
        private void MenuSaveVppAs_Click(object s, RoutedEventArgs e) => SaveVppAs();
        private void MenuFtp_Click(object s, RoutedEventArgs e)
        {
            // 确保 FtpConfig 非空
            if (_appSettings.FtpConfig == null)
                _appSettings.FtpConfig = new FtpConfig();

            // 打开 FTP 配置对话框
            var dlg = new FtpWindow(_ftpService, _appSettings.FtpConfig);
            dlg.Owner = this;
            if (dlg.ShowDialog() == true)
            {
                SaveAppSettings();
                _logService.Info(LogCategory.FTP, "System",
                    "FTP 配置已保存: " + _appSettings.FtpConfig.Server);
            }
        }

        private void MenuExit_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 退出程序"); Application.Current.Shutdown(); }
        private void MenuRunOnce_Click(object s, RoutedEventArgs e) => RunOnce();
        private void MenuRunCont_Click(object s, RoutedEventArgs e) => StartContinuousRun();
        private void MenuStop_Click(object s, RoutedEventArgs e) => StopContinuousRun();
        private void MenuToolEditor_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.JOB, "System", "用户操作: 打开VPP编辑器"); OpenToolBlockEditor(); }
        private void MenuVarMonitor_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.JOB, "System", "用户操作: 查看变量监视"); ShowVarMonitor(); }
        private void MenuResultViewer_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 查看检测效果图"); ShowResultViewer(); }
        private void MenuCalibration_Click(object s, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 打开标定窗口");
            var dlg = new CalibrationWindow(
                _appSettings.Stations,
                _recipeService.CurrentRecipeName,
                _db,
                _logService,
                _userService,
                _cameraService);
            dlg.Owner = this;
            dlg.ShowDialog();
        }

        private void MenuCamera_Click(object s, RoutedEventArgs e)
        {
            // 确保 CameraConfig 非空
            if (_appSettings.CameraConfig == null)
                _appSettings.CameraConfig = new CameraConfig();

            // 打开相机配置对话框
            var dlg = new CameraDialog(_cameraService, _logService, _appSettings.CameraConfig);
            dlg.Owner = this;
            dlg.ShowDialog();

            // 配置已保存，持久化到文件
            if (dlg.ResultSaved)
            {
                SaveAppSettings();
                _logService.Info(LogCategory.CAMERA, "System",
                    "相机配置已保存: SDK=" + _appSettings.CameraConfig.SdkType);
                // 更新状态栏显示
                StsMode.Text = _cameraService.IsRunning ? "  在线模式  " : "  离线模式  ";
            }
        }
        private void MenuRecipeNew_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.RECIPE, "System", "用户操作菜单: 新建配方"); NewRecipe(); }
        private void MenuRecipeCopy_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.RECIPE, "System", "用户操作菜单: 复制配方"); CopyRecipe(); }
        private void MenuRecipeRename_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.RECIPE, "System", "用户操作菜单: 重命名配方"); RenameRecipe(); }
        private void MenuRecipeSwitch_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.RECIPE, "System", "用户操作菜单: 切换配方"); SwitchRecipe(); }
        private void MenuTcpOpen_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.TCP, "System", "用户操作: 打开TCP通讯"); OpenTcp(); }
        private void MenuSerialOpen_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.COM, "System", "用户操作: 打开串口通讯"); OpenSerial(); }
        private void MenuModbusTcp_Click(object s, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 打开Modbus TCP");
            if (_appSettings.Modbus == null)
                _appSettings.Modbus = new ModbusConfig();
            _appSettings.Modbus.Type = CommunicationType.ModbusTCP;
            var win = new ModbusWindow(_modbusService, _appSettings.Modbus) { Owner = this };
            win.Closed += (_, __) => SaveAppSettings();
            win.Show();
        }
        private void MenuModbusRtu_Click(object s, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 打开Modbus RTU");
            if (_appSettings.Modbus == null)
                _appSettings.Modbus = new ModbusConfig();
            _appSettings.Modbus.Type = CommunicationType.ModbusRTU;
            var win = new ModbusWindow(_modbusService, _appSettings.Modbus) { Owner = this };
            win.Closed += (_, __) => SaveAppSettings();
            win.Show();
        }
        private void MenuLight_Click(object s, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 打开光源控制");
            if (_appSettings.LightConfig == null)
                _appSettings.LightConfig = new LightConfig();
            var win = new LightWindow(_lightService, _appSettings.LightConfig) { Owner = this };
            win.Closed += (_, __) => SaveAppSettings();
            win.Show();
        }

        private void MenuUserLogin_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 登录"); ShowLoginDialog(); }
        private void MenuUserLogout_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 退出登录"); Logout(); }
        private void MenuUserLock_Click(object s, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 锁定界面");
            _userService.Lock();
            ShowUnlockDialog();
        }
        private void MenuUserChPwd_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 修改密码"); ChangePassword(); }
        private void MenuOperatorView_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 打开操作员窗口"); ShowOperatorView(); }
        private void MenuSettings_Click(object s, RoutedEventArgs e)
        {
            var dlg = new SettingsWindow(_appSettings) { Owner = this };
            if (dlg.ShowDialog() == true)
            {
                // 同步存图开关
                _saveImageEnabled = _appSettings.ImageSaveEnabled;
                _saveRawImage = _appSettings.RawImageEnabled;
                // 更新日志服务保留天数
                _logService.UpdateRetention(_appSettings.LogRetentionDays, _appSettings.LogMaxFileSizeMB);
                // 持久化设置
                SaveAppSettings();
                // 执行一次图片和日志清理
                RunCleanup();
                _logService?.Info(LogCategory.SETTING, "System", "系统设置已更新");
            }
        }

        /// <summary>清理文件名中的不安全字符（用于工位名做文件名前缀）</summary>
        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "station";
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (invalid.Contains(chars[i]))
                    chars[i] = '_';
            }
            return new string(chars);
        }

        /// <summary>清理 Recipe 目录下不属于任何活跃工位的孤立文件夹</summary>
        private void CleanOrphanStationFolders()
        {
            try
            {
                string recipeDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "Recipe", _recipeService.CurrentRecipeName);
                if (!Directory.Exists(recipeDir)) return;

                var activeNames = new HashSet<string>(
                    (_appSettings.Stations ?? new List<StationConfig>()).Select(s => s.Name));

                foreach (var dir in Directory.GetDirectories(recipeDir))
                {
                    string folderName = Path.GetFileName(dir);
                    if (!activeNames.Contains(folderName))
                    {
                        try
                        {
                            Directory.Delete(dir, true);
                            _logService?.Info(LogCategory.SYSTEM, "System",
                                string.Format("已清理孤立工位文件夹: {0}", folderName));
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private string AppSettingsPath =>
            System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Config", "app_settings.json");

        private void LoadAppSettings()
        {
            try
            {
                string path = AppSettingsPath;
                if (System.IO.File.Exists(path))
                {
                    string json = System.IO.File.ReadAllText(path, System.Text.Encoding.UTF8);
                    _appSettings = Newtonsoft.Json.JsonConvert.DeserializeObject<AppSettings>(json) ?? new AppSettings();
                }
                else
                {
                    _appSettings = new AppSettings();
                }
            }
            catch { _appSettings = new AppSettings(); }
        }

        private void SaveAppSettings()
        {
            try
            {
                string path = AppSettingsPath;
                string dir = System.IO.Path.GetDirectoryName(path);
                if (!System.IO.Directory.Exists(dir))
                    System.IO.Directory.CreateDirectory(dir);
                string json = Newtonsoft.Json.JsonConvert.SerializeObject(_appSettings, Newtonsoft.Json.Formatting.Indented);
                System.IO.File.WriteAllText(path, json, System.Text.Encoding.UTF8);
            }
            catch { }
        }

        private void RunCleanup()
        {
            string today = DateTime.Now.ToString("yyyy-MM-dd");

            // 图像清理（清理 Image/ 目录下的过期文件）
            if (_appSettings.RawImageRetentionDays > 0 && _appSettings.LastRawImageCleanupDate != today)
            {
                CleanOldImageFiles(_appSettings.RawImageRetentionDays);
                _appSettings.LastRawImageCleanupDate = today;
            }
            if (_appSettings.ImageRetentionDays > 0 && _appSettings.LastImageCleanupDate != today)
            {
                CleanOldImageFiles(_appSettings.ImageRetentionDays);
                _appSettings.LastImageCleanupDate = today;
            }
            SaveAppSettings();
            // 日志清理在 LogService 内部已处理
        }

        /// <summary>清理 Image/ 目录下过期的图像文件（递归清理日期子目录）</summary>
        private void CleanOldImageFiles(int retentionDays)
        {
            try
            {
                string imageRoot = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Image");
                if (!System.IO.Directory.Exists(imageRoot)) return;
                var cutoff = DateTime.Now.AddDays(-retentionDays);

                // 递归遍历 Image/在线模式|离线模式/日期/原图|效果图/
                foreach (var modeDir in System.IO.Directory.GetDirectories(imageRoot))
                {
                    foreach (var dateDir in System.IO.Directory.GetDirectories(modeDir))
                    {
                        try
                        {
                            string dirName = System.IO.Path.GetFileName(dateDir);
                            // 日期目录格式: yyyyMMdd
                            if (dirName.Length == 8 && DateTime.TryParseExact(dirName, "yyyyMMdd",
                                null, System.Globalization.DateTimeStyles.None, out var dirDate))
                            {
                                if (dirDate < cutoff.Date)
                                {
                                    System.IO.Directory.Delete(dateDir, true);
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private void MenuHelpAbout_Click(object s, RoutedEventArgs e) =>
            MessageBox.Show("VisionInspection v1.0\n机器视觉检测系统\n基于 Cognex VisionPro 9.0\nWPF Edition\n\n(c) 2026", "关于",
                MessageBoxButton.OK, MessageBoxImage.Information);

        private void MenuExportCsv_Click(object s, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 导出CSV");
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "导出CSV",
                Filter = "CSV 文件 (*.csv)|*.csv",
                FileName = string.Format("InspectionResults_{0}.csv", DateTime.Now.ToString("yyyyMMdd_HHmmss")),
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    int count = _csvExportService.ExportToFile(dlg.FileName);
                    _logService.Info(LogCategory.SYSTEM, "System", string.Format("已导出 {0} 条记录", count));
                    MessageBox.Show(string.Format("导出完成，共 {0} 条记录。", count), "CSV导出", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    ShowError("导出失败: " + ex.Message);
                }
            }
        }

        private void BtnOpenImage_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.CAMERA, "System", "用户点击: 打开图片"); OpenImage(); }
        private void BtnOpenFolder_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.CAMERA, "System", "用户点击: 打开图片文件夹"); OpenImageFolder(); }
        private void BtnLoadVpp_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.JOB, "System", "用户点击: 加载VPP"); LoadVpp(); }
        private void BtnSaveVpp_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.JOB, "System", "用户点击: 保存VPP"); SaveVpp(); }
        private void BtnRunOnce_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.JOB, "System", "用户点击: 运行一次"); RunOnce(); }
        private void BtnRunCont_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.JOB, "System", "用户点击: 连续运行"); StartContinuousRun(); }
        private void BtnStop_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.JOB, "System", "用户点击: 停止"); StopContinuousRun(); }
        private void BtnOpenEditor_Click(object s, RoutedEventArgs e) { _logService?.Info(LogCategory.JOB, "System", "用户点击: 打开VPP编辑器"); OpenToolBlockEditor(); }

        private void BtnLogPause_Click(object s, RoutedEventArgs e)
        {
            _logPaused = !_logPaused;
            _logService?.Info(LogCategory.SYSTEM, "System", "日志" + (_logPaused ? "暂停" : "继续"));
            ((Button)s).Content = _logPaused ? "继续" : "暂停";
        }
        private void BtnLogClear_Click(object s, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 清空日志面板");
            _logRows.Clear();
            _logService.ClearMemoryLogs();
        }

        // ================================================================
        // 图像操作
        // ================================================================
        private void OpenImage()
        {
            _logService?.Info(LogCategory.CAMERA, "System", "用户操作: 打开图片");
            var dlg = new System.Windows.Forms.OpenFileDialog
            {
                Title = "打开图片",
                Filter = "图片|*.bmp;*.jpg;*.jpeg;*.png;*.tif;*.tiff",
                InitialDirectory = _lastImagePath
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                _folderFirstRun = true;
                _lastImagePath = System.IO.Path.GetDirectoryName(dlg.FileName);
                _simImageService.LoadImageDirect(dlg.FileName);
                _logService.Info(LogCategory.CAMERA, "System", "加载图片: " + dlg.FileName);
            }
        }

        private void OpenImageFolder()
        {
            _logService?.Info(LogCategory.CAMERA, "System", "用户操作: 打开图片文件夹");
            var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "选择图片文件夹",
                SelectedPath = _lastFolderPath ?? _lastImagePath ?? ""
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                _folderFirstRun = true;
                _lastFolderPath = dlg.SelectedPath;
                _simImageService.LoadImageSequence(dlg.SelectedPath);
            }
        }

        // ================================================================
        // VPP 操作
        // ================================================================
        private void LoadVpp()
        {
            _logService?.Info(LogCategory.JOB, "System", "用户操作: 加载VPP");
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "加载 VPP 作业",
                Filter = "VisionPro 作业|*.vpp",
                InitialDirectory = _recipeService.CurrentRecipePath
            };
            if (dlg.ShowDialog() == true)
                _visionService.LoadJob(dlg.FileName);
        }

        private void SaveVpp()
        {
            _logService?.Info(LogCategory.JOB, "System", "用户操作: 保存VPP");
            if (!_visionService.IsJobLoaded) { ShowInfo("请先加载或新建 VPP 作业"); return; }
            if (string.IsNullOrEmpty(_visionService.CurrentJobPath)) { SaveVppAs(); return; }
            _visionService.SaveJob();
        }

        private void SaveVppAs()
        {
            _logService?.Info(LogCategory.JOB, "System", "用户操作: 另存VPP");
            string defaultPath = _recipeService.EnsureDefaultVpp();
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "另存 VPP",
                Filter = "VisionPro 作业|*.vpp",
                FileName = "DefaultJob.vpp",
                InitialDirectory = Path.GetDirectoryName(defaultPath)
            };
            if (dlg.ShowDialog() == true)
                _visionService.SaveJobAs(dlg.FileName);
        }

        // ================================================================
        // 运行辅助
        // ================================================================

        /// <summary>
        /// 获取当前检测图像：Online 模式优先用相机实时帧，Offline 用模拟图像
        /// </summary>
        private ICogImage GetCurrentInspectionImage()
        {
            if (_appSettings.RunMode == RunMode.Online && _cameraService.IsRunning)
            {
                var cameraImage = _cameraService.CurrentImage;
                if (cameraImage != null) return cameraImage;
            }
            return _simImageService.CurrentImage;
        }

        /// <summary>
        /// 根据 ImageSaveCondition 判断是否应该保存图像
        /// </summary>
        private bool ShouldSaveImage(InspectionVerdict verdict)
        {
            if (!_saveImageEnabled) return false;
            switch (_appSettings.ImageSaveCondition)
            {
                case "OK": return verdict == InspectionVerdict.OK;
                case "NG": return verdict == InspectionVerdict.NG;
                default: return true; // "All"
            }
        }

        // ================================================================
        // 运行（根据检测模式分发）
        // ================================================================

        /// <summary>
        /// 从 CogRecordDisplay 截取当前显示画面（含 VPP 叠加图形），输出为 ICogImage
        /// 必须在 UI 线程调用。失败时返回 null。
        /// </summary>
        private ICogImage CaptureResultImageWithOverlay()
        {
            try
            {
                if (_cogDisplay == null || !_cogDisplay.IsHandleCreated)
                    return null;
                var bmp = _cogDisplay.CreateContentBitmap(
                    Cognex.VisionPro.Display.CogDisplayContentBitmapConstants.Image) as System.Drawing.Bitmap;
                if (bmp != null)
                    return new Cognex.VisionPro.CogImage24PlanarColor(bmp);
            }
            catch { }
            return null;
        }

        /// <summary>获取图像存储根路径（根据在线/离线模式区分）</summary>
        private string GetImageSaveRoot(string subType)
        {
            string modeDir = _appSettings.RunMode == RunMode.Online ? "在线模式" : "离线模式";
            string dateDir = DateTime.Now.ToString("yyyyMMdd");
            return System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "Image", modeDir, dateDir, subType);
        }

        /// <summary>是否应该保存效果图（综合在线/离线模式判断）</summary>
        private bool ShouldSaveImageByMode(InspectionVerdict verdict, bool isModuleRun = false)
        {
            // 模块运行按钮不存储效果图
            if (isModuleRun) return false;

            if (_appSettings.RunMode == RunMode.Online)
            {
                // 在线模式：按现有开关和条件判断
                return ShouldSaveImage(verdict);
            }
            else
            {
                // 离线模式：仅当离线开关打开且满足保存条件
                if (!_appSettings.OfflineResultImageEnabled) return false;
                switch (_appSettings.ImageSaveCondition)
                {
                    case "OK": return verdict == InspectionVerdict.OK;
                    case "NG": return verdict == InspectionVerdict.NG;
                    default: return true; // "All"
                }
            }
        }

        /// <summary>是否应该保存原图（仅在线模式）</summary>
        private bool ShouldSaveRawImageByMode()
        {
            // 原图仅在线模式存储
            if (_appSettings.RunMode != RunMode.Online) return false;
            return _saveRawImage;
        }

        private void SaveRawImageAsync(ICogImage image, string fileName)
        {
            var capturedImage = image;
            var capturedFileName = fileName;
            var format = _appSettings.RawImageFormat;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    string rawDir = GetImageSaveRoot("原图");
                    System.IO.Directory.CreateDirectory(rawDir);
                    string time = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                    string safeName = System.IO.Path.GetFileNameWithoutExtension(capturedFileName ?? "unknown");
                    string ext = format;
                    string savePath = System.IO.Path.Combine(rawDir,
                        string.Format("{0}_{1}.{2}", time, safeName, ext));

                    // 使用 CogImageFileTool 按指定格式保存
                    var imgFile = new Cognex.VisionPro.ImageFile.CogImageFileTool();
                    imgFile.Operator.Open(savePath, Cognex.VisionPro.ImageFile.CogImageFileModeConstants.Write);
                    imgFile.InputImage = capturedImage;
                    imgFile.Run();
                    imgFile.Dispose();
                }
                catch { }
            });
        }

        /// <summary>
        /// 运行一次（根据当前检测模式自动选择管线）
        /// </summary>
        /// <summary>
        /// 运行一次（多工位：遍历所有工位，按各自检测模式执行）
        /// </summary>
        private void RunOnce()
        {
            _inRunCycle = true;  // 禁止自动刷新，由管线自行控制显示
            try
            {
            _logService?.Info(LogCategory.JOB, "System",
                string.Format("==== 运行一次 开始 (检测模式={0}, 运行模式={1}) ====",
                DetectionModeDisplayName(_appSettings.DetectionMode),
                _appSettings.RunMode == RunMode.Online ? "在线" : "离线"));

            // 序列模式下，先切到下一张（仅一次，所有共用图像源工位用同一张）
            bool isSeq = _simImageService.SourceType == ImageSourceType.ImageSequence ||
                         _simImageService.SourceType == ImageSourceType.VideoFile;
            if (isSeq && !_folderFirstRun && _appSettings.RunMode == RunMode.Offline)
                _simImageService.StepNext();

            // Hybrid 模式：不再走单独的混合管线，而是遍历所有工位各自执行
            // （每个工位按自己的 DetectionMode 运行，工具栏选 Hybrid = 全部运行）

            if (_appSettings.Stations == null || _appSettings.Stations.Count == 0)
            {
                if (_appSettings.DetectionMode == DetectionMode.VisionPro) RunVisionProOnce();
                else RunYoloOnce();
                if (isSeq) _folderFirstRun = false;
                return;
            }

            // 按工具栏检测模式筛选工位：非混合模式下仅运行匹配的工位
            var stationsToRun = _appSettings.DetectionMode == DetectionMode.Hybrid
                ? _appSettings.Stations
                : _appSettings.Stations.Where(s => s.DetectionMode == _appSettings.DetectionMode).ToList();

            _logService?.Info(LogCategory.JOB, "System",
                string.Format("待运行工位: [{0}] (共{1}个)",
                string.Join(", ", stationsToRun.Select(s => s.Name + "(" + DetectionModeDisplayName(s.DetectionMode) + ")")),
                stationsToRun.Count));

            foreach (var station in stationsToRun)
            {
                _logService?.Info(LogCategory.JOB, "System",
                    string.Format("→ {0}: 开始, 图像源={1}, 文件夹索引={2}",
                    station.Name, station.ImageSource == "shared" ? "共用" : "独立", station.FolderImageIndex));
                // 推进独立工位文件夹索引（仅 RunOnce/连续运行，模块运行不推进）
                var image = GetStationImage(station, advanceIndex: true);
                if (image == null)
                {
                    _logService?.Warn(LogCategory.JOB, "System",
                        string.Format("{0}: 获取图像失败 (图像源={1})", station.Name,
                        station.ImageSource == "shared" ? "共用" : station.ImageSource));
                    continue;
                }
                _logService?.Debug(LogCategory.JOB, "System",
                    string.Format("{0}: 图像获取成功 ({1}×{2})",
                    station.Name, image.Width, image.Height));

                if (!_stationCells.TryGetValue(station.Index, out var cell))
                {
                    _logService?.Warn(LogCategory.JOB, "System",
                        string.Format("{0}: 找不到对应的显示控件 (index={1})", station.Name, station.Index));
                    continue;
                }

                switch (station.DetectionMode)
                {
                    case DetectionMode.VisionPro:
                        RunVisionProOnce(GetVisionService(station.Index), image, cell.Display, station);
                        break;
                    case DetectionMode.Yolo:
                        RunYoloOnce(image, cell.Display, station);
                        break;
                }
            }

            RefreshStatistics();

            if (isSeq)
                _folderFirstRun = false;
            }
            finally { _inRunCycle = false; }
        }

        /// <summary>
        /// VisionPro 管线（可指定工位参数，不传则用默认工位）
        /// </summary>
        private void RunVisionProOnce(VisionService vs = null, ICogImage currentImage = null,
            CogRecordDisplay display = null, StationConfig station = null)
        {
            vs = vs ?? _visionService;
            currentImage = currentImage ?? GetCurrentInspectionImage();
            display = display ?? _cogDisplay;

            if (!vs.IsJobLoaded)
            {
                if (station == null) // 只有默认调用才弹框
                    ShowInfo("请先加载或新建 VPP 作业\n通过 文件→加载VPP 或配方→切换配方");
                else
                    _logService?.Warn(LogCategory.JOB, "System",
                        string.Format("{0}: VisionPro 作业未加载", station.Name));
                return;
            }

            if (currentImage == null)
            {
                if (station == null)
                    ShowInfo("请先加载图片\n通过 文件→打开图片 或 图片文件夹");
                return;
            }

            // 1. 当前图 → VPP
            vs.SetInputImage(currentImage);

            // 2. 运行 VPP
            var result = vs.RunOnce();
            result.StationIndex = station?.Index ?? 0;
            result.StationName = station?.Name ?? "默认工位";
            _resultService.RecordResult(result);
            if (station == null) // 默认工位更新帧率
                StsFrame.Text = string.Format("帧率: {0:F1} FPS", 1000.0 / Math.Max(result.CycleTimeMs, 1));

            // 3. 显示结果（Image 必须在 Record 之前设置，否则叠加图形不显示）
            try
            {
                display.Image = currentImage;  // ★ 必须先设置 Image
                display.InteractiveGraphics?.Clear();
                var runRecord = vs.GetLastRunRecord();
                if (runRecord != null)
                    display.Record = runRecord;
            }
            catch { }

            _logService?.Info(LogCategory.JOB, "System",
                string.Format("{0}: 传统算法检测完成 → {1} ({2:F0}ms)",
                station?.Name ?? "默认", result.VerdictDisplay, result.CycleTimeMs));

            UpdateVppOutputDisplay(result);

            // 4. 按条件存图（仅在完整运行模式、非模块单独运行时存储）
            if (station == null)
            {
                if (ShouldSaveRawImageByMode() && ShouldSaveImage(result.Verdict))
                    SaveRawImageAsync(currentImage, _simImageService.CurrentFileName ?? "unknown");
                if (ShouldSaveImageByMode(result.Verdict))
                {
                    var overlayImage = CaptureResultImageWithOverlay() ?? currentImage;
                    string resultDir = GetImageSaveRoot("效果图");
                    ResultImageViewer.SaveResultImage(overlayImage,
                        result.VerdictDisplay, _simImageService.CurrentFileName ?? "unknown",
                        resultDir, _appSettings.ResultImageFormat);
                }
                TryFtpUpload(result.Verdict);
                RefreshOperatorWindow();
            }
        }

        /// <summary>
        /// YOLO 管线（可指定工位参数，不传则用默认工位）
        /// </summary>
        private void RunYoloOnce(ICogImage currentImage = null, CogRecordDisplay display = null,
            StationConfig station = null)
        {
            currentImage = currentImage ?? GetCurrentInspectionImage();
            display = display ?? _cogDisplay;

            var yoloSvc = GetYoloService(station?.Index ?? 0);

            if (!yoloSvc.IsLoaded)
            {
                if (station == null)
                    ShowInfo("深度学习模型未加载\n请确保 Models\\best.onnx 存在");
                else
                    _logService?.Warn(LogCategory.SYSTEM, "System",
                        string.Format("{0}: YOLO 模型未加载", station.Name));
                return;
            }

            if (currentImage == null)
            {
                if (station == null) ShowInfo("请先加载图片");
                return;
            }

            // 获取正确的 ICogImage 引用（用于叠加显示）
            var displayImage = currentImage;

            using (var bmp = CogImageToBitmap(currentImage))
            {
                if (bmp == null) return;

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var dets = yoloSvc.Detect(bmp);
                sw.Stop();

                // 组装结果
                var result = new InspectionResult
                {
                    Verdict = yoloSvc.IsOK(dets) ? InspectionVerdict.OK : InspectionVerdict.NG,
                    CycleTimeMs = sw.Elapsed.TotalMilliseconds,
                    RecipeName = _recipeService.CurrentRecipeName,
                    JobName = "深度学习",
                    StationIndex = station?.Index ?? 0,
                    StationName = station?.Name ?? "默认工位",
                    // YOLO 字段
                    YoloVerdict = yoloSvc.IsOK(dets) ? InspectionVerdict.OK : InspectionVerdict.NG,
                    YoloCycleTimeMs = sw.Elapsed.TotalMilliseconds,
                    YoloDetectionCount = dets.Count,
                    YoloDefectTypes = dets.Where(d => !yoloSvc.NonDefectClassNames.Contains(d.ClassName))
                                          .Select(d => d.ClassName).Distinct().ToList(),
                    YoloDetections = dets,
                    YoloModelVersion = yoloSvc.ModelVersion,
                    YoloConfThreshold = yoloSvc.ConfThreshold,
                };

                _resultService.RecordResult(result);

                // 画框 + 显示：直接用绘制好的位图作为 Image（避免 InteractiveGraphics 闪屏）
                var drawn = yoloSvc.DrawDetections(bmp, dets);
                if (drawn != null)
                {
                    // 保存 YOLO 标注图到磁盘（用于追溯）
                    string imgDir = GetImageSaveRoot("效果图");
                    System.IO.Directory.CreateDirectory(imgDir);
                    string time = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                    string yoloImgPath = System.IO.Path.Combine(imgDir, time + "_yolo.png");
                    drawn.Save(yoloImgPath, System.Drawing.Imaging.ImageFormat.Png);
                    result.YoloResultImagePath = yoloImgPath;

                    // 显示：用绘制好的位图，避免 InteractiveGraphics 闪烁
                    display.InteractiveGraphics?.Clear();
                    display.Record = null;
                    var cogDrawn = new Cognex.VisionPro.CogImage24PlanarColor(drawn);
                    display.Image = cogDrawn;
                    // 不立即 Dispose drawn，让 GC 处理（CogImage24PlanarColor 可能延迟读取）
                }
                else
                {
                    // 无检出，直接显示原图
                    display.InteractiveGraphics?.Clear();
                    display.Record = null;
                    display.Image = displayImage;
                }

                // 更新 YOLO 统计累加
                if (result.YoloVerdict == InspectionVerdict.OK) _yoloOkCount++;
                else _yoloNgCount++;
                _lastYoloCycleTimeMs = result.YoloCycleTimeMs;
                _lastYoloDefectTypes = result.YoloDefectTypes.Count > 0
                    ? string.Join(",", result.YoloDefectTypes) : "--";

                UpdateVppOutputDisplay(result);

                _logService?.Info(LogCategory.JOB, "System",
                    string.Format("{0}: 深度学习检测完成 → {1}, 检出{2}个目标 ({3:F0}ms)",
                    station?.Name ?? "默认", result.VerdictDisplay,
                    result.YoloDetectionCount, result.YoloCycleTimeMs));

                if (station == null) RefreshStatistics(); // 多工位由 RunOnce 统一 Refresh
            }
        }

        /// <summary>
        /// 混合管线：YOLO 缺陷筛查 → VisionPro 精确测量 → 综合判定
        /// </summary>
        // RunHybridOnce 已删除：Hybrid 模式现改为工位各自独立运行（见 RunOnce 工位循环）

        /// <summary>
        /// FTP 自动上传（提取为公共方法）
        /// </summary>
        private void TryFtpUpload(InspectionVerdict verdict)
        {
            var ftpConfig = _appSettings.FtpConfig;
            if (ftpConfig == null || !ftpConfig.AutoUpload || !_saveImageEnabled) return;

            bool shouldUpload = ftpConfig.AutoUploadCondition == "All"
                || (ftpConfig.AutoUploadCondition == "OK" && verdict == InspectionVerdict.OK)
                || (ftpConfig.AutoUploadCondition == "NG" && verdict == InspectionVerdict.NG);
            if (!shouldUpload) return;

            string imageDir = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ResultImages");
            string time = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string safeName = System.IO.Path.GetFileNameWithoutExtension(_simImageService.CurrentFileName ?? "unknown");
            string imgPath = System.IO.Path.Combine(imageDir,
                string.Format("{0}_{1}_{2}.png", time, verdict == InspectionVerdict.OK ? "OK" : "NG", safeName));
            _ftpService.UploadAsync(imgPath, (success, msg) => { });
        }

        /// <summary>
        /// 刷新操作员窗口
        /// </summary>
        private void RefreshOperatorWindow()
        {
            if (_operatorDisplay == null) return;
            try
            {
                var lastRecord = _visionService.GetLastRunRecord();
                if (lastRecord != null)
                    _operatorDisplay.Record = lastRecord;
                else if (_simImageService.CurrentImage != null)
                    _operatorDisplay.Image = _simImageService.CurrentImage;
            }
            catch { }
        }

        private System.Windows.Threading.DispatcherTimer _runTimer;

        private void StartContinuousRun()
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 连续运行 开始");
            if (_isRunning) return;

            // 根据检测模式检查前置条件（仅检查是否至少有一个匹配的工位可用）
            var stationsToRun = _appSettings.DetectionMode == DetectionMode.Hybrid
                ? _appSettings.Stations
                : _appSettings.Stations?.Where(s => s.DetectionMode == _appSettings.DetectionMode).ToList();
            if (stationsToRun == null || stationsToRun.Count == 0)
            {
                ShowInfo("没有可运行的工位");
                return;
            }

            _isRunning = true;
            _runTimer = new System.Windows.Threading.DispatcherTimer();
            _runTimer.Interval = TimeSpan.FromMilliseconds(_appSettings.SimulationIntervalMs);
            _runTimer.Tick += (s2, ev2) =>
            {
                if (!_isRunning) { _runTimer.Stop(); return; }
                RunOnce(); // 根据当前检测模式自动分发
            };
            _runTimer.Start();

            _logService.Info(LogCategory.SYSTEM, "System", string.Format("连续运行开始 ({0})",
                DetectionModeDisplayName(_appSettings.DetectionMode)));
        }

        private void StopContinuousRun()
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 连续运行 停止");
            if (!_isRunning) return;
            _isRunning = false;
            _runTimer?.Stop();
            _simImageService.StopPlayback();
            _logService.Info(LogCategory.SYSTEM, "System", "连续运行停止");
        }

        /// <summary>
        /// 根据当前检测模式动态显示/隐藏统计行
        /// </summary>
        private void RefreshStatsByMode()
        {
            // YOLO 统计行在 VisionPro 模式下隐藏，其他模式显示
            var yoloRow = TxtYoloOk.Parent as System.Windows.Controls.WrapPanel;
            if (yoloRow?.Parent is System.Windows.Controls.Border yoloBorder)
            {
                yoloBorder.Visibility = _appSettings.DetectionMode == DetectionMode.VisionPro
                    ? Visibility.Collapsed : Visibility.Visible;
            }
            RefreshStatistics();
        }

        /// <summary>DetectionMode 枚举 → UI 中文显示名</summary>
        private static string DetectionModeDisplayName(DetectionMode mode)
        {
            switch (mode)
            {
                case DetectionMode.VisionPro: return "传统算法检测";
                case DetectionMode.Yolo: return "深度学习检测";
                case DetectionMode.Hybrid: return "传统算法+深度学习检测";
                default: return mode.ToString();
            }
        }

        /// <summary>
        /// 根据工具栏检测模式启用/禁用右侧模块面板
        /// </summary>
        private void UpdateModulePanelState()
        {
            switch (_appSettings.DetectionMode)
            {
                case DetectionMode.VisionPro:
                    // 仅传统算法：VPP 模块可用，YOLO 模块禁用
                    VppModulePanel.IsEnabled = true;
                    YoloModulePanel.IsEnabled = false;
                    break;
                case DetectionMode.Yolo:
                    // 仅深度学习：VPP 模块禁用，YOLO 模块可用
                    VppModulePanel.IsEnabled = false;
                    YoloModulePanel.IsEnabled = true;
                    break;
                case DetectionMode.Hybrid:
                    // 混合模式：两个都可用
                    VppModulePanel.IsEnabled = true;
                    YoloModulePanel.IsEnabled = true;
                    break;
            }
        }

        private System.Drawing.Bitmap CogImageToBitmap(Cognex.VisionPro.ICogImage cogImage)
        {
            try
            {
                var image8 = cogImage as Cognex.VisionPro.CogImage8Grey;
                if (image8 != null)
                    return image8.ToBitmap();

                var image24 = cogImage as Cognex.VisionPro.CogImage24PlanarColor;
                if (image24 != null)
                    return image24.ToBitmap();

                // fallback
                var display = new Cognex.VisionPro.CogImage8Grey();
                return new System.Drawing.Bitmap(1, 1);
            }
            catch
            {
                return null;
            }
        }

        // ================================================================
        // 配方操作
        // ================================================================
        private void NewRecipe()
        {
            _logService?.Info(LogCategory.RECIPE, "System", "用户操作: 新建配方");
            if (!CheckEngineer()) return;
            string input = Microsoft.VisualBasic.Interaction.InputBox(
                "请输入新配方名称:", "新建配方", _recipeService.GetNextRecipeName());
            if (!string.IsNullOrWhiteSpace(input))
            {
                try { _recipeService.CreateRecipe(input); }
                catch (Exception ex) { ShowError(ex.Message); }
            }
        }

        private void CopyRecipe()
        {
            _logService?.Info(LogCategory.RECIPE, "System", "用户操作: 复制配方");
            if (!CheckEngineer()) return;
            var recipes = _recipeService.GetAllRecipes();
            if (recipes.Count == 0) { ShowInfo("没有可复制的配方"); return; }
            string src = Microsoft.VisualBasic.Interaction.InputBox("源配方名称:", "复制配方", recipes[0].Name);
            string dst = Microsoft.VisualBasic.Interaction.InputBox("新配方名称:", "复制配方", _recipeService.GetNextRecipeName());
            if (!string.IsNullOrWhiteSpace(src) && !string.IsNullOrWhiteSpace(dst))
            {
                try { _recipeService.CopyRecipe(src, dst); }
                catch (Exception ex) { ShowError(ex.Message); }
            }
        }

        private void RenameRecipe()
        {
            _logService?.Info(LogCategory.RECIPE, "System", "用户操作: 重命名配方");
            if (!CheckEngineer()) return;
            string src = Microsoft.VisualBasic.Interaction.InputBox("当前配方名称:", "重命名配方", _recipeService.CurrentRecipeName);
            string dst = Microsoft.VisualBasic.Interaction.InputBox("新配方名称:", "重命名配方", "");
            if (!string.IsNullOrWhiteSpace(src) && !string.IsNullOrWhiteSpace(dst))
            {
                try { _recipeService.RenameRecipe(src, dst); }
                catch (Exception ex) { ShowError(ex.Message); }
            }
        }

        private void SwitchRecipe()
        {
            _logService?.Info(LogCategory.RECIPE, "System", "用户操作: 切换配方");
            var recipes = _recipeService.GetAllRecipes();
            string names = string.Join(", ", recipes.Select(r => r.Name));
            string sel = Microsoft.VisualBasic.Interaction.InputBox(
                "可用配方: " + names + "\n\n输入配方名称:", "切换配方", _recipeService.CurrentRecipeName);
            if (!string.IsNullOrWhiteSpace(sel))
            {
                if (_recipeService.SwitchRecipe(sel))
                {
                    // 记住当前配方，下次启动自动恢复
                    _appSettings.CurrentRecipe = sel;
                    SaveAppSettings();
                    string vppPath = _recipeService.CurrentVppPath;
                    if (File.Exists(vppPath))
                        _visionService.LoadJob(vppPath);
                    else
                        _visionService.NewJob();
                    RefreshRecipeDisplay();
                }
                else
                {
                    ShowError("配方 '" + sel + "' 不存在");
                }
            }
        }

        private void RefreshRecipeDisplay()
        {
            StsRecipe.Text = "配方: " + _recipeService.CurrentRecipeName;
            StsJob.Text = "VPP: " + (_visionService.IsJobLoaded ? _visionService.CurrentJobName : "未加载");
        }

        // ================================================================
        // 通讯
        // ================================================================
        private void OpenSerial()
        {
            if (_serialWindow == null || !_serialWindow.IsLoaded)
            {
                _serialWindow = new SerialWindow(_serialService, _serialConfig);
                _serialWindow.Owner = this;
                _serialWindow.Closed += (s2, ev2) => _serialWindow = null;
                WireSerialCallbacks();
            }
            _serialWindow.Show();
            _serialWindow.Activate();
        }

        private void WireSerialCallbacks()
        {
            if (_serialWindow == null) return;
            _serialWindow.ReconfigureAndStart = (portName, baud, parity, dataBits, stopBits, enc) =>
            {
                _serialService.Stop();
                var cfg = new SerialConfig
                {
                    PortName = portName,
                    BaudRate = baud,
                    Parity = parity,
                    DataBits = dataBits,
                    StopBits = stopBits
                };
                _serialConfig = cfg;
                _serialService = new SerialCommunicationService(_logService, cfg);
                _serialService.OnStatusChanged += running =>
                    Dispatcher.BeginInvoke(new Action(() =>
                        StsSerial.Text = running ? "  COM: 已连接  " : "  COM: 未连接  "));
                _serialService.OnError += errMsg =>
                    Dispatcher.BeginInvoke(new Action(() =>
                        _logService.Error(LogCategory.COM, "System", "串口错误: " + errMsg)));
                _logService.Info(LogCategory.SETTING, "System",
                    "串口已配置: " + portName + ", " + baud + "bps");
                return _serialService;
            };
            _serialWindow.StopService = () => _serialService.Stop();
        }

        private void OpenTcp()
        {
            if (_tcpWindow == null || !_tcpWindow.IsLoaded)
            {
                _tcpWindow = new TcpWindow(_tcpService, _tcpConfig);
                _tcpWindow.Owner = this;
                _tcpWindow.Closed += (s2, ev2) => _tcpWindow = null;
                WireTcpCallbacks();
            }
            _tcpWindow.Show();
            _tcpWindow.Activate();
        }

        private void WireTcpCallbacks()
        {
            if (_tcpWindow == null) return;
            _tcpWindow.ReconfigureAndStart = (role, ip, port, enc, byteOrder,
                timeout, startDelim, endDelim, separator,
                autoReply, autoReplyMsg, autoReconnect, reconnectInterval, reconnectMax) =>
            {
                _tcpService.Stop();
                var cfg = new TcpConfig
                {
                    Role = role == "Server" ? TcpRole.Server : TcpRole.Client,
                    IPAddress = ip, Port = port, Encoding = enc,
                    ByteOrder = byteOrder == "BigEndian" ? ByteOrder.BigEndian : ByteOrder.LittleEndian,
                    StartDelimiter = startDelim, EndDelimiter = endDelim, Separator = separator,
                    AutoReplyEnabled = autoReply, AutoReplyMessage = autoReplyMsg,
                    TimeoutMs = int.TryParse(timeout, out int to) ? to : 3000,
                };
                _tcpConfig = cfg;
                _tcpService = new TcpCommunicationService(_logService, cfg);
                _tcpService.OnStatusChanged += running =>
                    Dispatcher.BeginInvoke(new Action(() =>
                        StsTcp.Text = running ? "  TCP: 已连接  " : "  TCP: 未连接  "));
                _tcpService.OnError += errMsg =>
                    Dispatcher.BeginInvoke(new Action(() =>
                        _logService.Error(LogCategory.TCP, "System", "TCP 错误: " + errMsg)));
                _logService.Info(LogCategory.SETTING, "System",
                    "TCP 已启动: " + role + " " + ip + ":" + port);
                return _tcpService;
            };
            _tcpWindow.StopService = () => _tcpService.Stop();
        }

        // ================================================================
        // 用户
        // ================================================================
        private void ShowLoginDialog()
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 打开登录对话框");
            var dlg = new LoginDialog(_userService, false);
            dlg.Owner = this;
            dlg.ShowDialog();
        }

        private void ShowUnlockDialog()
        {
            var dlg = new LoginDialog(_userService, true);
            dlg.Owner = this;
            dlg.ShowDialog();
        }

        private void Logout()
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 退出登录");
            _userService.Logout();
            StsUser.Text = "  用户: 操作员  ";
            _logService.Info(LogCategory.SYSTEM, "System", "已退回操作员模式");
        }

        private void ChangePassword()
        {
            var user = _userService.CurrentUser;
            if (user == null || user.Role == UserRole.Operator)
            {
                ShowInfo("请先登录为工程师或管理员");
                return;
            }
            string oldPwd = Microsoft.VisualBasic.Interaction.InputBox("旧密码:", "修改密码", "");
            string newPwd = Microsoft.VisualBasic.Interaction.InputBox("新密码:", "修改密码", "");
            if (!string.IsNullOrWhiteSpace(oldPwd) && !string.IsNullOrWhiteSpace(newPwd))
            {
                if (_userService.ChangePassword(user.UserName, oldPwd, newPwd))
                    ShowInfo("密码修改成功，已保存到 Config\\users.ini");
                else
                    ShowError("旧密码错误");
            }
        }

        // ================================================================
        // 变量监视
        // ================================================================
        private void ShowVarMonitor()
        {
            if (!_visionService.IsJobLoaded) { ShowInfo("请先加载作业"); return; }
            var vars = _visionService.GetToolBlockVariables();
            string msg = string.Join("\n", vars.Select(kv => kv.Key + " = " + kv.Value));
            MessageBox.Show(string.IsNullOrEmpty(msg) ? "当前无输出变量" : msg,
                "变量监视", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        // ================================================================
        // 独立 WinForms 编辑器窗口
        // ================================================================
        private void SetupEditorCallbacks()
        {
            if (_editorForm == null) return;
            _editorForm.SaveCallback = () =>
            {
                // ★ 使用 _editingVisionService（用户实际编辑的工位），而非 _visionService（始终是工位0）
                var targetVs = _editingVisionService ?? _visionService;
                if (targetVs.IsJobLoaded)
                {
                    // 从 ToolBlockEditorForm 的编辑器取回最新 ToolBlock
                    var editedBlock = _editorForm.GetEditedToolBlock();
                    targetVs.SyncFromEditor(editedBlock);

                    if (string.IsNullOrEmpty(targetVs.CurrentJobPath))
                    {
                        // 新建的作业，需要另存为
                        string defaultPath = _recipeService.EnsureDefaultVpp();
                        var dlg = new Microsoft.Win32.SaveFileDialog
                        {
                            Title = "保存 VPP 作业",
                            Filter = "VisionPro 作业|*.vpp",
                            FileName = "DefaultJob.vpp",
                            InitialDirectory = System.IO.Path.GetDirectoryName(defaultPath)
                        };
                        if (dlg.ShowDialog() == true)
                        {
                            targetVs.SaveJobAs(dlg.FileName);
                            return true;
                        }
                        return false;
                    }
                    else
                    {
                        return targetVs.SaveJob();
                    }
                }
                return false;
            };
            _editorForm.GetJobNameCallback = () =>
                (_editingVisionService ?? _visionService).CurrentJobName;

            _editorForm.DiscardCallback = () =>
            {
                // 从磁盘重新加载 VPP，丢弃内存中的修改
                var targetVs = _editingVisionService ?? _visionService;
                string vppPath = targetVs.CurrentJobPath;
                if (!string.IsNullOrEmpty(vppPath) && File.Exists(vppPath))
                {
                    targetVs.LoadJob(vppPath);
                    _logService.Info(LogCategory.JOB, "System", "已从磁盘重新加载作业（修改已丢弃）: " + vppPath);
                }
            };
        }

        private void OpenToolBlockEditor()
        {
            _editingVisionService = _visionService; // ★ 记录正在编辑的 VisionService

            if (_editorForm == null || _editorForm.IsDisposed)
            {
                _editorForm = new ToolBlockEditorForm(_visionService.GetToolBlock());
                SetupEditorCallbacks();
            }
            _editorForm.UpdateToolBlock(_visionService.GetToolBlock());

            if (_visionService.IsJobLoaded)
            {
                _editorForm.Text = "VisionPro ToolBlock 编辑器 - " + _visionService.CurrentJobName;
                StsJob.Text = "编辑器已打开: " + _visionService.CurrentJobName;
            }
            _editorForm.Show();
            _editorForm.Activate();
        }

        // ================================================================
        // 统计刷新
        // ================================================================
        private void RefreshStatistics()
        {
            if (_resultService == null) return;
            TxtStatOk.Text = _resultService.OkCount.ToString();
            TxtStatNg.Text = _resultService.NgCount.ToString();
            TxtStatTotal.Text = _resultService.TotalCount.ToString();
            TxtStatYield.Text = _resultService.YieldRate.ToString("F1") + "%";
            TxtStatCycle.Text = _resultService.LastCycleTimeMs.ToString("F1") + " ms";

            // YOLO 统计累加
            TxtYoloOk.Text = _yoloOkCount.ToString();
            TxtYoloNg.Text = _yoloNgCount.ToString();
            TxtYoloTypes.Text = _lastYoloDefectTypes;
            TxtYoloTime.Text = _lastYoloCycleTimeMs > 0
                ? string.Format("{0:F1} ms", _lastYoloCycleTimeMs) : "--";

            UpdateStatsBarChart();
        }

        private void BtnStatClear_Click(object s, RoutedEventArgs e)
        {
            _logService?.Info(LogCategory.SYSTEM, "System", "用户操作: 清除统计数据");
            _resultService?.ResetCounters();
            _yoloOkCount = 0;
            _yoloNgCount = 0;
            _lastYoloCycleTimeMs = 0;
            _lastYoloDefectTypes = "--";
            UpdateStatsBarChart();
            RefreshStatistics();
            _logService.Info(LogCategory.SYSTEM, "System", "统计数据已清除");
        }

        /// <summary>刷新柱状图</summary>
        private void UpdateStatsBarChart()
        {
            if (_resultService == null) return;

            double maxVal = Math.Max(_resultService.TotalCount, 1);
            DrawBar(BarOk, _resultService.OkCount / maxVal, "#009600", _resultService.OkCount.ToString());
            DrawBar(BarNg, _resultService.NgCount / maxVal, "#DC3545", _resultService.NgCount.ToString());
            DrawBar(BarTotal, _resultService.TotalCount / maxVal, "#0078D7", _resultService.TotalCount.ToString());
            DrawBar(BarYield, _resultService.YieldRate / 100.0, "#17A2B8", _resultService.YieldRate.ToString("F1") + "%");
        }

        private void DrawBar(StackPanel panel, double ratio, string color, string value)
        {
            panel.Children.Clear();
            int barHeight = (int)(ratio * 100);
            if (barHeight < 4 && ratio > 0) barHeight = 4;

            // 数值标签
            panel.Children.Add(new System.Windows.Controls.TextBlock
            {
                Text = value,
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new System.Windows.Thickness(0, 0, 0, 2)
            });

            // 柱子
            var bar = new System.Windows.Controls.Border
            {
                Height = barHeight,
                Width = 46,
                Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFrom(color),
                CornerRadius = new System.Windows.CornerRadius(4, 4, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            panel.Children.Add(bar);
        }

        // ================================================================
        // 日志
        // ================================================================
        private bool PassLogFilter(LogEntry entry)
        {
            // DEBUG 默认不显示，只有勾选"调试"才显示
            if (entry.Level == LogLevel.DEBUG) return _filterDebug;
            if (entry.Level == LogLevel.ERROR && !_filterError) return false;
            if (entry.Level == LogLevel.WARN && !_filterWarn) return false;
            if (entry.Level == LogLevel.INFO && !_filterInfo) return false;
            return true;
        }

        private void RefreshLogFilter()
        {
            _logRows.Clear();
            foreach (var entry in _logService.GetLogs())
            {
                if (PassLogFilter(entry))
                    AddLogRow(entry);
            }
        }

        private void AddLogRow(LogEntry entry)
        {
            // 最新日志插入到最前面（置顶）
            _logRows.Insert(0, new LogRow
            {
                Time = entry.Timestamp.ToString("HH:mm:ss.fff"),
                Category = entry.Category.ToString(),
                Level = entry.Level.ToString(),
                User = entry.UserName,
                Message = entry.Message
            });
            // 限制内存中最多 500 行
            while (_logRows.Count > 500)
                _logRows.RemoveAt(_logRows.Count - 1);
        }

        // ================================================================
        // 权限检查
        // ================================================================
        private void UpdateVppOutputDisplay(InspectionResult result)
        {
            // VPP 输出变量 → 调试级别
            if (result.Variables != null && result.Variables.Count > 0)
            {
                foreach (var kv in result.Variables)
                {
                    string val = kv.Value?.ToString() ?? "null";
                    _logService.Debug(LogCategory.JOB, "System",
                        string.Format("输出 [{0}] = {1}", kv.Key, val));
                }
            }
            // VPP 报错 → 错误级别
            if (result.ErrorMessages != null)
            {
                foreach (var err in result.ErrorMessages)
                    _logService.Error(LogCategory.JOB, "System", err);
            }
            // 判定结果 → 信息级别（生产数据）
            _logService.Info(LogCategory.JOB, "System",
                string.Format("判定: {0} 耗时: {1:F0}ms {2}",
                result.VerdictDisplay, result.CycleTimeMs,
                _simImageService.CurrentFileName ?? "--"));
        }

        // ================================================================
        // 检测效果图
        // ================================================================
        private void ShowResultViewer()
        {
            var viewer = new ResultImageViewer();
            viewer.Owner = this;
            viewer.Show();
        }

        // ================================================================
        // 异常通知
        // ================================================================
        private void AddNotification(string msg)
        {
            _notifications.Insert(0,
                string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, msg));
            while (_notifications.Count > 50) _notifications.RemoveAt(_notifications.Count - 1);
            BtnNotify.Foreground = Brushes.Red;
            BtnNotify.ToolTip = string.Format("{0} 条异常", _notifications.Count);
        }

        private void BtnNotify_Click(object s, RoutedEventArgs e)
        {
            BtnNotify.Foreground = new SolidColorBrush(Color.FromRgb(135, 206, 235));
            // 弹出通知窗口
            var win = new Window
            {
                Title = "异常通知中心",
                Owner = this,
                Width = 500, Height = 350,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                WindowStyle = WindowStyle.ToolWindow
            };
            var grid = new Grid { Margin = new Thickness(8) };
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var listBox = new ListBox { FontSize = 11 };
            foreach (var n in _notifications) listBox.Items.Add(n);
            Grid.SetRow(listBox, 0);

            var btnClear = new Button { Content = "清除", Height = 26, Width = 60, HorizontalAlignment = HorizontalAlignment.Right };
            btnClear.Click += (s2, ev2) => { _notifications.Clear(); BtnNotify.Visibility = Visibility.Collapsed; win.Close(); };
            Grid.SetRow(btnClear, 1);

            grid.Children.Add(listBox);
            grid.Children.Add(btnClear);
            win.Content = grid;
            win.Show();
        }

        // ================================================================
        // 自定义运行界面（操作员窗口）
        // ================================================================
        private CogRecordDisplay _operatorDisplay;

        private void ShowOperatorView()
        {
            try
            {
                // 如果已存在旧窗口，关闭它
                if (_operatorDisplay != null)
                {
                    _operatorDisplay = null;
                }

                var win = new Window
                {
                    Title = "运行界面 - VisionInspection",
                    Owner = this,
                    Width = 900, Height = 650,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    WindowStyle = WindowStyle.SingleBorderWindow
                };
                win.Closed += (s2, ev2) => _operatorDisplay = null;

                var grid = new Grid { Margin = new Thickness(4) };
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var imageHost = new WindowsFormsHost();
                _operatorDisplay = new CogRecordDisplay();
                _operatorDisplay.Dock = System.Windows.Forms.DockStyle.Fill;
                imageHost.Child = _operatorDisplay;
                Grid.SetRow(imageHost, 0);

                // 等 Handle 创建后再设置 ActiveX 属性和图像
                _operatorDisplay.HandleCreated += (s3, ev3) =>
                {
                    _operatorDisplay.AutoFit = true;
                    if (_simImageService.CurrentImage != null)
                        _operatorDisplay.Image = _simImageService.CurrentImage;
                };

                var statPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                var txtOk = new TextBlock { Text = "OK: " + _resultService.OkCount, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Brushes.Green, Margin = new Thickness(10, 0, 10, 0) };
                var txtNg = new TextBlock { Text = "NG: " + _resultService.NgCount, FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Brushes.Red, Margin = new Thickness(10, 0, 10, 0) };
                statPanel.Children.Add(txtOk);
                statPanel.Children.Add(txtNg);
                Grid.SetRow(statPanel, 1);

                var btnPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 8)
                };
                var btnRun = new Button { Content = "▶ 运行一次", Width = 100, Height = 32, Background = Brushes.Green, Foreground = Brushes.White, FontWeight = FontWeights.Bold };
                btnRun.Click += (s2, ev2) =>
                {
                    try
                    {
                        RunOnce();
                        txtOk.Text = "OK: " + _resultService.OkCount;
                        txtNg.Text = "NG: " + _resultService.NgCount;
                        var record = _visionService.GetLastRunRecord();
                        if (record != null) _operatorDisplay.Record = record;
                        else if (_simImageService.CurrentImage != null) _operatorDisplay.Image = _simImageService.CurrentImage;
                    }
                    catch (Exception ex)
                    {
                        _logService.Error(LogCategory.SYSTEM, "System", "操作员窗口运行失败: " + ex.Message);
                    }
                };
                btnPanel.Children.Add(btnRun);
                Grid.SetRow(btnPanel, 2);

                grid.Children.Add(imageHost);
                grid.Children.Add(statPanel);
                grid.Children.Add(btnPanel);
                win.Content = grid;
                win.Show();
                win.Activate();
            }
            catch (Exception ex)
            {
                _logService.Error(LogCategory.SYSTEM, "System", "打开运行界面失败: " + ex.Message);
            }
        }

        private bool CheckEngineer()
        {
            if (!_userService.IsEngineerOrAbove)
            {
                ShowInfo("需要工程师或管理员权限\n请通过 用户→登录 切换账号");
                return false;
            }
            return true;
        }

        private void ShowInfo(string msg) =>
            MessageBox.Show(msg, "提示", MessageBoxButton.OK, MessageBoxImage.Information);

        private void ShowError(string msg) =>
            MessageBox.Show(msg, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    /// <summary>
    /// 日志行数据类（DataGrid 绑定）
    /// </summary>
    public class LogRow
    {
        public string Time { get; set; }
        public string Category { get; set; }
        public string Level { get; set; }
        public string User { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// 工位显示单元：WindowsFormsHost + CogRecordDisplay + 控制栏引用
    /// </summary>
    public class StationCellInfo
    {
        public System.Windows.Forms.Integration.WindowsFormsHost Host;
        public CogRecordDisplay Display;
        public System.Windows.Controls.TextBox NameTextBox;
    }
}
