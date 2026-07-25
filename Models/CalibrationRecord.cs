using System;

namespace VisionInspection.Models
{
    /// <summary>
    /// 标定历史记录 — SQLite 实体
    /// 对应 HANDOFF §8.4 的 CalibrationRecords 表
    /// </summary>
    public class CalibrationRecord
    {
        public long Id { get; set; }

        /// <summary>标定时间 (yyyy-MM-dd HH:mm:ss)</summary>
        public string Time { get; set; } = "";

        /// <summary>工位名称</summary>
        public string StationName { get; set; } = "";

        /// <summary>配方名称</summary>
        public string RecipeName { get; set; } = "";

        /// <summary>标定类型："NinePoint" / "Rotate"</summary>
        public string CalibType { get; set; } = "NinePoint";

        /// <summary>矩阵 Dx (mm)</summary>
        public double MatrixDx { get; set; }

        /// <summary>矩阵 Dy (mm)</summary>
        public double MatrixDy { get; set; }

        /// <summary>矩阵旋转角度 (°)</summary>
        public double MatrixAngle { get; set; }

        /// <summary>X 方向最大误差 (μm)</summary>
        public double RmseX { get; set; }

        /// <summary>Y 方向最大误差 (μm)</summary>
        public double RmseY { get; set; }

        /// <summary>操作人</summary>
        public string Operator { get; set; } = "";
    }
}
