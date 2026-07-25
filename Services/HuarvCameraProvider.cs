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
    /// 华睿 MV Viewer SDK 相机 Provider — 纯反射调用，无需编译时引用
    /// </summary>
    public class HuarvCameraProvider : ICameraProvider
    {
        private readonly ILogService _logService;
        private CameraConfig _config;
        private Assembly _sdkAssembly;
        private object _camera; // IMVSC/XCamera 实例 (反射)
        private bool _connected, _grabbing;
        private readonly object _imageLock = new object();
        private ICogImage _latestImage;
        private bool _hasNewImage;

        public string CameraInfo { get; private set; } = "";
        public bool IsConnected { get { return _connected && _camera != null; } }

        public HuarvCameraProvider(ILogService logService)
        {
            _logService = logService;
        }

        private bool LoadSdk()
        {
            if (_sdkAssembly != null) return true;
            try
            {
                string sdkPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MVSDK_Net.dll");
                _sdkAssembly = Assembly.LoadFrom(sdkPath);
                _logService?.Info(LogCategory.CAMERA, "System", "华睿 SDK 已加载: " + sdkPath);
                return true;
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.CAMERA, "System", "华睿 SDK 加载失败: " + ex.Message);
                CameraInfo = "华睿 SDK 加载失败";
                return false;
            }
        }

        public bool Connect(CameraConfig config)
        {
            _config = config ?? new CameraConfig();
            if (!LoadSdk()) return false;

            try
            {
                // 枚举设备: IMVSC.EnumDevice(DeviceType.GigEVision, ref count, devices[])
                Type imvscType = _sdkAssembly.GetType("IMV.IMVSC") ?? _sdkAssembly.GetType("IMVSC");
                if (imvscType == null) { _logService?.Error(LogCategory.CAMERA, "System", "华睿: 找不到 IMVSC 类型"); return false; }

                var enumMethod = imvscType.GetMethod("EnumDevice", BindingFlags.Public | BindingFlags.Static);
                if (enumMethod == null) { _logService?.Error(LogCategory.CAMERA, "System", "华睿: 找不到 EnumDevice"); return false; }

                // 获取枚举方法参数类型
                var enumParams = enumMethod.GetParameters();
                string deviceKey = null;
                string modelName = "?"; string serialNum = "?";

                if (enumParams.Length >= 2)
                {
                    // 先获取设备数量: EnumDevice(deviceType, ref count)
                    uint deviceCount = 0;
                    var deviceTypeObj = GetDeviceTypeEnum(imvscType);
                    var countArgs = new object[] { deviceTypeObj ?? (object)0, deviceCount };
                    enumMethod.Invoke(null, countArgs);
                    deviceCount = Convert.ToUInt32(countArgs[1]);

                    if (deviceCount > 0)
                    {
                        // 创建 DeviceInfo 数组并获取设备列表
                        Type deviceInfoType = _sdkAssembly.GetType("IMVSC+DeviceInfo")
                            ?? _sdkAssembly.GetType("IMV.IMVSC+DeviceInfo");
                        if (deviceInfoType == null)
                        {
                            foreach (var nt in _sdkAssembly.GetTypes())
                                if (nt.Name.Contains("DeviceInfo") || nt.Name.Contains("deviceInfo"))
                                { deviceInfoType = nt; break; }
                        }

                        if (deviceInfoType != null)
                        {
                            Array deviceArray = Array.CreateInstance(deviceInfoType, (int)deviceCount);
                            var listArgs = new object[] { deviceTypeObj ?? (object)0, deviceCount, deviceArray };
                            int ret = Convert.ToInt32(enumMethod.Invoke(null, listArgs));
                            if (ret == 0) // IMV_OK = 0
                            {
                                for (int i = 0; i < deviceCount; i++)
                                {
                                    var dev = deviceArray.GetValue(i);
                                    var keyProp = dev.GetType().GetProperty("cameraKey") ?? dev.GetType().GetProperty("CameraKey");
                                    var snProp = dev.GetType().GetProperty("serialNumber") ?? dev.GetType().GetProperty("SerialNumber");
                                    var modelProp = dev.GetType().GetProperty("modelName") ?? dev.GetType().GetProperty("ModelName");
                                    // 读取用户自定义名称
                                    var userNameProp = dev.GetType().GetProperty("cameraName")
                                        ?? dev.GetType().GetProperty("CameraName")
                                        ?? dev.GetType().GetProperty("UserDefinedName")
                                        ?? dev.GetType().GetProperty("DeviceUserName");
                                    deviceKey = keyProp?.GetValue(dev)?.ToString();
                                    serialNum = snProp?.GetValue(dev)?.ToString() ?? "?";
                                    modelName = modelProp?.GetValue(dev)?.ToString() ?? "?";
                                    string userName = userNameProp?.GetValue(dev)?.ToString() ?? "";
                                    string target = _config.CameraSerialNumber?.Trim();
                                    if (!string.IsNullOrEmpty(target) &&
                                        (serialNum == target || userName == target))
                                        break;
                                }
                            }
                        }
                    }
                }

                if (string.IsNullOrEmpty(deviceKey))
                {
                    _logService?.Error(LogCategory.CAMERA, "System", "华睿: 未检测到相机设备");
                    CameraInfo = "华睿 — 未检测到设备";
                    return false;
                }

                CameraInfo = string.Format("华睿 | {0} | S/N:{1}", modelName, serialNum);

                // 连接相机
                Type camType = _sdkAssembly.GetType("IMV.XCamera") ?? _sdkAssembly.GetType("XCamera");
                if (camType == null)
                {
                    foreach (var t in _sdkAssembly.GetTypes())
                        if (t.Name.Contains("Camera") && !t.Name.Contains("Info") && !t.Name.Contains("Device"))
                        { camType = t; break; }
                }
                if (camType == null) { _logService?.Error(LogCategory.CAMERA, "System", "华睿: 找不到相机类型"); return false; }
                _camera = Activator.CreateInstance(camType);

                // Connect(deviceKey) or Open(deviceKey)
                var connectMethod = camType.GetMethod("Connect", new[] { typeof(string) })
                    ?? camType.GetMethod("Open", new[] { typeof(string) })
                    ?? camType.GetMethod("OpenDevice");
                if (connectMethod == null) { _logService?.Error(LogCategory.CAMERA, "System", "华睿: 找不到 Open/Connect 方法"); return false; }

                int retVal = Convert.ToInt32(connectMethod.Invoke(_camera, new object[] { deviceKey }));
                if (retVal != 0)
                {
                    _logService?.Error(LogCategory.CAMERA, "System", string.Format("华睿: 连接失败 ret={0}", retVal));
                    return false;
                }

                // Start grabbing
                var startMethod = camType.GetMethod("StartGrabbing", Type.EmptyTypes)
                    ?? camType.GetMethod("StartStream", Type.EmptyTypes)
                    ?? camType.GetMethod("Start");
                if (startMethod != null) startMethod.Invoke(_camera, null);

                // Register stream callback
                RegisterStreamCallback(camType);

                _grabbing = true; _connected = true;
                _logService?.Info(LogCategory.CAMERA, "System", "华睿已连接: " + CameraInfo);
                return true;
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.CAMERA, "System", "华睿连接异常: " + ex.Message);
                return false;
            }
        }

        private object GetDeviceTypeEnum(Type imvscType)
        {
            try
            {
                foreach (var nt in _sdkAssembly.GetTypes())
                {
                    if (nt.IsEnum && (nt.Name == "DeviceType" || nt.Name.Contains("DeviceType")))
                    {
                        // 找 GigEVision 值 (通常是 1 或 0)
                        foreach (var name in Enum.GetNames(nt))
                        {
                            if (name.Contains("GigE") || name.Contains("GEV"))
                                return Enum.Parse(nt, name);
                        }
                        return Enum.GetValues(nt).GetValue(0);
                    }
                }
            }
            catch { }
            return null;
        }

        private void RegisterStreamCallback(Type camType)
        {
            try
            {
                MethodInfo handler = typeof(HuarvCameraProvider).GetMethod("OnStreamCallback",
                    BindingFlags.NonPublic | BindingFlags.Instance);

                // 尝试找到 SetStreamCallback 或者 RegisterStreamCallback 方法
                var cbSetter = camType.GetMethod("SetStreamCallback")
                    ?? camType.GetMethod("RegisterStreamCallback")
                    ?? camType.GetMethod("SetStreamCallBack");

                if (cbSetter != null)
                {
                    // 查看该方法的参数类型找到回调委托类型
                    var cbParam = cbSetter.GetParameters()[0];
                    Type cbDelegateType = cbParam.ParameterType;

                    if (cbDelegateType == typeof(Delegate) || cbDelegateType == typeof(MulticastDelegate))
                    {
                        // 尝试用 Action<IntPtr,IntPtr,IntPtr> 匹配
                        var del = Delegate.CreateDelegate(typeof(Action<IntPtr, IntPtr, IntPtr>), this, handler);
                        cbSetter.Invoke(_camera, new object[] { del });
                    }
                    else
                    {
                        var del = Delegate.CreateDelegate(cbDelegateType, this, handler);
                        cbSetter.Invoke(_camera, new object[] { del });
                    }
                }
                else
                {
                    // 尝试找到 AttachStream 模式
                    var attachMethod = camType.GetMethod("AttachStream")
                        ?? camType.GetMethod("CameraAttachStream");
                    if (attachMethod != null)
                    {
                        var args = attachMethod.GetParameters();
                        if (args.Length >= 1)
                        {
                            Type cbType = args[0].ParameterType;
                            if (cbType == typeof(Delegate) || cbType == typeof(MulticastDelegate))
                            {
                                var del = Delegate.CreateDelegate(typeof(Action<IntPtr, IntPtr, IntPtr>), this, handler);
                                attachMethod.Invoke(_camera, new object[] { del });
                            }
                            else
                            {
                                var del = Delegate.CreateDelegate(cbType, this, handler);
                                attachMethod.Invoke(_camera, new object[] { del });
                            }
                        }
                    }
                }
            }
            catch (Exception ex) { _logService?.Warn(LogCategory.CAMERA, "System", "华睿注册回调失败: " + ex.Message); }
        }

        private void OnStreamCallback(IntPtr pData, IntPtr pFrameInfo, IntPtr pUser)
        {
            try
            {
                if (pData == IntPtr.Zero) return;
                int width = 640, height = 480;
                if (pFrameInfo != IntPtr.Zero)
                {
                    try
                    {
                        Type fiType = pFrameInfo.GetType();
                        var wProp = fiType.GetProperty("nWidth") ?? fiType.GetProperty("width") ?? fiType.GetProperty("Width");
                        var hProp = fiType.GetProperty("nHeight") ?? fiType.GetProperty("height") ?? fiType.GetProperty("Height");
                        if (wProp != null) width = Convert.ToInt32(wProp.GetValue(pFrameInfo));
                        if (hProp != null) height = Convert.ToInt32(hProp.GetValue(pFrameInfo));
                    }
                    catch { }
                }
                if (width <= 0 || height <= 0) return;

                int dataSize = width * height;
                byte[] raw = new byte[dataSize];
                Marshal.Copy(pData, raw, 0, dataSize);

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
                    t.GetMethod("StopGrabbing", Type.EmptyTypes)?.Invoke(_camera, null);
                    t.GetMethod("Close", Type.EmptyTypes)?.Invoke(_camera, null);
                }
            }
            catch { }
            _camera = null;
            _logService?.Info(LogCategory.CAMERA, "System", "华睿已断开");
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
                Type t = _sdkAssembly.GetType("IMV.IMVSC") ?? _sdkAssembly.GetType("IMVSC");
                if (t == null) { list.Add("找不到 IMVSC"); return list; }
                var m = t.GetMethod("EnumDevice", BindingFlags.Public | BindingFlags.Static);
                if (m == null) { list.Add("找不到 EnumDevice"); return list; }
                uint dc = 0;
                var daObj = GetDeviceTypeEnum(t);
                var args1 = new object[] { daObj ?? (object)0, dc };
                m.Invoke(null, args1);
                dc = Convert.ToUInt32(args1[1]);
                if (dc == 0) { list.Add("未检测到设备"); return list; }

                Type diType = null;
                foreach (var nt in _sdkAssembly.GetTypes())
                    if (nt.Name.Contains("DeviceInfo")) { diType = nt; break; }
                if (diType == null) { list.Add("找不到 DeviceInfo 类型"); return list; }
                Array arr = Array.CreateInstance(diType, (int)dc);
                var args3 = new object[] { daObj ?? (object)0, dc, arr };
                int ret = Convert.ToInt32(m.Invoke(null, args3));
                if (ret == 0)
                {
                    for (int i = 0; i < dc; i++)
                    {
                        var dev = arr.GetValue(i);
                        var sn = dev.GetType().GetProperty("serialNumber")?.GetValue(dev)?.ToString() ?? "?";
                        var mn = dev.GetType().GetProperty("modelName")?.GetValue(dev)?.ToString() ?? "?";
                        list.Add(string.Format("[{0}] S/N:{1}", mn, sn));
                    }
                }
                if (list.Count == 0) list.Add("未检测到设备");
            }
            catch (Exception ex) { list.Add("错误: " + ex.Message); }
            return list;
        }

        public void SetExposure(double us)
        {
            try { if (_camera != null) _camera.GetType().GetMethod("SetExposureTime", new[] { typeof(double) })?.Invoke(_camera, new object[] { us }); } catch { }
        }

        public void SetGain(double gain)
        {
            try { if (_camera != null) _camera.GetType().GetMethod("SetGain", new[] { typeof(double) })?.Invoke(_camera, new object[] { gain }); } catch { }
        }

        public void Dispose() { Disconnect(); }
    }
}