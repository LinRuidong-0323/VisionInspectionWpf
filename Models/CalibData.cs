using System;
using System.Collections.Generic;

namespace VisionInspection.Models
{
    /// <summary>
    /// 标定数据 — calib.json 序列化实体
    /// 存储 9 点平移 + 5 点旋转的原始数据和拟合结果
    /// </summary>
    public class CalibData
    {
        /// <summary>9 个平移点的图像坐标（像素）</summary>
        public List<CalibPoint> MoveCCDList { get; set; } = new List<CalibPoint>();

        /// <summary>9 个平移点的物理坐标（mm）</summary>
        public List<CalibPointXYR> MoveXYRList { get; set; } = new List<CalibPointXYR>();

        /// <summary>5 个旋转点的图像坐标（像素）</summary>
        public List<CalibPoint> RotateCCDList { get; set; } = new List<CalibPoint>();

        /// <summary>5 个旋转点的物理坐标（mm）</summary>
        public List<CalibPointXYR> RotateXYRList { get; set; } = new List<CalibPointXYR>();

        /// <summary>仿射矩阵：Dx(mm), Dy(mm), Angle(°), Scale</summary>
        public CalibMatrix MatCamera { get; set; } = new CalibMatrix();

        /// <summary>工具偏移：X(mm), Y(mm), R(°)</summary>
        public CalibPointXYR MatTool { get; set; } = new CalibPointXYR();

        /// <summary>X 方向最大误差 (mm)，显示时 ×1000 转为 μm</summary>
        public double RMSE_X { get; set; }

        /// <summary>Y 方向最大误差 (mm)，显示时 ×1000 转为 μm</summary>
        public double RMSE_Y { get; set; }

        /// <summary>标定时间</summary>
        public string CalibratedAt { get; set; } = "";
    }

    /// <summary>2D 图像坐标 (X, Y)</summary>
    public class CalibPoint
    {
        public double X { get; set; }
        public double Y { get; set; }

        public CalibPoint() { }
        public CalibPoint(double x, double y) { X = x; Y = y; }
    }

    /// <summary>物理坐标 (X, Y, R)</summary>
    public class CalibPointXYR
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double R { get; set; }

        public CalibPointXYR() { }
        public CalibPointXYR(double x, double y, double r) { X = x; Y = y; R = r; }
    }

    /// <summary>仿射矩阵参数</summary>
    public class CalibMatrix
    {
        /// <summary>平移 X (mm)</summary>
        public double Dx { get; set; }

        /// <summary>平移 Y (mm)</summary>
        public double Dy { get; set; }

        /// <summary>旋转角度 (°)</summary>
        public double Angle { get; set; }

        /// <summary>缩放比例</summary>
        public double Scale { get; set; }
    }
}
