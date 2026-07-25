using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// 标定服务：仿射矩阵计算、圆心拟合、RMSE 评估、calib.json 读写
    /// </summary>
    public class CalibrationService
    {
        #region ==== 最小二乘仿射变换 ====

        /// <summary>
        /// 9点最小二乘法拟合仿射矩阵
        /// 公式：X = a*x + b*y + c, Y = d*x + e*y + f
        /// </summary>
        /// <param name="imgPts">图像坐标列表（像素）</param>
        /// <param name="phyPts">物理坐标列表（mm）</param>
        /// <returns>(a, b, c, d, e, f) 6 个仿射参数，拟合失败返回 null</returns>
        public static (double a, double b, double c, double d, double e, double f)? FitAffineTransform(
            List<CalibPoint> imgPts, List<CalibPoint> phyPts)
        {
            if (imgPts == null || phyPts == null || imgPts.Count < 3 || imgPts.Count != phyPts.Count)
                return null;

            int n = imgPts.Count;

            // 构建法方程矩阵：对 X 分量求解 [Σx² Σxy Σx; Σxy Σy² Σy; Σx Σy N] * [a;b;c] = [ΣxX; ΣyX; ΣX]
            double sumX = 0, sumY = 0, sumX2 = 0, sumY2 = 0, sumXY = 0;
            double sumXPx = 0, sumYPx = 0, sumPx = 0;  // X分量：Σx·Px, Σy·Px, ΣPx
            double sumXPy = 0, sumYPy = 0, sumPy = 0;  // Y分量：Σx·Py, Σy·Py, ΣPy

            for (int i = 0; i < n; i++)
            {
                double x = imgPts[i].X, y = imgPts[i].Y;
                double px = phyPts[i].X, py = phyPts[i].Y;

                sumX += x; sumY += y;
                sumX2 += x * x; sumY2 += y * y; sumXY += x * y;
                sumXPx += x * px; sumYPx += y * px; sumPx += px;
                sumXPy += x * py; sumYPy += y * py; sumPy += py;
            }

            // 解 X 分量方程组
            double[] ax = Solve3x3(sumX2, sumXY, sumX, sumXPx,
                                    sumXY, sumY2, sumY, sumYPx,
                                    sumX, sumY, n, sumPx);
            if (ax == null) return null;
            double a = ax[0], b = ax[1], c = ax[2];

            // 解 Y 分量方程组（系数矩阵相同，只换右端向量）
            double[] ay = Solve3x3(sumX2, sumXY, sumX, sumXPy,
                                    sumXY, sumY2, sumY, sumYPy,
                                    sumX, sumY, n, sumPy);
            if (ay == null) return null;
            double d = ay[0], e = ay[1], f = ay[2];

            return (a, b, c, d, e, f);
        }

        /// <summary>高斯消元求解 3×3 线性方程组，返回解 [x0, x1, x2] 或 null</summary>
        private static double[] Solve3x3(
            double a11, double a12, double a13, double b1,
            double a21, double a22, double a23, double b2,
            double a31, double a32, double a33, double b3)
        {
            // 复制矩阵防止修改原值
            double[,] A = { { a11, a12, a13 }, { a21, a22, a23 }, { a31, a32, a33 } };
            double[] B = { b1, b2, b3 };

            int n = 3;
            for (int k = 0; k < n; k++)
            {
                // 查找主元（最大绝对值）
                int maxRow = k;
                double maxVal = Math.Abs(A[k, k]);
                for (int i = k + 1; i < n; i++)
                {
                    if (Math.Abs(A[i, k]) > maxVal)
                    {
                        maxVal = Math.Abs(A[i, k]);
                        maxRow = i;
                    }
                }

                if (maxVal < 1e-15) return null; // 奇异矩阵

                // 交换行
                if (maxRow != k)
                {
                    for (int j = k; j < n; j++) { double t = A[k, j]; A[k, j] = A[maxRow, j]; A[maxRow, j] = t; }
                    double tb = B[k]; B[k] = B[maxRow]; B[maxRow] = tb;
                }

                // 消元
                for (int i = k + 1; i < n; i++)
                {
                    double factor = A[i, k] / A[k, k];
                    A[i, k] = 0;
                    for (int j = k + 1; j < n; j++) A[i, j] -= factor * A[k, j];
                    B[i] -= factor * B[k];
                }
            }

            // 回代
            double[] x = new double[n];
            for (int i = n - 1; i >= 0; i--)
            {
                double sum = B[i];
                for (int j = i + 1; j < n; j++) sum -= A[i, j] * x[j];
                x[i] = sum / A[i, i];
            }

            return x;
        }

        /// <summary>应用仿射变换</summary>
        public static CalibPoint TransformPoint(
            double a, double b, double c, double d, double e, double f, double x, double y)
        {
            return new CalibPoint(a * x + b * y + c, d * x + e * y + f);
        }

        /// <summary>
        /// 计算仿射变换误差（每个点的残差），返回最大残差的 X/Y 分量（mm）
        /// </summary>
        public static (double maxDiffX, double maxDiffY) GetAffineMaxError(
            double a, double b, double c, double d, double e, double f,
            List<CalibPoint> imgPts, List<CalibPoint> phyPts)
        {
            double maxDiffX = 0, maxDiffY = 0;
            for (int i = 0; i < imgPts.Count; i++)
            {
                var pred = TransformPoint(a, b, c, d, e, f, imgPts[i].X, imgPts[i].Y);
                double dx = Math.Abs(pred.X - phyPts[i].X);
                double dy = Math.Abs(pred.Y - phyPts[i].Y);
                if (dx > maxDiffX) maxDiffX = dx;
                if (dy > maxDiffY) maxDiffY = dy;
            }
            return (maxDiffX, maxDiffY);
        }

        /// <summary>将 6 参数仿射转换为 (Dx, Dy, Angle, Scale) 格式</summary>
        public static CalibMatrix ToMatrix(double a, double b, double c, double d, double e, double f)
        {
            // X = a*x + b*y + c, Y = d*x + e*y + f
            // 对于纯旋转+缩放+平移：a = Scale*cos(θ), b = -Scale*sin(θ)
            //                        d = Scale*sin(θ), e = Scale*cos(θ)
            double scale = Math.Sqrt(a * a + d * d); // 用 a,d 估算缩放
            double angleRad = Math.Atan2(d, a);
            double angleDeg = angleRad * 180.0 / Math.PI;

            return new CalibMatrix
            {
                Dx = c,
                Dy = f,
                Angle = Math.Round(angleDeg, 6),
                Scale = Math.Round(scale, 6)
            };
        }

        #endregion

        #region ==== 最小二乘圆拟合 ====

        /// <summary>
        /// 最小二乘圆拟合（Kasa 方法）
        /// 输入圆弧上的点，返回圆心和半径
        /// </summary>
        /// <returns>(centerX, centerY, radius)，失败返回 null</returns>
        public static (double cx, double cy, double radius)? FitCircle(List<CalibPoint> pts)
        {
            if (pts == null || pts.Count < 3) return null;

            int n = pts.Count;
            double sumX = 0, sumY = 0, sumX2 = 0, sumY2 = 0, sumXY = 0;
            double sumX3 = 0, sumY3 = 0, sumXY2 = 0, sumX2Y = 0;

            for (int i = 0; i < n; i++)
            {
                double x = pts[i].X, y = pts[i].Y;
                double x2 = x * x, y2 = y * y;

                sumX += x; sumY += y;
                sumX2 += x2; sumY2 += y2; sumXY += x * y;
                sumX3 += x * x2; sumY3 += y * y2;
                sumXY2 += x * y2; sumX2Y += x2 * y;
            }

            // Kasa 方法：解 2×2 线性系统
            double A11 = 2 * (sumX2 - sumX * sumX / n);
            double A12 = 2 * (sumXY - sumX * sumY / n);
            double A22 = 2 * (sumY2 - sumY * sumY / n);
            double B1 = (sumX3 + sumXY2) - (sumX2 + sumY2) * sumX / n;
            double B2 = (sumY3 + sumX2Y) - (sumX2 + sumY2) * sumY / n;

            double det = A11 * A22 - A12 * A12;
            if (Math.Abs(det) < 1e-15) return null;

            double cx = (B1 * A22 - B2 * A12) / det;
            double cy = (A11 * B2 - B1 * A12) / det;
            double radius = Math.Sqrt(
                (sumX2 + sumY2 - 2 * cx * sumX - 2 * cy * sumY) / n + cx * cx + cy * cy);

            return (cx, cy, radius);
        }

        #endregion

        #region ==== 完整标定计算 ====

        /// <summary>
        /// 执行完整的 9+5 点标定计算
        /// </summary>
        public static CalibMatrix ComputeCalibration(
            List<CalibPointXYR> moveXYRList,
            List<CalibPoint> moveCCDList,
            List<CalibPointXYR> rotateXYRList,
            List<CalibPoint> rotateCCDList,
            out CalibPointXYR matTool,
            out double rmseX,
            out double rmseY)
        {
            matTool = new CalibPointXYR();
            rmseX = rmseY = 0;

            // 输入验证
            if (moveXYRList == null || moveCCDList == null || rotateXYRList == null || rotateCCDList == null)
                return null;
            if (moveCCDList.Count < 3 || moveCCDList.Count != moveXYRList.Count)
                return null;
            if (rotateCCDList.Count < 3 || rotateCCDList.Count != rotateXYRList.Count)
                return null;

            // Step 1: 9点仿射矩阵拟合
            var movePhyPts = moveXYRList.Select(p => new CalibPoint(p.X, p.Y)).ToList();
            var fit = FitAffineTransform(moveCCDList, movePhyPts);
            if (fit == null) return null;

            var (a, b, cx, d, e, cy) = fit.Value;

            // Step 2: 5点旋转圆心拟合
            var circle = FitCircle(rotateCCDList);
            if (circle == null) return null;

            var (imgCenterX, imgCenterY, _) = circle.Value;

            // Step 3: 将图像圆心映射到物理坐标
            var phyCenter = TransformPoint(a, b, cx, d, e, cy, imgCenterX, imgCenterY);

            // Step 4: 计算工具偏移（圆心相对于旋转中心点 rotateXYRList[2] 的偏移）
            var root = rotateXYRList[2]; // 中间旋转点
            matTool.X = phyCenter.X - root.X;
            matTool.Y = phyCenter.Y - root.Y;
            matTool.R = 0;

            // Step 5: 修正矩阵，加入工具偏移
            double cAdj = cx + (phyCenter.X - root.X);
            double fAdj = cy + (phyCenter.Y - root.Y);
            var matrix = ToMatrix(a, b, cAdj, d, e, fAdj);

            // Step 6: 计算误差（将工具偏移应用到物理坐标后与预测值比较）
            double maxDX = 0, maxDY = 0;
            double toolX = phyCenter.X - root.X;
            double toolY = phyCenter.Y - root.Y;
            for (int i = 0; i < moveCCDList.Count; i++)
            {
                var pred = TransformPoint(a, b, cAdj, d, e, fAdj, moveCCDList[i].X, moveCCDList[i].Y);
                // 物理坐标 + 工具偏移 = 工具在机器人坐标系下的位置
                double phyWithToolX = movePhyPts[i].X + toolX;
                double phyWithToolY = movePhyPts[i].Y + toolY;
                double dx = Math.Abs(pred.X - phyWithToolX);
                double dy = Math.Abs(pred.Y - phyWithToolY);
                if (dx > maxDX) maxDX = dx;
                if (dy > maxDY) maxDY = dy;
            }
            for (int i = 0; i < rotateCCDList.Count; i++)
            {
                var pred = TransformPoint(a, b, cAdj, d, e, fAdj, rotateCCDList[i].X, rotateCCDList[i].Y);
                // 旋转点的物理坐标也需要应用工具偏移
                double phyWithToolX = rotateXYRList[i].X + toolX;
                double phyWithToolY = rotateXYRList[i].Y + toolY;
                double dx = Math.Abs(pred.X - phyWithToolX);
                double dy = Math.Abs(pred.Y - phyWithToolY);
                if (dx > maxDX) maxDX = dx;
                if (dy > maxDY) maxDY = dy;
            }
            rmseX = maxDX;
            rmseY = maxDY;

            return matrix;
        }

        #endregion

        #region ==== calib.json 读写 ====

        /// <summary>读取 calib.json</summary>
        public static CalibData LoadCalibData(string filePath)
        {
            if (!File.Exists(filePath)) return null;
            try
            {
                string json = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
                return JsonConvert.DeserializeObject<CalibData>(json);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>保存 calib.json</summary>
        public static void SaveCalibData(string filePath, CalibData data)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string json = JsonConvert.SerializeObject(data, Formatting.Indented);
            File.WriteAllText(filePath, json, System.Text.Encoding.UTF8);
        }

        #endregion
    }
}
