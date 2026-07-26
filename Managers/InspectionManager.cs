using System;
using System.Collections.Generic;
using System.IO;
using VisionInspection.Models;
using VisionInspection.Services;

namespace VisionInspection.Managers
{
    /// <summary>
    /// 统一管理工位检测服务及配方文件路径。
    /// </summary>
    public sealed class InspectionManager : IDisposable
    {
        private readonly LogService _logService;
        private readonly RecipeService _recipeService;
        private readonly AppSettings _appSettings;
        private readonly Dictionary<int, VisionService> _visionServices = new Dictionary<int, VisionService>();
        private readonly Dictionary<int, YoloService> _yoloServices = new Dictionary<int, YoloService>();

        public InspectionManager(LogService logService, RecipeService recipeService, AppSettings appSettings)
        {
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));
            _recipeService = recipeService ?? throw new ArgumentNullException(nameof(recipeService));
            _appSettings = appSettings ?? throw new ArgumentNullException(nameof(appSettings));
        }

        public VisionService GetVisionService(int stationIndex)
        {
            if (_visionServices.TryGetValue(stationIndex, out VisionService service)) return service;
            service = new VisionService(_logService);
            _visionServices[stationIndex] = service;
            StationConfig station = _appSettings.Stations?.Find(s => s.Index == stationIndex);
            try { service.EnsureDefaultJob(GetStationVppPath(station)); } catch { }
            return service;
        }

        public YoloService GetYoloService(int stationIndex)
        {
            if (_yoloServices.TryGetValue(stationIndex, out YoloService service)) return service;
            service = new YoloService(_logService);
            _yoloServices[stationIndex] = service;
            StationConfig station = _appSettings.Stations?.Find(s => s.Index == stationIndex);
            service.LoadModel(GetStationModelPath(station));
            if (station != null)
            {
                service.UseLiangpinMode = station.UseLiangpinMode;
                service.LiangpinThreshold = station.LiangpinThreshold;
                if (station.ClassThresholds != null)
                    foreach (var item in station.ClassThresholds) service.SetClassThreshold(item.Key, item.Value);
                if (station.ClassMaxCounts != null)
                    foreach (var item in station.ClassMaxCounts) service.SetClassMaxCount(item.Key, item.Value);
            }
            return service;
        }

        public string GetStationDir(StationConfig station)
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Recipe", _recipeService.CurrentRecipeName, station?.Name ?? "未知");
        }

        public string GetStationModelPath(StationConfig station)
        {
            if (station == null) return GetDefaultModelPath();
            string modelPath = RecipeService.FindOnnxFile(GetStationDir(station));
            return modelPath ?? GetDefaultModelPath();
        }

        public string GetStationVppPath(StationConfig station)
        {
            if (station == null) return _recipeService.EnsureDefaultVpp();
            string vppPath = RecipeService.FindVppFile(GetStationDir(station));
            return !string.IsNullOrEmpty(vppPath) ? vppPath : _recipeService.EnsureDefaultVpp();
        }

        public string GetDefaultModelPath()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Models", "best.onnx");
        }

        public void EnsureStationRecipe(StationConfig station)
        {
            if (station == null) return;
            try
            {
                string stationDir = GetStationDir(station);
                if (!Directory.Exists(stationDir))
                {
                    Directory.CreateDirectory(stationDir);
                    _logService.Info(LogCategory.SYSTEM, "System", "创建工位配方目录: " + stationDir);
                }
                if (string.IsNullOrEmpty(RecipeService.FindVppFile(stationDir)))
                {
                    string defaultVpp = _recipeService.EnsureDefaultVpp();
                    string safeName = SanitizeFileName(station.Name);
                    string destVpp = Path.Combine(stationDir, safeName + "_DefaultJob.vpp");
                    if (File.Exists(defaultVpp))
                    {
                        File.Copy(defaultVpp, destVpp, false);
                        _logService.Info(LogCategory.SYSTEM, "System", "已复制默认 VPP 到: " + destVpp);
                    }
                }
                if (string.IsNullOrEmpty(RecipeService.FindOnnxFile(stationDir)))
                {
                    string defaultModel = GetDefaultModelPath();
                    string safeName = SanitizeFileName(station.Name);
                    string destModel = Path.Combine(stationDir, safeName + "_best.onnx");
                    if (File.Exists(defaultModel))
                    {
                        File.Copy(defaultModel, destModel, false);
                        _logService.Info(LogCategory.SYSTEM, "System", "已复制默认模型到: " + destModel);
                    }
                }
            }
            catch (Exception ex)
            {
                _logService.Error(LogCategory.SYSTEM, "System", string.Format("创建工位配方失败 [{0}]: {1}", station.Name, ex.Message));
            }
        }

        public void RenameStationFolder(string oldName, string newName)
        {
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName) || oldName == newName) return;
            string recipeRoot = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Recipe");
            try
            {
                foreach (string recipeDir in Directory.GetDirectories(recipeRoot))
                {
                    string oldDir = Path.Combine(recipeDir, oldName);
                    string newDir = Path.Combine(recipeDir, newName);
                    if (Directory.Exists(oldDir) && !Directory.Exists(newDir)) Directory.Move(oldDir, newDir);
                }
                _logService.Info(LogCategory.SYSTEM, "System", string.Format("工位文件夹已重命名: {0} → {1}", oldName, newName));
            }
            catch (Exception ex)
            {
                _logService.Warn(LogCategory.SYSTEM, "System", "重命名工位文件夹失败: " + ex.Message);
            }
        }

        public void RemoveStationServices(int stationIndex)
        {
            if (_visionServices.TryGetValue(stationIndex, out VisionService vision)) { vision.Dispose(); _visionServices.Remove(stationIndex); }
            if (_yoloServices.TryGetValue(stationIndex, out YoloService yolo)) { yolo.Dispose(); _yoloServices.Remove(stationIndex); }
        }

        public void ResetServices()
        {
            foreach (VisionService service in _visionServices.Values) service.Dispose();
            foreach (YoloService service in _yoloServices.Values) service.Dispose();
            _visionServices.Clear();
            _yoloServices.Clear();
        }

        public void Dispose() { ResetServices(); }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "station";
            char[] invalid = Path.GetInvalidFileNameChars();
            char[] chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';
            return new string(chars);
        }
    }
}
