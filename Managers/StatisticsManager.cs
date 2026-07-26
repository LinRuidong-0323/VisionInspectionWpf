using VisionInspection.Models;
using VisionInspection.Services;

namespace VisionInspection.Managers
{
    /// <summary>
    /// 统一维护检测统计与 YOLO 统计状态。
    /// </summary>
    public sealed class StatisticsManager
    {
        private readonly InspectionResultService _resultService;

        public int YoloOkCount { get; private set; }
        public int YoloNgCount { get; private set; }
        public double LastYoloCycleTimeMs { get; private set; }
        public string LastYoloDefectTypes { get; private set; } = "--";

        public StatisticsManager(InspectionResultService resultService)
        {
            _resultService = resultService;
        }

        public void RecordYoloResult(InspectionResult result)
        {
            if (result == null)
            {
                return;
            }

            if (result.YoloVerdict == InspectionVerdict.OK)
            {
                YoloOkCount++;
            }
            else
            {
                YoloNgCount++;
            }

            LastYoloCycleTimeMs = result.YoloCycleTimeMs;
            LastYoloDefectTypes = result.YoloDefectTypes != null && result.YoloDefectTypes.Count > 0
                ? string.Join(",", result.YoloDefectTypes)
                : "--";
        }

        public void Reset()
        {
            _resultService?.ResetCounters();
            YoloOkCount = 0;
            YoloNgCount = 0;
            LastYoloCycleTimeMs = 0;
            LastYoloDefectTypes = "--";
        }
    }
}
