using System;
using System.Collections.Generic;

namespace VisionInspection.Models
{
    /// <summary>
    /// 应用程序设置
    /// </summary>
    public class AppSettings
    {
        /// <summary>当前运行模式</summary>
        public RunMode RunMode { get; set; } = RunMode.Offline;

        /// <summary>当前检测模式（新增工位的默认模式，VisionPro / YOLO / Hybrid）</summary>
        public DetectionMode DetectionMode { get; set; } = DetectionMode.Yolo;

        /// <summary>当前配方名称</summary>
        public string CurrentRecipe { get; set; } = "Default";

        /// <summary>是否启用在线模式检测效果图保存</summary>
        public bool ImageSaveEnabled { get; set; } = false;

        /// <summary>是否启用离线模式检测效果图存储（默认关闭）</summary>
        public bool OfflineResultImageEnabled { get; set; } = false;

        /// <summary>检测效果图保存条件：All / OK / NG</summary>
        public string ImageSaveCondition { get; set; } = "All";

        /// <summary>检测效果图保存格式：bmp / png / jpg</summary>
        public string ResultImageFormat { get; set; } = "png";

        /// <summary>检测效果图保留天数（0=不自动清理）</summary>
        public int ImageRetentionDays { get; set; } = 30;

        /// <summary>上次效果图清理日期（yyyy-MM-dd）</summary>
        public string LastImageCleanupDate { get; set; } = "";

        /// <summary>是否启用相机原图存储</summary>
        public bool RawImageEnabled { get; set; } = true;

        /// <summary>原图保存格式：bmp / png / jpg</summary>
        public string RawImageFormat { get; set; } = "bmp";

        /// <summary>原图保留天数（0=不自动清理）</summary>
        public int RawImageRetentionDays { get; set; } = 30;

        /// <summary>上次原图清理日期（yyyy-MM-dd）</summary>
        public string LastRawImageCleanupDate { get; set; } = "";

        /// <summary>是否启用数据记录</summary>
        public bool DataLogEnabled { get; set; } = true;

        /// <summary>日志保留天数</summary>
        public int LogRetentionDays { get; set; } = 30;

        /// <summary>上次日志清理日期（yyyy-MM-dd）</summary>
        public string LastLogCleanupDate { get; set; } = "";

        /// <summary>单个日志文件最大大小（MB）</summary>
        public int LogMaxFileSizeMB { get; set; } = 50;

        /// <summary>自动锁定超时（秒），0表示不超时</summary>
        public int AutoLockTimeoutSec { get; set; } = 300;

        /// <summary>仿真模式连续运行间隔（毫秒）</summary>
        public int SimulationIntervalMs { get; set; } = 500;

        /// <summary>统计计数器自动清零时间（HH:mm），空字符串表示不定时</summary>
        public string AutoResetCounterTime { get; set; } = "";

        /// <summary>相机自动重连间隔（秒）</summary>
        public int CameraReconnectIntervalSec { get; set; } = 5;

        /// <summary>相机自动重连最大次数</summary>
        public int CameraReconnectMaxRetries { get; set; } = 3;

        /// <summary>Modbus 通讯配置</summary>
        public ModbusConfig Modbus { get; set; } = new ModbusConfig();

        /// <summary>相机配置</summary>
        public CameraConfig CameraConfig { get; set; } = new CameraConfig();

        /// <summary>FTP 上传配置</summary>
        public FtpConfig FtpConfig { get; set; } = new FtpConfig();

        /// <summary>光源控制器配置</summary>
        public LightConfig LightConfig { get; set; } = new LightConfig();

        /// <summary>工位配置列表（多工位支持）</summary>
        public System.Collections.Generic.List<StationConfig> Stations { get; set; }
            = new System.Collections.Generic.List<StationConfig>();

        /// <summary>工位网格列数（0=自动按工位数排列）</summary>
        public int StationLayoutColumns { get; set; } = 0;

        /// <summary>上次计数器清零日期（yyyy-MM-dd），防止同日重复清零</summary>
        public string LastCounterResetDate { get; set; } = "";
    }
}
