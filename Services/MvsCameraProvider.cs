using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Cognex.VisionPro;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// 海康机器人 MVS SDK 相机 Provider — 纯反射调用，无需编译时引用
    /// </summary>
    public class MvsCameraProvider : ICameraProvider
    {
        private readonly ILogService _logService;
        private CameraConfig _config;
        private Assembly _sdkAssembly;
        private object _camera; // CCamera 实例
        private bool _connected, _grabbing;
        private string _deviceKey;
        private readonly object _imageLock = new object();
        private ICogImage _latestImage;
        private bool _hasNewImage;
        private Delegate _imageCallback;

        public string CameraInfo { get; private set; } = "";
        public bool IsConnected { get { return _connected && _camera != null; } }

        public MvsCameraProvider(ILogService logService)
        {
            _logService = logService;
        }

        private bool LoadSdk()
        {
            if (_sdkAssembly != null) return true;
            try
            {
                string sdkPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MvCameraControl.Net.dll");
                _sdkAssembly = Assembly.LoadFrom(sdkPath);
                _logService?.Info(LogCategory.CAMERA, "System", "MVS SDK 已加载: " + sdkPath);
                return true;
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.CAMERA, "System", "MVS SDK 加载失败: " + ex.Message);
                CameraInfo = "MVS SDK 加载失败";
                return false;
            }
        }

        public bool Connect(CameraConfig config)
        {
            _config = config ?? new CameraConfig();
            if (!LoadSdk()) return false;

            try
            {
                // 创建 CCamera
                Type cameraType = _sdkAssembly.GetType("MvCamCtrl.NET.CCamera");
                if (cameraType == null)
                {
                    // Try alternative namespace
                    cameraType = _sdkAssembly.GetType("CCamera");
                }
                if (cameraType == null)
                {
                    _logService?.Error(LogCategory.CAMERA, "System", "MVS SDK: 找不到 CCamera 类型");
                    return false;
                }
                _camera = Activator.CreateInstance(cameraType);

                // 枚举设备
                var enumMethod = cameraType.GetMethod("EnumDevices", BindingFlags.Public | BindingFlags.Static);
                if (enumMethod == null)
                {
                    _logService?.Error(LogCategory.CAMERA, "System", "MVS SDK: 找不到 EnumDevices 方法");
                    return false;
                }
                var devices = enumMethod.Invoke(null, null); // Dictionary or List

                if (devices == null)
                {
                    _logService?.Error(LogCategory.CAMERA, "System", "海康MVS: 未检测到相机");
                    CameraInfo = "海康MVS — 未检测到设备";
                    return false;
                }

                // Try enumerate as IDictionary
                string deviceKey = null;
                if (devices is System.Collections.IDictionary dict && dict.Count > 0)
                {
                    foreach (System.Collections.DictionaryEntry kv in dict)
                    {
                        deviceKey = kv.Key?.ToString();
                        var dev = kv.Value;
                        if (dev != null)
                        {
                            try
                            {
                                var snProp = dev.GetType().GetProperty("SerialNumber");
                                var modelProp = dev.GetType().GetProperty("ModelName");
                                // 读取用户自定义名称 (MVS 客户端中设置的 DeviceUserName)
                                var userNameProp = dev.GetType().GetProperty("DeviceUserName")
                                    ?? dev.GetType().GetProperty("UserDefinedName")
                                    ?? dev.GetType().GetProperty("CameraName");
                                string sn = snProp?.GetValue(dev)?.ToString() ?? "?";
                                string model = modelProp?.GetValue(dev)?.ToString() ?? "Unknown";
                                string userName = userNameProp?.GetValue(dev)?.ToString() ?? "";
                                string displayName = !string.IsNullOrEmpty(userName) ? userName : model;
                                CameraInfo = string.Format("海康MVS | {0} | S/N:{1}", displayName, sn);
                                // 优先按用户自定义名称匹配，再按序列号匹配
                                string target = _config.CameraSerialNumber?.Trim();
                                if (!string.IsNullOrEmpty(target) &&
                                    (sn == target || userName == target))
                                    break;
                            }
                            catch { }
                        }
                    }
                }
                else if (devices is System.Collections.IEnumerable enumerable)
                {
                    foreach (var dev in enumerable)
                    {
                        if (dev != null)
                        {
                            try
                            {
                                var keyProp = dev.GetType().GetProperty("Key") ?? dev.GetType().GetProperty("DeviceKey");
                                deviceKey = keyProp?.GetValue(dev)?.ToString();
                                break;
                            }
                            catch { break; }
                        }
                    }
                }

                _deviceKey = deviceKey;

                // 打开设备 — 尝试多种 Open 重载
                int ret = -1;
                // Open(string key)
                var openMethod = cameraType.GetMethod("Open", new[] { typeof(string) });
                if (openMethod != null && !string.IsNullOrEmpty(deviceKey))
                {
                    ret = (int)openMethod.Invoke(_camera, new object[] { deviceKey });
                }
                if (ret != 0)
                {
                    _logService?.Error(LogCategory.CAMERA, "System",
                        string.Format("海康MVS: 打开设备失败, ret={0}", ret));
                    return false;
                }

                // 开始采集
                var startGrabMethod = cameraType.GetMethod("StartGrabbing", Type.EmptyTypes);
                if (startGrabMethod != null)
                {
                    ret = (int)startGrabMethod.Invoke(_camera, null);
                }
                else
                {
                    var startGrabParamMethod = cameraType.GetMethod("StartGrabbing");
                    if (startGrabParamMethod != null)
                        ret = (int)startGrabParamMethod.Invoke(_camera, new object[] { "" });
                }

                if (ret != 0)
                {
                    _logService?.Error(LogCategory.CAMERA, "System",
                        string.Format("海康MVS: 采集失败, ret={0}", ret));
                    try { cameraType.GetMethod("Close")?.Invoke(_camera, null); } catch { }
                    _camera = null;
                    return false;
                }

                // 注册图像回调 — 尝试通过 SetImageCallback
                RegisterCallback(cameraType);

                _grabbing = true;
                _connected = true;
                _logService?.Info(LogCategory.CAMERA, "System", "海康MVS 相机已连接: " + CameraInfo);
                return true;
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.CAMERA, "System", "MVS 连接异常: " + ex.Message);
                return false;
            }
        }

        private void RegisterCallback(Type cameraType)
        {
            try
            {
                var cbDelegateType = _sdkAssembly.GetType("MvCamCtrl.NET.cbOutputDelegate");
                if (cbDelegateType == null) cbDelegateType = _sdkAssembly.GetType("cbOutputDelegate");
                if (cbDelegateType == null) return;

                // 创建反射回调
                MethodInfo handler = typeof(MvsCameraProvider).GetMethod("OnImageGrabbedReflect",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                _imageCallback = Delegate.CreateDelegate(cbDelegateType, this, handler);

                var setCbMethod = cameraType.GetMethod("SetImageCallback");
                setCbMethod?.Invoke(_camera, new object[] { _imageCallback });
            }
            catch (Exception ex)
            {
                _logService?.Warn(LogCategory.CAMERA, "System", "MVS 注册回调失败: " + ex.Message);
            }
        }

        // 回调签名: delegate(IntPtr, ref MV_FRAME_OUT_INFO, IntPtr)
        private void OnImageGrabbedReflect(IntPtr pData, object frameInfoObj, IntPtr pUser)
        {
            try
            {
                if (pData == IntPtr.Zero || frameInfoObj == null) return;
                Type fiType = frameInfoObj.GetType();
                var wProp = fiType.GetProperty("nWidth");
                var hProp = fiType.GetProperty("nHeight");
                int width = wProp != null ? Convert.ToInt32(wProp.GetValue(frameInfoObj)) : 0;
                int height = hProp != null ? Convert.ToInt32(hProp.GetValue(frameInfoObj)) : 0;
                if (width <= 0 || height <= 0) return;

                byte[] raw = new byte[width * height];
                Marshal.Copy(pData, raw, 0, raw.Length);

                Bitmap bmp = new Bitmap(width, height, PixelFormat.Format8bppIndexed);
                ColorPalette pal = bmp.Palette;
                for (int i = 0; i < 256; i++) pal.Entries[i] = Color.FromArgb(i, i, i);
                bmp.Palette = pal;
                var bd = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
                Marshal.Copy(raw, 0, bd.Scan0, raw.Length);
                bmp.UnlockBits(bd);

                ICogImage cog = null;
                try { cog = new CogImage24PlanarColor(bmp); bmp.Dispose(); }
                catch { bmp?.Dispose(); return; }

                lock (_imageLock) { _latestImage = cog; _hasNewImage = true; }
            }
            catch { }
        }

        public void Disconnect()
        {
            _connected = false; _grabbing = false;
            try
            {
                if (_camera != null)
                {
                    Type t = _camera.GetType();
                    t.GetMethod("StopGrabbing")?.Invoke(_camera, null);
                    t.GetMethod("Close")?.Invoke(_camera, null);
                }
            }
            catch { }
            _camera = null;
            _logService?.Info(LogCategory.CAMERA, "System", "海康MVS 已断开");
        }

        public ICogImage GrabImage()
        {
            if (!IsConnected) return null;
            int waited = 0;
            while (waited < 2000)
            {
                lock (_imageLock) { if (_hasNewImage) { _hasNewImage = false; return _latestImage; } }
                Thread.Sleep(10); waited += 10;
            }
            lock (_imageLock) { return _latestImage; }
        }

        public List<string> EnumerateDevices()
        {
            var list = new List<string>();
            try
            {
                if (!LoadSdk()) { list.Add("SDK 加载失败"); return list; }
                Type t = _sdkAssembly.GetType("MvCamCtrl.NET.CCamera") ?? _sdkAssembly.GetType("CCamera");
                if (t == null) { list.Add("找不到 CCamera 类型"); return list; }
                var m = t.GetMethod("EnumDevices", BindingFlags.Public | BindingFlags.Static);
                if (m == null) { list.Add("找不到 EnumDevices"); return list; }
                var devices = m.Invoke(null, null);
                if (devices is System.Collections.IDictionary dict)
                {
                    foreach (System.Collections.DictionaryEntry kv in dict)
                    {
                        var dev = kv.Value;
                        var sn = dev?.GetType().GetProperty("SerialNumber")?.GetValue(dev)?.ToString() ?? "?";
                        var model = dev?.GetType().GetProperty("ModelName")?.GetValue(dev)?.ToString() ?? "?";
                        var userNameProp = dev?.GetType().GetProperty("DeviceUserName")
                            ?? dev?.GetType().GetProperty("UserDefinedName")
                            ?? dev?.GetType().GetProperty("CameraName");
                        var userName = userNameProp?.GetValue(dev)?.ToString() ?? "";
                        if (!string.IsNullOrEmpty(userName))
                            list.Add(string.Format("[{0}] {1}  S/N:{2}", userName, model, sn));
                        else
                            list.Add(string.Format("[{0}] S/N:{1}", model, sn));
                    }
                }
                if (list.Count == 0) list.Add("未检测到设备");
            }
            catch (Exception ex) { list.Add("错误: " + ex.Message); }
            return list;
        }

        public void SetExposure(double us)
        {
            try { _camera?.GetType().GetMethod("SetParam")?.Invoke(_camera, new object[] { "ExposureTime", us }); }
            catch { }
        }

        public void SetGain(double gain)
        {
            try { _camera?.GetType().GetMethod("SetParam")?.Invoke(_camera, new object[] { "Gain", gain }); }
            catch { }
        }

        public void Dispose() { Disconnect(); }
    }
}