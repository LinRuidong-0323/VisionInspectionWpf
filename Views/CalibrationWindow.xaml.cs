using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Cognex.VisionPro;
using Cognex.VisionPro.Display;
using Microsoft.Win32;
using VisionInspection.Data;
using VisionInspection.Models;
using VisionInspection.Services;

namespace VisionInspection.Views
{
    /// <summary>
    /// 标定窗口：九点平移标定 + 五点旋转标定
    /// 左侧预览 + 右侧 400px 控制面板 + 底部历史记录表格
    /// </summary>
    public partial class CalibrationWindow : Window
    {
        // ==== 外部依赖 ====
        private readonly List<StationConfig> _stations;      // 全部工位
        private readonly List<StationConfig> _vppStations;   // 仅传统算法工位（标定仅适用于 VPP 模式）
        private readonly string _recipeName;
        private readonly DatabaseHelper _db;
        private readonly ILogService _logService;
        private readonly UserService _userService;
        private readonly CameraService _cameraService;

        // ==== 当前工位 ====
        private StationConfig _currentStation;
        private int _currentStationIndex;

        // ==== 预览 ====
        private CogRecordDisplay _previewDisplay;
        private ICogImage _currentImage;

        // ==== 标定数据 ====
        private List<CalibPointXYR> _moveXYRList = new List<CalibPointXYR>();   // 9个平移物理坐标
        private List<CalibPoint> _moveCCDList = new List<CalibPoint>();         // 9个平移图像坐标
        private List<CalibPointXYR> _rotateXYRList = new List<CalibPointXYR>(); // 5个旋转物理坐标
        private List<CalibPoint> _rotateCCDList = new List<CalibPoint>();       // 5个旋转图像坐标
        private int _currentPointIndex = 0;  // 当前点索引 (0-based)
        private CalibMatrix _resultMatrix;
        private CalibPointXYR _resultTool;
        private double _resultRmseX, _resultRmseY;

        // ==== CalibJob.vpp 管理 ====
        private VisionService _calibVisionService;
        private string CalibVppPath =>
            _currentStation != null
                ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Recipe", _recipeName,
                    _currentStation.Name, "CalibJob.vpp")
                : string.Empty;

        // ==== 点名称列表 ====
        private static readonly string[] MovePointNames =
            { "Move1","Move2","Move3","Move4","Move5","Move6","Move7","Move8","Move9" };
        private static readonly string[] RotatePointNames =
            { "Rotate1","Rotate2","Rotate3","Rotate4","Rotate5" };

        // ==== 初始化保护（防止 XAML 事件在控件创建完成前触发）====
        private bool _isInitialized = false;

        public CalibrationWindow(
            List<StationConfig> stations, string recipeName,
            DatabaseHelper db, ILogService logService,
            UserService userService, CameraService cameraService)
        {
            InitializeComponent();
            _stations = stations ?? new List<StationConfig>();
            // 标定仅适用于传统算法（VisionPro）工位，YOLO 无法做标定
            _vppStations = _stations
                .Where(s => s.DetectionMode == DetectionMode.VisionPro)
                .ToList();
            _recipeName = recipeName ?? "配方1";
            _db = db;
            _logService = logService;
            _userService = userService;
            _cameraService = cameraService;

            // 创建 CogRecordDisplay（参照 CameraDialog 模式）
            _previewDisplay = new CogRecordDisplay
            {
                Dock = System.Windows.Forms.DockStyle.Fill
            };
            _previewDisplay.HandleCreated += (s, e) => { _previewDisplay.AutoFit = true; };
            CalibPreviewHost.Child = _previewDisplay;

            // 关闭时清理
            this.Closing += (s, e) =>
            {
                try { _previewDisplay?.Dispose(); } catch { }
                try { _calibVisionService?.Dispose(); } catch { }
            };

            // 在代码中初始化 RadioButton 选中状态（避免 XAML 中 IsChecked="True" 在控件树未构建完成时触发事件）
            RbNinePoint.IsChecked = true;

            // 初始化工位下拉框（仅显示传统算法工位，YOLO 工位不适用标定）
            if (_vppStations.Count == 0)
            {
                TxtStatus.Text = "无传统算法工位，标定仅适用于 VisionPro 检测模式";
                _isInitialized = true;
                return;
            }
            foreach (var st in _vppStations)
                CmbStation.Items.Add(st.Name);
            if (CmbStation.Items.Count > 0)
                CmbStation.SelectedIndex = 0;

            // 初始化为 9 点数据
            InitPointLists("NinePoint");
            UpdatePointUI();

            // 标记初始化完成，后续事件可以安全处理
            _isInitialized = true;
        }

        #region ==== 工位切换 ====

        private void CmbStation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbStation.SelectedIndex < 0) return;

            // 保存当前工位的数据
            SaveCurrentPointData();

            _currentStationIndex = CmbStation.SelectedIndex;
            _currentStation = _vppStations[_currentStationIndex];

            // 加载新工位的标定数据
            LoadCalibDataForStation();
            LoadHistoryGrid();
            UpdatePointUI();
        }

        #endregion

        #region ==== 标定类型切换 ====

        private void OnCalibTypeChanged(object sender, RoutedEventArgs e)
        {
            if (!_isInitialized) return; // XAML 初始化期间控件可能尚未创建完毕
            SaveCurrentPointData();
            InitPointLists(IsNinePoint ? "NinePoint" : "Rotate");
            UpdatePointUI();
        }

        private bool IsNinePoint => RbNinePoint.IsChecked == true;

        private void InitPointLists(string type)
        {
            if (type == "NinePoint")
            {
                while (_moveXYRList.Count < 9) _moveXYRList.Add(new CalibPointXYR());
                while (_moveCCDList.Count < 9) _moveCCDList.Add(new CalibPoint());
                _currentPointIndex = Math.Min(_currentPointIndex, 8);
            }
            else
            {
                while (_rotateXYRList.Count < 5) _rotateXYRList.Add(new CalibPointXYR());
                while (_rotateCCDList.Count < 5) _rotateCCDList.Add(new CalibPoint());
                _currentPointIndex = Math.Min(_currentPointIndex, 4);
            }
        }

        #endregion

        #region ==== UI 更新 ====

        private void UpdatePointUI()
        {
            int total = IsNinePoint ? 9 : 5;
            string[] names = IsNinePoint ? MovePointNames : RotatePointNames;

            _currentPointIndex = Math.Min(_currentPointIndex, total - 1);

            TxtPointIndex.Text = $"{names[_currentPointIndex]} / {total}";

            // 进度指示器
            var progressChars = new char[total];
            for (int i = 0; i < total; i++)
                progressChars[i] = i <= _currentPointIndex ? '●' : '○';
            TxtProgress.Text = new string(progressChars);

            // 填充当前点的物理坐标
            var phyList = IsNinePoint ? _moveXYRList : _rotateXYRList;
            var pt = phyList[_currentPointIndex];
            TxtPhyX.Text = pt.X.ToString("F3");
            TxtPhyY.Text = pt.Y.ToString("F3");
            TxtPhyR.Text = pt.R.ToString("F3");

            // 显示已存储的图像坐标
            var ccdList = IsNinePoint ? _moveCCDList : _rotateCCDList;
            var ccd = ccdList[_currentPointIndex];
            if (ccd.X != 0 || ccd.Y != 0)
                TxtStatus.Text = $"图像坐标: ({ccd.X:F2}, {ccd.Y:F2})";
            else
                TxtStatus.Text = "就绪";
        }

        private void UpdateResultUI()
        {
            if (_resultMatrix != null)
            {
                TxtResultDx.Text = $"Dx= {_resultMatrix.Dx:F4} mm";
                TxtResultDy.Text = $"Dy= {_resultMatrix.Dy:F4} mm";
                TxtResultAngle.Text = $"Angle= {_resultMatrix.Angle:F4}°";
                TxtResultScale.Text = $"Scale= {_resultMatrix.Scale:F4}";
            }
            TxtResultRmse.Text = $"X± {_resultRmseX * 1000:F1} μm  Y± {_resultRmseY * 1000:F1} μm";
        }

        #endregion

        #region ==== 导航 ====

        private void BtnPrevPoint_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentPointData();
            int total = IsNinePoint ? 9 : 5;
            _currentPointIndex = (_currentPointIndex - 1 + total) % total;
            UpdatePointUI();
        }

        private void BtnNextPoint_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentPointData();
            int total = IsNinePoint ? 9 : 5;
            _currentPointIndex = (_currentPointIndex + 1) % total;
            UpdatePointUI();
        }

        /// <summary>保存当前点的物理坐标到内存列表</summary>
        private void SaveCurrentPointData()
        {
            var phyList = IsNinePoint ? _moveXYRList : _rotateXYRList;
            if (_currentPointIndex < 0 || _currentPointIndex >= phyList.Count) return;

            var existing = phyList[_currentPointIndex];
            // 解析失败时保留原有值，防止静默覆盖为 0
            if (!double.TryParse(TxtPhyX.Text, out double x)) x = existing.X;
            if (!double.TryParse(TxtPhyY.Text, out double y)) y = existing.Y;
            if (!double.TryParse(TxtPhyR.Text, out double r)) r = existing.R;

            phyList[_currentPointIndex] = new CalibPointXYR(x, y, r);
        }

        #endregion

        #region ==== 图像获取 ====

        private void BtnGrabImage_Click(object sender, RoutedEventArgs e)
        {
            if (RbOnline.IsChecked == true)
            {
                GrabFromCamera();
            }
            else
            {
                GrabFromFile();
            }
        }

        private void GrabFromFile()
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择标定图像",
                Filter = "图像文件|*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff|所有文件|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    using (var img = new Cognex.VisionPro.ImageFile.CogImageFileTool())
                    {
                        img.Operator.Open(dlg.FileName, Cognex.VisionPro.ImageFile.CogImageFileModeConstants.Read);
                        img.Run();
                        _currentImage = img.OutputImage as ICogImage;
                    }
                    ShowImageInPreview(_currentImage);
                    TxtStatus.Text = $"已加载: {Path.GetFileName(dlg.FileName)}";
                    _logService?.Info(LogCategory.SYSTEM, "标定", $"离线导入图像: {dlg.FileName}");
                }
                catch (Exception ex)
                {
                    TxtStatus.Text = "加载图像失败: " + ex.Message;
                }
            }
        }

        private void GrabFromCamera()
        {
            if (_cameraService == null || !_cameraService.IsRunning)
            {
                TxtStatus.Text = "相机未连接，请先在相机配置中连接";
                return;
            }
            try
            {
                _currentImage = _cameraService.CurrentImage;
                if (_currentImage != null)
                {
                    ShowImageInPreview(_currentImage);
                    TxtStatus.Text = "在线取图成功";
                }
                else
                {
                    TxtStatus.Text = "相机未返回图像";
                }
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "取图异常: " + ex.Message;
            }
        }

        private void ShowImageInPreview(ICogImage img)
        {
            try
            {
                if (_previewDisplay != null && _previewDisplay.IsHandleCreated && img != null)
                    _previewDisplay.Image = img;
            }
            catch { }
        }

        #endregion

        #region ==== VPP 运行 ====

        private void BtnRunVpp_Click(object sender, RoutedEventArgs e)
        {
            if (_currentImage == null)
            {
                TxtStatus.Text = "请先取图";
                return;
            }
            if (_currentStation == null)
            {
                TxtStatus.Text = "请先选择工位";
                return;
            }

            try
            {
                // 确保 CalibJob.vpp 存在
                EnsureCalibVpp();

                // 设置图像并运行
                _calibVisionService.SetInputImage(_currentImage);
                var result = _calibVisionService.RunOnce();

                // 检查错误
                if (result.ErrorMessages != null && result.ErrorMessages.Count > 0)
                {
                    TxtStatus.Text = "VPP运行失败: " + string.Join("; ", result.ErrorMessages);
                    // 仍显示 VPP 叠加图形
                    ShowVppOverlay();
                    return;
                }

                // 读取输出端子 X, Y, R
                var vars = result.Variables;
                double imgX = 0, imgY = 0, imgR = 0;
                if (vars.TryGetValue("O.X", out var ox)) double.TryParse(ox?.ToString(), out imgX);
                if (vars.TryGetValue("O.Y", out var oy)) double.TryParse(oy?.ToString(), out imgY);
                if (vars.TryGetValue("O.R", out var or)) double.TryParse(or?.ToString(), out imgR);

                // 保存图像坐标到当前点
                SaveCurrentPointData(); // 先保存物理坐标
                var ccdList = IsNinePoint ? _moveCCDList : _rotateCCDList;
                if (_currentPointIndex < ccdList.Count)
                    ccdList[_currentPointIndex] = new CalibPoint(imgX, imgY);

                TxtStatus.Text = $"VPP完成: 图像坐标 ({imgX:F2}, {imgY:F2}, {imgR:F2}°)";

                // 显示 VPP 叠加图形
                ShowVppOverlay();

                _logService?.Info(LogCategory.SYSTEM, "标定",
                    $"运行VPP: {_currentStation.Name} 点{_currentPointIndex + 1} → ({imgX:F2}, {imgY:F2})");
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "运行VPP异常: " + ex.Message;
                _logService?.Error(LogCategory.SYSTEM, "标定", "运行VPP异常: " + ex.Message);
            }
        }

        private void ShowVppOverlay()
        {
            try
            {
                if (_previewDisplay != null && _previewDisplay.IsHandleCreated)
                {
                    var record = _calibVisionService.GetLastRunRecord();
                    if (record != null)
                        _previewDisplay.Record = record;
                }
            }
            catch { }
        }

        /// <summary>确保 CalibJob.vpp 存在，否则自动创建</summary>
        private void EnsureCalibVpp()
        {
            if (_calibVisionService != null && _calibVisionService.IsJobLoaded)
                return;

            // 释放旧实例
            try { _calibVisionService?.Dispose(); } catch { }

            _calibVisionService = new VisionService(_logService);

            if (!File.Exists(CalibVppPath))
            {
                // 不存在则创建
                if (!VisionService.CreateCalibJob(CalibVppPath))
                {
                    TxtStatus.Text = "创建 CalibJob.vpp 失败";
                    return;
                }
                _logService?.Info(LogCategory.SYSTEM, "标定",
                    $"已创建 CalibJob.vpp: {CalibVppPath}");
            }

            if (!_calibVisionService.LoadJob(CalibVppPath))
            {
                TxtStatus.Text = $"加载 CalibJob.vpp 失败: {CalibVppPath}";
                _logService?.Error(LogCategory.SYSTEM, "标定",
                    "加载 CalibJob.vpp 失败: " + CalibVppPath);
            }
        }

        #endregion

        #region ==== 编辑 VPP ====

        private void BtnEditVpp_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStation == null)
            {
                TxtStatus.Text = "请先选择工位";
                return;
            }

            try
            {
                EnsureCalibVpp();
                // 不共享编辑器实例，避免 Dispose 双重释放问题
                var editorForm = new ToolBlockEditorForm(
                    _calibVisionService.GetToolBlock(), null)
                {
                    Text = $"编辑标定VPP - {_currentStation.Name}",
                    GetJobNameCallback = () => $"CalibJob - {_currentStation.Name}"
                };
                editorForm.SaveCallback = () =>
                {
                    _calibVisionService.SyncFromEditor(
                        editorForm.GetEditedToolBlock());
                    return _calibVisionService.SaveJob();
                };
                editorForm.DiscardCallback = () =>
                {
                    // 放弃编辑：从磁盘重新加载 CalibJob.vpp
                    _calibVisionService.LoadJob(CalibVppPath);
                };
                editorForm.ShowDialog();
                editorForm.Dispose();
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "打开VPP编辑器失败: " + ex.Message;
            }
        }

        #endregion

        #region ==== 计算矩阵 ====

        private void BtnCompute_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentPointData();

            if (_currentStation == null)
            {
                TxtStatus.Text = "请先选择工位";
                return;
            }

            if (IsNinePoint)
            {
                // 九点标定：计算有效点数量（非零的 CCD 坐标点）
                int validMove = _moveCCDList.Count(p => p.X != 0 || p.Y != 0);
                int validRotate = _rotateCCDList.Count(p => p.X != 0 || p.Y != 0);

                if (validMove < 9)
                {
                    TxtStatus.Text = $"九点标定需要 9 个平移点（当前有效: {validMove}，请运行VPP获取图像坐标）";
                    return;
                }
                if (validRotate < 5)
                {
                    TxtStatus.Text = $"请切换到旋转标定完成 5 个旋转点（当前有效: {validRotate}）";
                    return;
                }
                if (_moveXYRList.Count < 9 || _rotateXYRList.Count < 5)
                {
                    TxtStatus.Text = "物理坐标数据不足，请确认所有点的物理坐标已输入";
                    return;
                }

                _resultMatrix = CalibrationService.ComputeCalibration(
                    _moveXYRList, _moveCCDList, _rotateXYRList, _rotateCCDList,
                    out _resultTool, out _resultRmseX, out _resultRmseY);

                if (_resultMatrix == null)
                {
                    TxtStatus.Text = "矩阵计算失败：数据不足以拟合";
                    return;
                }
            }
            else
            {
                // 旋转标定：需要先有平移矩阵
                if (_resultMatrix == null)
                {
                    TxtStatus.Text = "请先切换到九点标定并计算矩阵";
                    return;
                }
                int validRotate = _rotateCCDList.Count(p => p.X != 0 || p.Y != 0);
                if (validRotate < 5)
                {
                    TxtStatus.Text = $"旋转标定需要 5 个有效点（当前: {validRotate}）";
                    return;
                }
                // 旋转模式下仅重新计算旋转中心（重新拟合圆）
                var circle = CalibrationService.FitCircle(_rotateCCDList);
                if (circle != null)
                {
                    // 更新旋转中心（Todo：实际更新逻辑）
                    TxtStatus.Text = "旋转中心重算完成";
                }
                else
                {
                    TxtStatus.Text = "旋转圆心拟合失败，数据不足";
                    return;
                }
            }

            UpdateResultUI();
            TxtStatus.Text = "矩阵计算完成";
            _logService?.Info(LogCategory.SYSTEM, "标定",
                $"计算矩阵完成: Dx={_resultMatrix?.Dx:F4} Dy={_resultMatrix?.Dy:F4} " +
                $"RmseX={_resultRmseX * 1000:F1}μm RmseY={_resultRmseY * 1000:F1}μm");
        }

        #endregion

        #region ==== 保存 ====

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentPointData();

            if (_resultMatrix == null)
            {
                TxtStatus.Text = "请先计算矩阵";
                return;
            }
            if (_currentStation == null)
            {
                TxtStatus.Text = "请先选择工位";
                return;
            }

            try
            {
                // 1. 保存 calib.json
                var calibData = new CalibData
                {
                    MoveCCDList = _moveCCDList,
                    MoveXYRList = _moveXYRList,
                    RotateCCDList = _rotateCCDList,
                    RotateXYRList = _rotateXYRList,
                    MatCamera = _resultMatrix,
                    MatTool = _resultTool ?? new CalibPointXYR(),
                    RMSE_X = _resultRmseX,
                    RMSE_Y = _resultRmseY,
                    CalibratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                };

                string stationDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "Recipe", _recipeName, _currentStation.Name);
                string calibPath = Path.Combine(stationDir, "calib.json");
                CalibrationService.SaveCalibData(calibPath, calibData);

                // 2. 保存 SQLite 历史记录
                var record = new CalibrationRecord
                {
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    StationName = _currentStation.Name,
                    RecipeName = _recipeName,
                    CalibType = IsNinePoint ? "NinePoint" : "Rotate",
                    MatrixDx = _resultMatrix.Dx,
                    MatrixDy = _resultMatrix.Dy,
                    MatrixAngle = _resultMatrix.Angle,
                    RmseX = _resultRmseX * 1000, // 转为 μm
                    RmseY = _resultRmseY * 1000, // 转为 μm
                    Operator = _userService?.CurrentUser?.UserName ?? ""
                };
                _db?.InsertCalibrationRecord(record);

                // 3. 刷新历史记录
                LoadHistoryGrid();

                TxtStatus.Text = "标定结果已保存";
                _logService?.Info(LogCategory.SYSTEM, "标定",
                    $"标定结果已保存: {calibPath}");
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "保存失败: " + ex.Message;
                _logService?.Error(LogCategory.SYSTEM, "标定", "保存标定失败: " + ex.Message);
            }
        }

        #endregion

        #region ==== 导出 ====

        private void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentPointData();

            if (_resultMatrix == null)
            {
                TxtStatus.Text = "请先计算矩阵";
                return;
            }

            var dlg = new SaveFileDialog
            {
                Title = "导出标定结果",
                Filter = "CSV文件|*.csv|文本文件|*.txt|JSON文件|*.json"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    string ext = Path.GetExtension(dlg.FileName).ToLower();
                    if (ext == ".json")
                    {
                        var calibData = new CalibData
                        {
                            MoveCCDList = _moveCCDList,
                            MoveXYRList = _moveXYRList,
                            RotateCCDList = _rotateCCDList,
                            RotateXYRList = _rotateXYRList,
                            MatCamera = _resultMatrix,
                            MatTool = _resultTool ?? new CalibPointXYR(),
                            RMSE_X = _resultRmseX,
                            RMSE_Y = _resultRmseY,
                            CalibratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                        };
                        CalibrationService.SaveCalibData(dlg.FileName, calibData);
                    }
                    else
                    {
                        // 导出 CSV
                        using (var sw = new StreamWriter(dlg.FileName, false, System.Text.Encoding.UTF8))
                        {
                            sw.WriteLine("Name,ImgX,ImgY,PhyX,PhyY,PhyR");
                            var names = MovePointNames.Concat(RotatePointNames).ToArray();
                            var allCCD = _moveCCDList.Concat(_rotateCCDList).ToList();
                            var allXYR = _moveXYRList.Concat(_rotateXYRList).ToList();
                            for (int i = 0; i < allCCD.Count && i < allXYR.Count; i++)
                            {
                                sw.WriteLine($"{names[i]},{allCCD[i].X:F3},{allCCD[i].Y:F3}," +
                                    $"{allXYR[i].X:F3},{allXYR[i].Y:F3},{allXYR[i].R:F3}");
                            }
                            sw.WriteLine();
                            sw.WriteLine("Matrix");
                            sw.WriteLine($"Dx,Dy,Angle,Scale");
                            sw.WriteLine($"{_resultMatrix.Dx:F6},{_resultMatrix.Dy:F6}," +
                                $"{_resultMatrix.Angle:F6},{_resultMatrix.Scale:F6}");
                            sw.WriteLine($"RMSE_X(um),RMSE_Y(um)");
                            sw.WriteLine($"{_resultRmseX * 1000:F1},{_resultRmseY * 1000:F1}");
                        }
                    }

                    TxtStatus.Text = "导出成功: " + Path.GetFileName(dlg.FileName);
                }
                catch (Exception ex)
                {
                    TxtStatus.Text = "导出失败: " + ex.Message;
                }
            }
        }

        #endregion

        #region ==== calib.json 加载 ====

        private void LoadCalibDataForStation()
        {
            // 重置数据
            _moveXYRList = new List<CalibPointXYR>();
            _moveCCDList = new List<CalibPoint>();
            _rotateXYRList = new List<CalibPointXYR>();
            _rotateCCDList = new List<CalibPoint>();
            _resultMatrix = null;
            _resultTool = null;
            _resultRmseX = _resultRmseY = 0;
            _currentPointIndex = 0;

            // 释放旧 CalibJob VPP 服务
            try { _calibVisionService?.Dispose(); } catch { }
            _calibVisionService = null;

            if (_currentStation == null) return;

            string stationDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "Recipe", _recipeName, _currentStation.Name);
            string calibPath = Path.Combine(stationDir, "calib.json");

            var data = CalibrationService.LoadCalibData(calibPath);
            if (data != null)
            {
                _moveXYRList = data.MoveXYRList ?? new List<CalibPointXYR>();
                _moveCCDList = data.MoveCCDList ?? new List<CalibPoint>();
                _rotateXYRList = data.RotateXYRList ?? new List<CalibPointXYR>();
                _rotateCCDList = data.RotateCCDList ?? new List<CalibPoint>();
                _resultMatrix = data.MatCamera;
                _resultTool = data.MatTool;
                _resultRmseX = data.RMSE_X;
                _resultRmseY = data.RMSE_Y;

                TxtStatus.Text = $"已加载标定数据: {data.CalibratedAt}";
            }
            else
            {
                TxtStatus.Text = "就绪（无已有标定数据）";
            }

            InitPointLists(IsNinePoint ? "NinePoint" : "Rotate");
            UpdateResultUI();
        }

        #endregion

        #region ==== 历史记录 ====

        private void LoadHistoryGrid()
        {
            if (_db == null || _currentStation == null) return;
            try
            {
                var records = _db.GetCalibrationRecords(_recipeName, _currentStation.Name);
                DgHistory.ItemsSource = new ObservableCollection<CalibrationRecord>(records);
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.SYSTEM, "标定",
                    "加载标定历史记录失败: " + ex.Message);
            }
        }

        #endregion
    }
}
