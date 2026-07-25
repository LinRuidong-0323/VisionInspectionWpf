using System;

namespace VisionInspection.Models
{
    /// <summary>
    /// 相机 SDK 类型
    /// </summary>
    public enum CameraSdkType
    {
        /// <summary>Cognex CogAcqFifoTool (GigE Vision / 默认)</summary>
        CogAcqFifoTool,
        /// <summary>海康机器人 MVS SDK</summary>
        HikvisionMvs,
        /// <summary>华睿 MV Viewer SDK</summary>
        Huarvision
    }

    public class CameraConfig
    {
        /// <summary>相机 SDK 类型</summary>
        public CameraSdkType SdkType { get; set; } = CameraSdkType.CogAcqFifoTool;

        /// <summary>是否启用第三方相机 SDK（海康/华睿），关闭时隐藏选项仅显示 Cognex</summary>
        public bool NativeSdkEnabled { get; set; } = false;

        public string FrameGrabberName { get; set; } = "GigE";
        public string CameraSerialNumber { get; set; } = "";
        public double ExposureUs { get; set; } = 5000;
        public double Gain { get; set; } = 1.0;
        public string PixelFormat { get; set; } = "Mono8";
        /// <summary>采集模式：Continuous=连续采集, Trigger=触发采集（单帧）</summary>
        public string CaptureMode { get; set; } = "Continuous";
        public int ImageWidth { get; set; } = 0;
        public int ImageHeight { get; set; } = 0;
    }
}