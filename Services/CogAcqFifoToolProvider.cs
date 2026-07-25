using System;
using System.Collections.Generic;
using System.Linq;
using Cognex.VisionPro;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// Cognex CogAcqFifoTool (GigE Vision / USB3 Vision) 相机 Provider
    /// 通过序列号精准匹配相机，避免多相机无静态IP时枚举错乱
    /// </summary>
    public class CogAcqFifoToolProvider : ICameraProvider
    {
        private readonly ILogService _logService;
        private CogAcqFifoTool _acqFifo;
        private CameraConfig _config;
        private bool _connected;

        public string CameraInfo { get; private set; } = "";
        public bool IsConnected { get { return _connected && _acqFifo != null; } }

        public CogAcqFifoToolProvider(ILogService logService)
        {
            _logService = logService;
        }

        public bool Connect(CameraConfig config)
        {
            _config = config ?? new CameraConfig();
            try
            {
                _acqFifo = new CogAcqFifoTool();

                // 如果有序列号，尝试匹配到指定相机
                if (!string.IsNullOrEmpty(_config.CameraSerialNumber))
                {
                    string targetSn = _config.CameraSerialNumber.Trim();
                    bool matched = TrySelectCameraBySerial(targetSn);
                    if (!matched)
                    {
                        _logService?.Warn(LogCategory.CAMERA, "System",
                            string.Format("未找到序列号为 '{0}' 的相机，将使用默认相机", targetSn));
                    }
                }

                _connected = true;
                _logService?.Info(LogCategory.CAMERA, "System", "CogAcqFifoTool 已就绪: " + CameraInfo);
                return true;
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.CAMERA, "System", "CogAcqFifoTool 失败: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 通过序列号或用户自定义名称匹配并选择相机
        /// </summary>
        private bool TrySelectCameraBySerial(string serialOrName)
        {
            try
            {
                var cameras = EnumerateAllCameras();
                if (cameras.Count == 0)
                {
                    CameraInfo = "Cognex GigE — 未检测到相机";
                    return false;
                }

                // 优先匹配用户自定义名称，再匹配序列号
                var match = cameras.FirstOrDefault(c =>
                    (!string.IsNullOrEmpty(c.UserDefinedName) && c.UserDefinedName.Equals(serialOrName, StringComparison.OrdinalIgnoreCase)) ||
                    c.SerialNumber.Equals(serialOrName, StringComparison.OrdinalIgnoreCase) ||
                    c.UserName.Equals(serialOrName, StringComparison.OrdinalIgnoreCase));

                if (match == null)
                {
                    var first = cameras[0];
                    CameraInfo = string.Format("Cognex | {0} | S/N:{1} (首个可用)", first.ModelName, first.SerialNumber);
                    _logService?.Warn(LogCategory.CAMERA, "System",
                        string.Format("未匹配到 '{0}'，使用首个相机: {1} (S/N:{2})",
                        serialOrName, first.ModelName, first.SerialNumber));
                    return false;
                }

                // 显示名称优先
                string displayName = !string.IsNullOrEmpty(match.UserDefinedName)
                    ? match.UserDefinedName : match.ModelName;
                CameraInfo = string.Format("Cognex | {0} | S/N:{1}", displayName, match.SerialNumber);

                try
                {
                    var ownerProp = _acqFifo.GetType().GetProperty("Owner");
                    if (ownerProp != null)
                        ownerProp.SetValue(_acqFifo, match.DeviceName);
                }
                catch { }

                _logService?.Info(LogCategory.CAMERA, "System",
                    string.Format("已匹配相机: {0} (S/N:{1})", displayName, match.SerialNumber));
                return true;
            }
            catch (Exception ex)
            {
                _logService?.Warn(LogCategory.CAMERA, "System", "匹配相机异常: " + ex.Message);
                CameraInfo = "Cognex GigE Vision";
                return false;
            }
        }

        public void Disconnect()
        {
            _connected = false;
            try { _acqFifo?.Dispose(); } catch { }
            _acqFifo = null;
        }

        public ICogImage GrabImage()
        {
            if (!IsConnected || _acqFifo == null) return null;
            try
            {
                _acqFifo.Run();
                return _acqFifo.OutputImage;
            }
            catch { return null; }
        }

        public List<string> EnumerateDevices()
        {
            var list = new List<string>();
            try
            {
                var cameras = EnumerateAllCameras();
                foreach (var cam in cameras)
                {
                    string display = !string.IsNullOrEmpty(cam.UserDefinedName)
                        ? string.Format("[{0}] {1}  S/N:{2}", cam.UserDefinedName, cam.ModelName, cam.SerialNumber)
                        : string.Format("[{0}] S/N:{1}", cam.ModelName, cam.SerialNumber);
                    list.Add(display);
                }
                if (list.Count == 0)
                    list.Add("(未检测到相机 — 请确认相机已上电并连接)");
            }
            catch (Exception ex)
            {
                list.Add("枚举失败: " + ex.Message);
            }
            return list;
        }

        /// <summary>
        /// 扫描所有可用的 GigE / USB3 Vision 相机，返回设备名称+型号+序列号
        /// </summary>
        private List<CameraDeviceInfo> EnumerateAllCameras()
        {
            var cameras = new List<CameraDeviceInfo>();
            try
            {
                // 尝试通过 VisionPro 内部接口枚举
                // VisionPro 9.0 的 CogFrameGrabber 可用于扫描
                var fgType = Type.GetType("Cognex.VisionPro.FGigE.CogFrameGrabberGigE, Cognex.VisionPro.FGigE");
                if (fgType != null)
                {
                    var enumMethod = fgType.GetMethod("Enum", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                    if (enumMethod != null)
                    {
                        var list = enumMethod.Invoke(null, null) as System.Collections.IEnumerable;
                        if (list != null)
                        {
                            foreach (var item in list)
                            {
                                var snProp = item.GetType().GetProperty("SerialNumber");
                                var nameProp = item.GetType().GetProperty("Name");
                                var modelProp = item.GetType().GetProperty("Model");
                                // 尝试读取用户自定义名称 (GigE Vision DeviceUserID)
                                string userId = "";
                                try
                                {
                                    var uidProp = item.GetType().GetProperty("UserDefinedName")
                                        ?? item.GetType().GetProperty("DeviceUserID")
                                        ?? item.GetType().GetProperty("DeviceUserName")
                                        ?? item.GetType().GetProperty("UserID");
                                    if (uidProp != null)
                                        userId = uidProp.GetValue(item)?.ToString() ?? "";
                                }
                                catch { }

                                cameras.Add(new CameraDeviceInfo
                                {
                                    SerialNumber = snProp?.GetValue(item)?.ToString() ?? "?",
                                    DeviceName = nameProp?.GetValue(item)?.ToString() ?? "?",
                                    ModelName = modelProp?.GetValue(item)?.ToString() ?? "GigE",
                                    UserName = nameProp?.GetValue(item)?.ToString() ?? "?",
                                    UserDefinedName = userId
                                });
                            }
                        }
                    }
                }

                // 回退：反射访问 CogFrameGrabber
                if (cameras.Count == 0)
                {
                    try
                    {
                        var fgType2 = Type.GetType("Cognex.VisionPro.CogFrameGrabber, Cognex.VisionPro");
                        var getMethod = fgType2?.GetMethod("GetAvailableFrameGrabbers",
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                        var grabbers = getMethod?.Invoke(null, null) as Array;
                        if (grabbers != null)
                        {
                            foreach (var fg in grabbers)
                            {
                                var snP = fg.GetType().GetProperty("SerialNumber");
                                var nameP = fg.GetType().GetProperty("Name");
                                var frP = fg.GetType().GetProperty("FriendlyName");
                                string userId = "";
                                try
                                {
                                    var uidP = fg.GetType().GetProperty("UserDefinedName")
                                        ?? fg.GetType().GetProperty("DeviceUserID")
                                        ?? fg.GetType().GetProperty("DeviceUserName")
                                        ?? fg.GetType().GetProperty("UserID");
                                    if (uidP != null) userId = uidP.GetValue(fg)?.ToString() ?? "";
                                }
                                catch { }
                                cameras.Add(new CameraDeviceInfo
                                {
                                    SerialNumber = (snP?.GetValue(fg)?.ToString()) ?? "?",
                                    DeviceName = (nameP?.GetValue(fg)?.ToString()) ?? (frP?.GetValue(fg)?.ToString()) ?? "?",
                                    ModelName = (frP?.GetValue(fg)?.ToString()) ?? "GigE",
                                    UserName = (nameP?.GetValue(fg)?.ToString()) ?? "?",
                                    UserDefinedName = userId
                                });
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            return cameras;
        }

        public void SetExposure(double us)
        {
            _logService?.Debug(LogCategory.CAMERA, "System",
                string.Format("Cognex 曝光: {0} us (请在 VisionPro 中配置)", us));
        }

        public void SetGain(double gain)
        {
            _logService?.Debug(LogCategory.CAMERA, "System",
                string.Format("Cognex 增益: {0} (请在 VisionPro 中配置)", gain));
        }

        public void Dispose() { Disconnect(); }
    }

    /// <summary>
    /// 相机设备信息（序列号 + 名称绑定，避免多相机无静态IP枚举错乱）
    /// </summary>
    internal class CameraDeviceInfo
    {
        public string SerialNumber { get; set; } = "?";
        public string DeviceName { get; set; } = "?";      // 设备内部标识
        public string ModelName { get; set; } = "GigE";     // 型号
        public string UserName { get; set; } = "?";         // VisionPro 内部名称
        public string UserDefinedName { get; set; } = "";   // 用户在 SDK 中自定义的名称（优先显示）
    }
}
