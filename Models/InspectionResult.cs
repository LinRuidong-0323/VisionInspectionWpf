using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace VisionInspection.Models
{
    /// <summary>
    /// 单次检测结果（含 YOLO + VisionPro 综合判定）
    /// </summary>
    public class InspectionResult
    {
        /// <summary>记录ID</summary>
        public long Id { get; set; }

        /// <summary>检测时间</summary>
        public DateTime Timestamp { get; set; }

        /// <summary>当前产品/配方名称</summary>
        public string RecipeName { get; set; }

        /// <summary>当前作业名称</summary>
        public string JobName { get; set; }

        /// <summary>工位索引（多工位模式下标识来源工位）</summary>
        public int StationIndex { get; set; }

        /// <summary>工位名称（多工位模式下记录工位描述）</summary>
        public string StationName { get; set; } = "";

        /// <summary>综合判定结果（YOLO + VisionPro）</summary>
        public InspectionVerdict Verdict { get; set; }

        /// <summary>总节拍时间（毫秒）</summary>
        public double CycleTimeMs { get; set; }

        /// <summary>图像保存路径（如有）</summary>
        public string ImagePath { get; set; }

        /// <summary>变量键值对（工具输出的变量）</summary>
        public Dictionary<string, object> Variables { get; set; }

        /// <summary>工具报错信息列表</summary>
        public List<string> ErrorMessages { get; set; }

        // ============ YOLO 检测结果（必需字段）============

        /// <summary>YOLO 单独判定结果（OK=全部良品或无检测, NG=有缺陷检出）</summary>
        public InspectionVerdict YoloVerdict { get; set; } = InspectionVerdict.Unknown;

        /// <summary>YOLO 推理耗时（毫秒）</summary>
        public double YoloCycleTimeMs { get; set; }

        /// <summary>YOLO 检测到的目标总数</summary>
        public int YoloDetectionCount { get; set; }

        /// <summary>检测到的缺陷类型列表（去重，排除 NonDefectClassNames 中的良品类别）</summary>
        public List<string> YoloDefectTypes { get; set; } = new List<string>();

        /// <summary>完整 YOLO 检测结果快照（JSON 序列化存储，历史追溯）</summary>
        [JsonIgnore]
        public List<YoloDetection> YoloDetections { get; set; } = new List<YoloDetection>();

        // ============ YOLO 辅助信息（排查追溯字段）============

        /// <summary>YOLO 模型版本号，如 "best_v1.0"</summary>
        public string YoloModelVersion { get; set; } = "";

        /// <summary>推理时实际使用的置信度阈值</summary>
        public double YoloConfThreshold { get; set; }

        /// <summary>YOLO 标注结果图保存路径（带检测框的图片，便于人工复核）</summary>
        public string YoloResultImagePath { get; set; } = "";

        public InspectionResult()
        {
            Timestamp = DateTime.Now;
            RecipeName = "Default";
            JobName = "";
            Verdict = InspectionVerdict.Unknown;
            Variables = new Dictionary<string, object>();
            YoloDefectTypes = new List<string>();
            YoloDetections = new List<YoloDetection>();
        }

        /// <summary>
        /// 获取判定结果的中文显示
        /// </summary>
        public string VerdictDisplay
        {
            get
            {
                switch (Verdict)
                {
                    case InspectionVerdict.OK: return "OK";
                    case InspectionVerdict.NG: return "NG";
                    default: return "--";
                }
            }
        }

        /// <summary>
        /// 获取 YOLO 判定结果的中文显示
        /// </summary>
        public string YoloVerdictDisplay
        {
            get
            {
                switch (YoloVerdict)
                {
                    case InspectionVerdict.OK: return "OK";
                    case InspectionVerdict.NG: return "NG";
                    default: return "--";
                }
            }
        }
    }

    /// <summary>
    /// YOLO 单次检测目标
    /// </summary>
    public class YoloDetection
    {
        /// <summary>类别 ID</summary>
        public int ClassId { get; set; }
        /// <summary>类别名称，如 "qipao", "shaojiao"</summary>
        public string ClassName { get; set; }
        /// <summary>置信度 [0,1]</summary>
        public double Confidence { get; set; }
        /// <summary>边界框左上角 X</summary>
        public double X { get; set; }
        /// <summary>边界框左上角 Y</summary>
        public double Y { get; set; }
        /// <summary>边界框宽度</summary>
        public double Width { get; set; }
        /// <summary>边界框高度</summary>
        public double Height { get; set; }
    }
}