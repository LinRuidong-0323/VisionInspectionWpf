using System;
using System.Collections.Generic;

namespace VisionInspection.Models
{
    /// <summary>
    /// 工位配置：每个工位独立选择检测模式和图像源
    /// </summary>
    public class StationConfig
    {
        /// <summary>工位索引（从 0 开始）</summary>
        public int Index { get; set; }

        /// <summary>工位自定义名称</summary>
        public string Name { get; set; } = "工位1";

        /// <summary>检测模式：VisionPro 或 YOLO</summary>
        public DetectionMode DetectionMode { get; set; } = DetectionMode.VisionPro;

        /// <summary>图像源："shared"=共用主图，非空路径=独立图片文件或文件夹</summary>
        public string ImageSource { get; set; } = "shared";

        /// <summary>通讯地址列表（供 PLC/上位机消费，每工位可配置多个地址）</summary>
        public List<string> Addresses { get; set; } = new List<string>();

        /// <summary>文件夹模式下当前图片索引（持久化，重新导入时重置为 0）</summary>
        public int FolderImageIndex { get; set; } = 0;

        // ============ YOLO 参数（持久化到配置文件）============

        /// <summary>是否启用良品判定模式（仅判断 liangpin，忽略缺陷）</summary>
        public bool UseLiangpinMode { get; set; } = false;

        /// <summary>良品判定阈值 [0,1]</summary>
        public double LiangpinThreshold { get; set; } = 0.85;

        /// <summary>每类缺陷判定阈值</summary>
        public Dictionary<string, double> ClassThresholds { get; set; } = new Dictionary<string, double>();

        /// <summary>每类缺陷数量上限</summary>
        public Dictionary<string, int> ClassMaxCounts { get; set; } = new Dictionary<string, int>();
    }
}
