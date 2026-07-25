using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// YOLO ONNX 推理服务
    /// 使用 ONNX Runtime DirectML（AMD GPU 加速）
    /// YOLO 用于外观缺陷检测，VisionPro 用于定位/读码/量测
    /// </summary>
    public class YoloService : IDisposable
    {
        private readonly ILogService _logService;
        private InferenceSession _session;
        private string _modelPath;
        private int _imageSize = 640;
        private float _confThreshold = 0.25f;
        private float _iouThreshold = 0.45f;
        private string[] _classNames;
        private int _classCount;
        private bool _isLoaded;

        // Letterbox 参数（PreprocessImage 计算，PostprocessOutput 用于坐标还原）
        private float _lastScale;
        private int _lastPadX;
        private int _lastPadY;

        public bool IsLoaded => _isLoaded;
        public string[] ClassNames => _classNames;
        public int ClassCount => _classCount;

        /// <summary>模型版本号（从 ONNX metadata 或文件名推断）</summary>
        public string ModelVersion { get; private set; } = "";

        /// <summary>当前使用的置信度阈值</summary>
        public double ConfThreshold => _confThreshold;

        /// <summary>模型输入尺寸（像素）</summary>
        public int ImageSize => _imageSize;

        /// <summary>非缺陷类别名称集合（这些类别的检出不影响 NG 判定）</summary>
        public HashSet<string> NonDefectClassNames { get; private set; }
            = new HashSet<string> { "liangpin" };

        // ============ 参数窗口可配置项 ============

        /// <summary>是否启用良品判定模式（仅判断 liangpin，忽略缺陷）</summary>
        public bool UseLiangpinMode { get; set; }

        /// <summary>良品判定阈值 [0,1]</summary>
        public double LiangpinThreshold { get; set; } = 0.85;

        /// <summary>每类缺陷判定阈值（不设置则用全局 _confThreshold）</summary>
        private Dictionary<string, double> _classThresholds = new Dictionary<string, double>();

        /// <summary>每类缺陷数量上限（超过即 NG）</summary>
        private Dictionary<string, int> _classMaxCounts = new Dictionary<string, int>();

        /// <summary>获取某类的判定阈值</summary>
        public double GetClassThreshold(string className)
        {
            return _classThresholds.TryGetValue(className, out double t) ? t : _confThreshold;
        }

        /// <summary>设置某类的判定阈值</summary>
        public void SetClassThreshold(string className, double value)
        {
            _classThresholds[className] = value;
        }

        /// <summary>获取某类的数量上限（未设置返回 int.MaxValue = 不限）</summary>
        public int GetClassMaxCount(string className)
        {
            return _classMaxCounts.TryGetValue(className, out int c) ? c : int.MaxValue;
        }

        /// <summary>设置某类的数量上限</summary>
        public void SetClassMaxCount(string className, int value)
        {
            _classMaxCounts[className] = value;
        }

        /// <summary>最后一次推理结果</summary>
        public List<YoloDetection> LastDetections { get; private set; }

        public YoloService(ILogService logService)
        {
            _logService = logService;
            LastDetections = new List<YoloDetection>();
        }

        /// <summary>
        /// 加载 ONNX 模型
        /// </summary>
        public bool LoadModel(string modelPath)
        {
            try
            {
                if (_session != null)
                {
                    _session.Dispose();
                    _session = null;
                    _isLoaded = false;
                }

                if (!File.Exists(modelPath))
                {
                    _logService?.Error(LogCategory.SYSTEM, "System",
                        string.Format("深度学习模型文件不存在: {0}", modelPath));
                    return false;
                }

                _modelPath = modelPath;
                // 取模型文件名作为版本号（不含扩展名）
                ModelVersion = Path.GetFileNameWithoutExtension(modelPath);

                // 使用 DirectML 会话选项（AMD GPU 加速）
                var options = new SessionOptions();
                try
                {
                    options.AppendExecutionProvider_DML(0); // 0 = 默认 GPU
                    _logService?.Info(LogCategory.SYSTEM, "System", "深度学习: 使用 DirectML (GPU) 推理");
                }
                catch
                {
                    // DirectML 不可用，回退 CPU
                    _logService?.Warn(LogCategory.SYSTEM, "System", "深度学习: DirectML 不可用，回退 CPU 推理");
                }

                _session = new InferenceSession(modelPath, options);
                _isLoaded = true;

                // 从模型元数据读取类别信息
                ReadModelMetadata();

                _logService?.Info(LogCategory.SYSTEM, "System",
                    string.Format("深度学习模型已加载: {0} v{3} ({1} 类, 输入 {2}×{2})",
                    Path.GetFileName(modelPath), _classCount, _imageSize, ModelVersion));

                return true;
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.SYSTEM, "System",
                    string.Format("深度学习模型加载失败: {0}", ex.Message));
                _isLoaded = false;
                return false;
            }
        }

        /// <summary>
        /// 从模型元数据读取类别名称和数量
        /// </summary>
        private void ReadModelMetadata()
        {
            _classCount = 5;
            _classNames = new[] { "duojiao", "liangpin", "qipao", "shaojiao", "yijiao" };

            try
            {
                // 尝试从 ONNX metadata 读取自定义类别名
                if (_session.ModelMetadata.CustomMetadataMap.TryGetValue("names", out string namesJson))
                {
                    try
                    {
                        var names = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, string>>(namesJson);
                        if (names != null && names.Count > 0)
                        {
                            _classNames = names.Values.ToArray();
                            _classCount = _classNames.Length;
                        }
                    }
                    catch { }
                }

                // 尝试读取模型版本号
                if (_session.ModelMetadata.CustomMetadataMap.TryGetValue("version", out string version))
                {
                    ModelVersion = version;
                }

                // 从输出形状推算类别数
                var outputInfo = _session.OutputMetadata.First().Value;
                int outputChannels = outputInfo.Dimensions[1];
                int deducedCount = outputChannels - 5; // 4 bbox + 1 obj = 5, remainder = nc
                if (deducedCount > 0 && deducedCount != _classCount)
                {
                    _classCount = deducedCount;
                }
            }
            catch { }
        }

        /// <summary>
        /// 对单张图片进行推理检测
        /// </summary>
        public List<YoloDetection> Detect(Bitmap image)
        {
            var detections = new List<YoloDetection>();
            if (!_isLoaded || image == null) return detections;

            try
            {
                int origW = image.Width;
                int origH = image.Height;

                // 预处理：resize + normalize（同时保存 letterbox 参数）
                float[] inputTensor = PreprocessImage(image);

                // 构建 ONNX 输入
                var inputShape = new[] { 1, 3, _imageSize, _imageSize };
                var tensor = new DenseTensor<float>(inputTensor, inputShape);
                var inputs = new List<NamedOnnxValue>
                {
                    NamedOnnxValue.CreateFromTensor("images", tensor)
                };

                // 推理
                using (var results = _session.Run(inputs))
                {
                    var output = results.First().AsTensor<float>();
                    detections = PostprocessOutput(output, origW, origH);
                }

                LastDetections = detections;

                // 记录到日志
                if (detections.Count > 0)
                {
                    var names = detections.Select(d => string.Format("{0}({1:F0}%)", d.ClassName, d.Confidence * 100));
                    _logService?.Info(LogCategory.JOB, "System",
                        string.Format("深度学习检测到 {0} 个目标: {1}", detections.Count, string.Join(", ", names)));
                }
                else
                {
                    _logService?.Info(LogCategory.JOB, "System", "深度学习未检测到目标");
                }
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.JOB, "System",
                    string.Format("深度学习推理失败: {0}", ex.Message));
            }

            return detections;
        }

        /// <summary>
        /// 异步后台推理（不阻塞 UI 线程）
        /// </summary>
        public Task<List<YoloDetection>> DetectAsync(Bitmap image)
        {
            return Task.Run(() => Detect(image));
        }

        /// <summary>
        /// 图像预处理：resize 640x640 + letterbox + normalize [0,1]
        /// 使用 LockBits 替代 GetPixel 以提升性能
        /// 同时保存 letterbox 参数供 PostprocessOutput 还原坐标
        /// </summary>
        private float[] PreprocessImage(Bitmap image)
        {
            float scale;
            int padX, padY;
            using (var resized = LetterboxResize(image, _imageSize, _imageSize, out scale, out padX, out padY))
            {
                // 保存 letterbox 参数，供后处理时还原坐标
                _lastScale = scale;
                _lastPadX = padX;
                _lastPadY = padY;

                float[] tensor = new float[3 * _imageSize * _imageSize];
                float div = 1.0f / 255.0f;
                int planeSize = _imageSize * _imageSize;

                // 使用 LockBits 快速读取像素（替代 GetPixel 的 ~50ms → ~3ms）
                var rect = new Rectangle(0, 0, _imageSize, _imageSize);
                var bmpData = resized.LockBits(rect, ImageLockMode.ReadOnly,
                    PixelFormat.Format24bppRgb);
                try
                {
                    int stride = bmpData.Stride;
                    IntPtr ptr = bmpData.Scan0;
                    int bytesCount = stride * _imageSize;
                    byte[] rgbValues = new byte[bytesCount];
                    Marshal.Copy(ptr, rgbValues, 0, bytesCount);

                    // Format24bppRgb 内存布局：B G R B G R ...
                    // ONNX 模型期望 RGB 通道顺序
                    // tensor 布局：CHW (Channel-Height-Width)
                    // [0, planeSize): B, [planeSize, 2*planeSize): G, [2*planeSize, 3*planeSize): R
                    for (int y = 0; y < _imageSize; y++)
                    {
                        for (int x = 0; x < _imageSize; x++)
                        {
                            int srcIdx = y * stride + x * 3;       // 3 bytes per pixel
                            int dstIdx = y * _imageSize + x;

                            tensor[2 * planeSize + dstIdx] = rgbValues[srcIdx + 2] * div; // R
                            tensor[1 * planeSize + dstIdx] = rgbValues[srcIdx + 1] * div; // G
                            tensor[0 * planeSize + dstIdx] = rgbValues[srcIdx + 0] * div; // B
                        }
                    }
                }
                finally
                {
                    resized.UnlockBits(bmpData);
                }

                return tensor;
            }
        }

        /// <summary>
        /// Letterbox resize：保持宽高比缩放到目标尺寸，黑边填充
        /// </summary>
        private Bitmap LetterboxResize(Bitmap src, int targetW, int targetH,
            out float scale, out int padX, out int padY)
        {
            float rw = (float)targetW / src.Width;
            float rh = (float)targetH / src.Height;
            scale = Math.Min(rw, rh);

            int newW = (int)(src.Width * scale);
            int newH = (int)(src.Height * scale);
            padX = (targetW - newW) / 2;
            padY = (targetH - newH) / 2;

            var result = new Bitmap(targetW, targetH);
            using (var g = Graphics.FromImage(result))
            {
                g.Clear(Color.Black);
                using (var resizedImg = new Bitmap(src, newW, newH))
                {
                    g.DrawImage(resizedImg, padX, padY);
                }
            }

            return result;
        }

        /// <summary>
        /// 后处理：解码 + Per-Class NMS
        /// 使用 _lastScale/_lastPadX/_lastPadY 正确还原 letterbox 坐标
        /// </summary>
        private List<YoloDetection> PostprocessOutput(Tensor<float> output, int origW, int origH)
        {
            var detections = new List<YoloDetection>();
            int numChannels = output.Dimensions[1];
            int numAnchors = output.Dimensions[2];
            int numClasses = numChannels - 5;

            if (numClasses <= 0) numClasses = 5;

            // 预计算 letterbox 还原所需的倒数（避免除零）
            float invScale = _lastScale > 0 ? 1.0f / _lastScale : 1.0f;
            float padX = _lastPadX;
            float padY = _lastPadY;

            for (int i = 0; i < numAnchors; i++)
            {
                float cx_raw = output[0, 0, i];
                float cy_raw = output[0, 1, i];
                float w_raw = output[0, 2, i];
                float h_raw = output[0, 3, i];

                // 找出最大类别置信度
                // 注意：YOLOv8/YOLO11 ONNX 输出的 class score 已包含 objectness，
                // 不需要再乘 output[0,4,i]（objConf），否则会平方式压低置信度
                float maxClassConf = 0;
                int maxClassIdx = 0;
                int classBase = 5;
                for (int c = 0; c < numClasses; c++)
                {
                    float conf = output[0, classBase + c, i];
                    if (conf > maxClassConf)
                    {
                        maxClassConf = conf;
                        maxClassIdx = c;
                    }
                }

                if (maxClassConf < _confThreshold)
                    continue;

                // 坐标从 letterbox 空间还原到原图空间
                // 1. 减去 padding 偏移
                // 2. 除以缩放比
                // 结果直接是原图像素坐标
                float cx_orig = (cx_raw - padX) * invScale;
                float cy_orig = (cy_raw - padY) * invScale;
                float w_orig = w_raw * invScale;
                float h_orig = h_raw * invScale;

                float x1 = cx_orig - w_orig / 2;
                float y1 = cy_orig - h_orig / 2;
                // 裁剪到原图范围
                x1 = Math.Max(0, Math.Min(x1, origW - 1));
                y1 = Math.Max(0, Math.Min(y1, origH - 1));
                float bw = Math.Min(w_orig, origW - x1);
                float bh = Math.Min(h_orig, origH - y1);

                string className = maxClassIdx < _classNames.Length
                    ? _classNames[maxClassIdx]
                    : string.Format("class_{0}", maxClassIdx);

                detections.Add(new YoloDetection
                {
                    X = x1,
                    Y = y1,
                    Width = bw,
                    Height = bh,
                    Confidence = maxClassConf,
                    ClassId = maxClassIdx,
                    ClassName = className
                });
            }

            // Per-Class NMS（按类别分组执行，避免跨类别抑制）
            // 例如：高置信度的 liangpin 框不再压制重叠的 qipao 缺陷框
            var groupedByClass = detections.GroupBy(d => d.ClassId);
            var result = new List<YoloDetection>();
            foreach (var group in groupedByClass)
            {
                result.AddRange(ApplyNMS(group.ToList(), _iouThreshold));
            }

            return result;
        }

        /// <summary>
        /// NMS（非极大值抑制），在单类别内执行
        /// </summary>
        private List<YoloDetection> ApplyNMS(List<YoloDetection> detections, float iouThreshold)
        {
            if (detections.Count == 0) return detections;

            var sorted = detections.OrderByDescending(d => d.Confidence).ToList();
            var keep = new List<YoloDetection>();

            while (sorted.Count > 0)
            {
                var best = sorted[0];
                keep.Add(best);
                sorted.RemoveAt(0);

                sorted.RemoveAll(d =>
                {
                    double interX1 = Math.Max(best.X, d.X);
                    double interY1 = Math.Max(best.Y, d.Y);
                    double interX2 = Math.Min(best.X + best.Width, d.X + d.Width);
                    double interY2 = Math.Min(best.Y + best.Height, d.Y + d.Height);
                    double interArea = Math.Max(0, interX2 - interX1) * Math.Max(0, interY2 - interY1);
                    double unionArea = best.Width * best.Height + d.Width * d.Height - interArea;
                    return unionArea > 0 && interArea / unionArea > iouThreshold;
                });
            }

            return keep;
        }

        /// <summary>
        /// 在图像上绘制检测框
        /// </summary>
        public Bitmap DrawDetections(Bitmap image, List<YoloDetection> detections)
        {
            if (image == null) return null;

            var result = new Bitmap(image);
            using (var g = Graphics.FromImage(result))
            {
                foreach (var d in detections)
                {
                    // 框颜色：非缺陷类别（良品）蓝色，缺陷红色
                    bool isNonDefect = NonDefectClassNames.Contains(d.ClassName);
                    Color boxColor = isNonDefect ? Color.Blue : Color.Red;

                    using (var pen = new Pen(boxColor, 2))
                    {
                        g.DrawRectangle(pen, (float)d.X, (float)d.Y, (float)d.Width, (float)d.Height);
                    }

                    // 标签
                    string label = string.Format("{0} {1:F0}%", d.ClassName, d.Confidence * 100);
                    using (var font = new Font("Microsoft YaHei", 10, FontStyle.Bold))
                    {
                        var size = g.MeasureString(label, font);
                        using (var bgBrush = new SolidBrush(Color.FromArgb(180, boxColor)))
                        {
                            g.FillRectangle(bgBrush, (float)d.X, (float)(d.Y - size.Height - 2),
                                size.Width + 4, size.Height + 2);
                        }
                        g.DrawString(label, font, Brushes.White,
                            (float)(d.X + 2), (float)(d.Y - size.Height - 1));
                    }
                }
            }

            return result;
        }

        /// <summary>获取 OK/NG 判定</summary>
        public bool IsOK(List<YoloDetection> detections)
        {
            if (detections.Count == 0) return true; // 无检出 = OK

            // 良品判定模式：仅看 liangpin
            if (UseLiangpinMode)
            {
                var liangpin = detections.Where(d => NonDefectClassNames.Contains(d.ClassName)).ToList();
                return liangpin.Any(d => d.Confidence >= LiangpinThreshold);
            }

            // 缺陷模式：按类别逐类检查阈值和数量上限
            var defectGroups = detections
                .Where(d => !NonDefectClassNames.Contains(d.ClassName))
                .GroupBy(d => d.ClassName);

            foreach (var group in defectGroups)
            {
                double classThreshold = GetClassThreshold(group.Key);
                int classMaxCount = GetClassMaxCount(group.Key);

                int countAboveThreshold = group.Count(d => d.Confidence >= classThreshold);
                if (countAboveThreshold >= classMaxCount)
                    return false; // 该类缺陷超标 → NG
            }

            return true; // 所有缺陷类都在上限内 → OK
        }

        public void Dispose()
        {
            _session?.Dispose();
            _session = null;
            _isLoaded = false;
        }
    }
}