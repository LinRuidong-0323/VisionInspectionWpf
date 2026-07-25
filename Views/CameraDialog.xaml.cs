using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Cognex.VisionPro;
using Cognex.VisionPro.Display;
using VisionInspection.Models;
using VisionInspection.Services;

namespace VisionInspection.Views
{
    /// <summary>
    /// 相机配置与选择对话框
    /// </summary>
    public partial class CameraDialog : Window
    {
        private readonly CameraService _cameraService;
        private readonly ILogService _logService;
        private readonly CameraConfig _config;
        private CogRecordDisplay _previewDisplay;
        private bool _resultSaved;

        public CameraDialog(CameraService cameraService, ILogService logService, CameraConfig config)
        {
            InitializeComponent();
            _cameraService = cameraService;
            _logService = logService;
            _config = config ?? new CameraConfig();

            // 初始化预览窗口
            _previewDisplay = new CogRecordDisplay { Dock = System.Windows.Forms.DockStyle.Fill };
            _previewDisplay.HandleCreated += (s, e) => { _previewDisplay.AutoFit = true; };
            PreviewHost.Child = _previewDisplay;

            // 订阅相机图像事件，连续模式时自动刷新预览
            _cameraService.OnImageReady += OnCameraImageReady;

            this.Closing += (s, e) =>
            {
                _cameraService.OnImageReady -= OnCameraImageReady;
                try { _previewDisplay?.Dispose(); } catch { }
            };

            LoadCurrentConfig();
        }

        private void OnCameraImageReady(ICogImage img)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    if (_previewDisplay != null && _previewDisplay.IsHandleCreated)
                        _previewDisplay.Image = img;
                }
                catch { }
            }));
        }

        /// <summary>用户是否点击了保存</summary>
        public bool ResultSaved => _resultSaved;

        private void LoadCurrentConfig()
        {
            // 第三方 SDK 开关
            ChkNativeSdk.IsChecked = _config.NativeSdkEnabled;
            PanelNativeSdk.Visibility = _config.NativeSdkEnabled ? Visibility.Visible : Visibility.Collapsed;

            // SDK 类型（如果未启用第三方 SDK 但之前选了第三方，回退到 Cognex）
            if (!_config.NativeSdkEnabled && _config.SdkType != CameraSdkType.CogAcqFifoTool)
                _config.SdkType = CameraSdkType.CogAcqFifoTool;

            switch (_config.SdkType)
            {
                case CameraSdkType.HikvisionMvs:
                    RbHikvision.IsChecked = true;
                    break;
                case CameraSdkType.Huarvision:
                    RbHuarvision.IsChecked = true;
                    break;
                default:
                    RbCognex.IsChecked = true;
                    break;
            }

            // 采集模式
            CmbCaptureMode.SelectedIndex = _config.CaptureMode == "Trigger" ? 1 : 0;

            // 参数
            CmbSerial.Text = _config.CameraSerialNumber ?? "";
            TxtExposure.Text = _config.ExposureUs.ToString();
            TxtGain.Text = _config.Gain.ToString();

            // 像素格式
            string fmt = (_config.PixelFormat ?? "Mono8").ToUpperInvariant();
            if (fmt == "BAYERRG8")
                CmbPixelFormat.SelectedIndex = 1;
            else if (fmt == "RGB8" || fmt.Contains("RGB"))
                CmbPixelFormat.SelectedIndex = 2;
            else
                CmbPixelFormat.SelectedIndex = 0;
        }

        private CameraConfig BuildConfig()
        {
            var cfg = new CameraConfig();

            // SDK 类型
            if (RbHikvision.IsChecked == true)
                cfg.SdkType = CameraSdkType.HikvisionMvs;
            else if (RbHuarvision.IsChecked == true)
                cfg.SdkType = CameraSdkType.Huarvision;
            else
                cfg.SdkType = CameraSdkType.CogAcqFifoTool;

            // 采集模式
            cfg.CaptureMode = CmbCaptureMode.SelectedIndex == 1 ? "Trigger" : "Continuous";

            // 参数
            cfg.CameraSerialNumber = CmbSerial.Text?.Trim() ?? "";
            double.TryParse(TxtExposure.Text, out double exp);
            cfg.ExposureUs = exp > 0 ? exp : 5000;
            double.TryParse(TxtGain.Text, out double gain);
            cfg.Gain = gain >= 0 ? gain : 1.0;

            // 像素格式
            if (CmbPixelFormat.SelectedIndex == 1)
                cfg.PixelFormat = "BayerRG8";
            else if (CmbPixelFormat.SelectedIndex == 2)
                cfg.PixelFormat = "RGB8";
            else
                cfg.PixelFormat = "Mono8";

            return cfg;
        }

        private CameraSdkType GetSelectedSdkType()
        {
            if (RbHikvision.IsChecked == true) return CameraSdkType.HikvisionMvs;
            if (RbHuarvision.IsChecked == true) return CameraSdkType.Huarvision;
            return CameraSdkType.CogAcqFifoTool;
        }

        private void LstDevices_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (LstDevices.SelectedItem == null) return;
            string sel = LstDevices.SelectedItem.ToString();
            int snIdx = sel.IndexOf("S/N:");
            if (snIdx >= 0)
            {
                string sn = sel.Substring(snIdx + 4).Trim();
                if (!string.IsNullOrEmpty(sn) && sn != "?")
                {
                    CmbSerial.Text = sn;
                }
            }
        }

        private void OnNativeSdkChanged(object sender, RoutedEventArgs e)
        {
            bool enabled = ChkNativeSdk.IsChecked == true;
            PanelNativeSdk.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (!enabled)
            {
                // 关闭第三方 SDK 时强制切回 Cognex
                RbCognex.IsChecked = true;
            }
        }

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshDeviceList();
        }

        private void RefreshDeviceList()
        {
            LstDevices.Items.Clear();
            CmbSerial.Items.Clear();
            string prevSerial = CmbSerial.Text;
            TxtStatus.Text = "正在枚举设备...";

            try
            {
                var tempConfig = BuildConfig();
                _cameraService.SetConfig(tempConfig);

                var devices = _cameraService.EnumerateCameras();
                if (devices != null)
                {
                    foreach (var dev in devices)
                    {
                        LstDevices.Items.Add(dev);
                        // 从设备信息中提取序列号填入下拉
                        int snIdx = dev.IndexOf("S/N:");
                        if (snIdx >= 0)
                        {
                            string sn = dev.Substring(snIdx + 4).Trim();
                            if (!string.IsNullOrEmpty(sn) && sn != "?" && !CmbSerial.Items.Contains(sn))
                                CmbSerial.Items.Add(sn);
                        }
                    }
                }

                if (LstDevices.Items.Count == 0)
                    LstDevices.Items.Add("(未检测到相机设备)");

                // 恢复之前的选择
                if (!string.IsNullOrEmpty(prevSerial) && CmbSerial.Items.Contains(prevSerial))
                    CmbSerial.SelectedItem = prevSerial;
                else if (CmbSerial.Items.Count > 0)
                    CmbSerial.SelectedIndex = 0;

                TxtStatus.Text = string.Format("枚举完成 — 找到 {0} 个设备", LstDevices.Items.Count);
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "枚举失败: " + ex.Message;
                LstDevices.Items.Add("(枚举失败: " + ex.Message + ")");
            }
        }

        private void BtnConnect_Click(object sender, RoutedEventArgs e)
        {
            TxtStatus.Text = "正在连接...";

            try
            {
                var cfg = BuildConfig();
                _cameraService.SetConfig(cfg);
                bool ok = _cameraService.Start();

                if (ok)
                {
                    TxtStatus.Text = "连接成功: " + _cameraService.CameraInfo;
                    _logService?.Info(LogCategory.CAMERA, "System", "相机已通过对话框连接: " + _cameraService.CameraInfo);
                }
                else
                {
                    TxtStatus.Text = "连接失败";
                }
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "连接异常: " + ex.Message;
                _logService?.Error(LogCategory.CAMERA, "System", "相机对话框连接异常: " + ex.Message);
            }
        }

        private void BtnGrabOnce_Click(object sender, RoutedEventArgs e)
        {
            if (!_cameraService.IsRunning)
            {
                TxtStatus.Text = "请先连接相机";
                return;
            }
            try
            {
                // 临时启动采集获取一帧（如果相机未在采集状态）
                var img = _cameraService.CurrentImage;
                if (img != null)
                {
                    ShowImageInPreview(img);
                    TxtStatus.Text = "单帧采集成功";
                }
                else
                {
                    TxtStatus.Text = "采集失败 — 未收到图像";
                }
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "采集异常: " + ex.Message;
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

        private void BtnDisconnect_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                _cameraService.Stop();
                TxtStatus.Text = "已断开";
                _logService?.Info(LogCategory.CAMERA, "System", "相机已通过对话框断开");
            }
            catch (Exception ex)
            {
                TxtStatus.Text = "断开异常: " + ex.Message;
            }
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var cfg = BuildConfig();
            // 将新配置写入原 CameraConfig 对象
            _config.NativeSdkEnabled = ChkNativeSdk.IsChecked == true;
            _config.SdkType = cfg.SdkType;
            _config.CameraSerialNumber = cfg.CameraSerialNumber;
            _config.ExposureUs = cfg.ExposureUs;
            _config.Gain = cfg.Gain;
            _config.PixelFormat = cfg.PixelFormat;
            _config.CaptureMode = cfg.CaptureMode;

            // 应用配置到 CameraService
            _cameraService.SetConfig(_config);

            // 自动连接
            if (ChkAutoConnect.IsChecked == true && !_cameraService.IsRunning)
            {
                try
                {
                    bool ok = _cameraService.Start();
                    TxtStatus.Text = ok ? "已保存并连接" : "已保存 (连接失败)";
                }
                catch (Exception ex)
                {
                    TxtStatus.Text = "已保存 (连接异常: " + ex.Message + ")";
                }
            }
            else
            {
                TxtStatus.Text = "配置已保存";
            }

            _resultSaved = true;
            _logService?.Info(LogCategory.CAMERA, "System",
                "相机配置已保存: SDK=" + cfg.SdkType + " S/N=" + cfg.CameraSerialNumber);

            // 延迟关闭让用户看到状态
            var timer = new System.Windows.Threading.DispatcherTimer();
            timer.Interval = TimeSpan.FromMilliseconds(600);
            timer.Tick += (s2, ev2) =>
            {
                timer.Stop();
                this.DialogResult = true;
                this.Close();
            };
            timer.Start();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }
}