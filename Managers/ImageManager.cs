using System;
using System.IO;
using System.Threading.Tasks;
using Cognex.VisionPro;
using Cognex.VisionPro.ImageFile;
using VisionInspection.Models;

namespace VisionInspection.Managers
{
    /// <summary>
    /// 统一管理图像保存条件、目录和原图落盘。
    /// </summary>
    public sealed class ImageManager
    {
        private readonly AppSettings _appSettings;

        public bool SaveImageEnabled { get; private set; }
        public bool SaveRawImage { get; private set; }

        public ImageManager(AppSettings appSettings)
        {
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
            SyncSettings();
        }

        public void SyncSettings()
        {
            SaveImageEnabled = _appSettings.ImageSaveEnabled;
            SaveRawImage = _appSettings.RawImageEnabled;
        }

        public bool ShouldSaveImage(InspectionVerdict verdict)
        {
            if (!SaveImageEnabled) return false;
            switch (_appSettings.ImageSaveCondition)
            {
                case "OK": return verdict == InspectionVerdict.OK;
                case "NG": return verdict == InspectionVerdict.NG;
                default: return true;
            }
        }

        public string GetImageSaveRoot(string subType)
        {
            string modeDirectory = _appSettings.RunMode == RunMode.Online ? "在线模式" : "离线模式";
            string date = DateTime.Now.ToString("yyyyMMdd");
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Image", modeDirectory, date, subType);
        }

        public bool ShouldSaveImageByMode(InspectionVerdict verdict, bool isModuleRun = false)
        {
            if (isModuleRun) return false;
            if (_appSettings.RunMode == RunMode.Online) return ShouldSaveImage(verdict);
            if (!_appSettings.OfflineResultImageEnabled) return false;
            switch (_appSettings.ImageSaveCondition)
            {
                case "OK": return verdict == InspectionVerdict.OK;
                case "NG": return verdict == InspectionVerdict.NG;
                default: return true;
            }
        }

        public bool ShouldSaveRawImageByMode()
        {
            return _appSettings.RunMode == RunMode.Online && SaveRawImage;
        }

        public void SaveRawImageAsync(ICogImage image, string fileName)
        {
            var capturedImage = image;
            var capturedFileName = fileName;
            var format = _appSettings.RawImageFormat;
            Task.Run(() =>
            {
                try
                {
                    string rawDir = GetImageSaveRoot("原图");
                    Directory.CreateDirectory(rawDir);
                    string time = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
                    string safeName = Path.GetFileNameWithoutExtension(capturedFileName ?? "unknown");
                    string savePath = Path.Combine(rawDir, string.Format("{0}_{1}.{2}", time, safeName, format));
                    var imgFile = new CogImageFileTool();
                    imgFile.Operator.Open(savePath, CogImageFileModeConstants.Write);
                    imgFile.InputImage = capturedImage;
                    imgFile.Run();
                    imgFile.Dispose();
                }
                catch
                {
                    // 保持原有保存失败不阻断检测流程的行为。
                }
            });
        }
    }
}
