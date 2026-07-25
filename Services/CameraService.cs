using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Cognex.VisionPro;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// 相机采集 Provider 接口
    /// </summary>
    public interface ICameraProvider : IDisposable
    {
        /// <summary>连接相机</summary>
        bool Connect(CameraConfig config);

        /// <summary>断开连接</summary>
        void Disconnect();

        /// <summary>采集一帧图像，失败返回 null</summary>
        ICogImage GrabImage();

        /// <summary>枚举可用设备名</summary>
        List<string> EnumerateDevices();

        /// <summary>设置曝光时间（微秒）</summary>
        void SetExposure(double us);

        /// <summary>设置增益</summary>
        void SetGain(double gain);

        /// <summary>相机信息字符串</summary>
        string CameraInfo { get; }

        /// <summary>是否已连接</summary>
        bool IsConnected { get; }
    }

    public class CameraService : IDisposable
    {
        private readonly ILogService _logService;
        private CameraConfig _config;
        private ICameraProvider _provider;
        private bool _isRunning;
        private Thread _acqThread;
        private CancellationTokenSource _cts;
        private Stopwatch _fpsStopwatch = new Stopwatch();
        private int _frameCount;
        private int _reconnectAttempts;
        private const int MaxReconnectAttempts = 5;
        private const int ReconnectIntervalMs = 3000;

        public ICogImage CurrentImage { get; private set; }
        public ImageSourceType SourceType => ImageSourceType.Camera;
        public bool IsRunning => _isRunning;
        public string CameraInfo { get; private set; } = "";
        public double FrameRate { get; private set; }

        public event Action<ICogImage> OnImageReady;
        public event Action<bool> OnConnectionChanged;
        public event Action<string> OnError;

        public CameraService(ILogService logService)
        {
            _logService = logService;
        }

        /// <summary>
        /// 设置相机配置并创建对应的 Provider
        /// </summary>
        public void SetConfig(CameraConfig config)
        {
            _config = config ?? new CameraConfig();

            // 释放旧 provider
            if (_provider != null)
            {
                try { _provider.Disconnect(); } catch { }
                try { _provider.Dispose(); } catch { }
                _provider = null;
            }

            // 根据 SDK 类型创建 Provider
            _provider = CreateProvider(_config.SdkType);
            _logService?.Info(LogCategory.CAMERA, "System", "相机配置已更新 (SDK=" + _config.SdkType + ")");
        }

        private ICameraProvider CreateProvider(CameraSdkType sdkType)
        {
            switch (sdkType)
            {
                case CameraSdkType.HikvisionMvs:
                    try
                    {
                        return new MvsCameraProvider(_logService);
                    }
                    catch (Exception ex)
                    {
                        _logService?.Error(LogCategory.CAMERA, "System",
                            "无法创建海康MVS Provider (DLL缺失?): " + ex.Message);
                        return new CogAcqFifoToolProvider(_logService);
                    }
                case CameraSdkType.Huarvision:
                    try
                    {
                        return new HuarvCameraProvider(_logService);
                    }
                    catch (Exception ex)
                    {
                        _logService?.Error(LogCategory.CAMERA, "System",
                            "无法创建华睿Provider (DLL缺失?): " + ex.Message);
                        return new CogAcqFifoToolProvider(_logService);
                    }
                case CameraSdkType.CogAcqFifoTool:
                default:
                    return new CogAcqFifoToolProvider(_logService);
            }
        }

        public bool Start()
        {
            if (_isRunning) return true;
            if (_config == null)
            {
                _config = new CameraConfig();
            }
            if (_provider == null)
            {
                _provider = CreateProvider(_config.SdkType);
            }

            try
            {
                // 连接相机
                if (!_provider.IsConnected)
                {
                    if (!_provider.Connect(_config))
                    {
                        _logService?.Error(LogCategory.CAMERA, "System", "相机连接失败");
                        OnError?.Invoke("相机连接失败，请检查相机是否上电并已连接");
                        return false;
                    }
                }

                _cts = new CancellationTokenSource();
                _acqThread = new Thread(AcquisitionLoop) { IsBackground = true };
                _isRunning = true;
                _acqThread.Start();
                _logService?.Info(LogCategory.CAMERA, "System", "相机服务已启动");
                CameraInfo = _provider.CameraInfo;
                OnConnectionChanged?.Invoke(true);
                return true;
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.CAMERA, "System", "相机启动失败: " + ex.Message);
                OnError?.Invoke(ex.Message);
                return false;
            }
        }

        public void Stop()
        {
            _isRunning = false;
            _cts?.Cancel();
            try { _provider?.Disconnect(); } catch { }
            _logService?.Info(LogCategory.CAMERA, "System", "相机服务已停止");
            OnConnectionChanged?.Invoke(false);
        }

        private void AcquisitionLoop()
        {
            while (_isRunning && !_cts.Token.IsCancellationRequested)
            {
                try
                {
                    if (_provider == null || !_provider.IsConnected)
                    {
                        Thread.Sleep(ReconnectIntervalMs);
                        continue;
                    }

                    ICogImage img = _provider.GrabImage();
                    if (img != null)
                    {
                        CurrentImage = img;
                        _frameCount++;
                        UpdateFps();
                        OnImageReady?.Invoke(img);
                    }
                }
                catch (Exception ex)
                {
                    _logService?.Error(LogCategory.CAMERA, "System", "相机采集异常: " + ex.Message);
                    _reconnectAttempts++;
                    if (_reconnectAttempts > MaxReconnectAttempts)
                    {
                        OnError?.Invoke("相机采集连续失败");
                        Stop();
                        return;
                    }
                    Thread.Sleep(ReconnectIntervalMs);
                }
            }
        }

        private void UpdateFps()
        {
            if (!_fpsStopwatch.IsRunning)
            {
                _fpsStopwatch.Restart();
                _frameCount = 0;
                return;
            }
            if (_fpsStopwatch.ElapsedMilliseconds >= 1000)
            {
                FrameRate = _frameCount * 1000.0 / _fpsStopwatch.ElapsedMilliseconds;
                _fpsStopwatch.Restart();
                _frameCount = 0;
            }
        }

        public List<string> EnumerateCameras()
        {
            if (_provider != null)
            {
                try
                {
                    var devices = _provider.EnumerateDevices();
                    if (devices != null && devices.Count > 0)
                        return devices;
                }
                catch (Exception ex)
                {
                    _logService?.Error(LogCategory.CAMERA, "System",
                        "枚举相机失败: " + ex.Message);
                }
            }

            var cameras = new List<string>();
            cameras.Add("未检测到相机或枚举失败");
            return cameras;
        }

        public void SetExposure(double us)
        {
            if (_provider != null && _provider.IsConnected)
            {
                try { _provider.SetExposure(us); }
                catch (Exception ex)
                { _logService?.Error(LogCategory.CAMERA, "System", "设置曝光失败: " + ex.Message); }
            }
        }

        public void SetGain(double gain)
        {
            if (_provider != null && _provider.IsConnected)
            {
                try { _provider.SetGain(gain); }
                catch (Exception ex)
                { _logService?.Error(LogCategory.CAMERA, "System", "设置增益失败: " + ex.Message); }
            }
        }

        public CameraSdkType CurrentSdkType
        {
            get
            {
                if (_config != null) return _config.SdkType;
                return CameraSdkType.CogAcqFifoTool;
            }
        }

        public void Dispose()
        {
            Stop();
            _cts?.Dispose();
            if (_provider != null)
            {
                try { _provider.Dispose(); } catch { }
                _provider = null;
            }
        }
    }
}