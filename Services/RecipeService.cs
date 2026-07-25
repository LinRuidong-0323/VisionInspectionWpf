using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// 配方管理服务
    /// 配方 = Recipe 文件夹下的子文件夹
    /// 结构：Recipe\配方名\工位名\*.vpp + *.onnx（按扩展名索引，多个同名后缀选最新日期）
    /// </summary>
    public class RecipeService
    {
        private readonly string _recipeRoot;
        private readonly ILogService _logService;
        private string _currentRecipeName;

        /// <summary>当前配方名称</summary>
        public string CurrentRecipeName => _currentRecipeName;

        /// <summary>当前配方的 VPP 文件路径</summary>
        public string CurrentVppPath
        {
            get
            {
                var recipe = GetRecipe(_currentRecipeName);
                return recipe?.DefaultVppPath ?? "";
            }
        }

        /// <summary>当前配方文件夹路径</summary>
        public string CurrentRecipePath =>
            Path.Combine(_recipeRoot, _currentRecipeName);

        /// <summary>配方变更事件</summary>
        public event Action<Recipe> OnRecipeChanged;

        /// <summary>配方列表变更事件</summary>
        public event Action OnRecipeListChanged;

        public RecipeService(string basePath, ILogService logService)
        {
            _recipeRoot = Path.Combine(basePath, "Recipe");
            _logService = logService;

            // 确保配方根目录存在
            Directory.CreateDirectory(_recipeRoot);

            // 迁移提示：如果旧 Recipes 目录仍存在
            string oldRoot = Path.Combine(basePath, "Recipes");
            if (Directory.Exists(oldRoot))
            {
                _logService?.Info(LogCategory.RECIPE, "System",
                    "[RECIPE] 检测到旧 Recipes 目录，已不再使用");
            }

            // 自动选择初始配方（"配方1" 必须存在，不存在则自动创建）
            string defaultRecipe = "配方1";
            string defaultPath = Path.Combine(_recipeRoot, defaultRecipe);
            if (!Directory.Exists(defaultPath))
            {
                // "配方1" 不存在 → 创建
                CreateRecipe(defaultRecipe);
                _logService?.Info(LogCategory.RECIPE, "System",
                    "[RECIPE] 默认配方 '配方1' 不存在，已自动创建");
            }
            _currentRecipeName = defaultRecipe;
        }

        /// <summary>
        /// 从 AppSettings 恢复上次使用的配方（若已不存在则自动选第一个可用配方）
        /// </summary>
        public void RestoreFromSettings(string recipeName)
        {
            if (!string.IsNullOrEmpty(recipeName) && RecipeExists(recipeName))
            {
                _currentRecipeName = recipeName;
                return;
            }

            // 保存的配方不存在（可能被用户改名）：自动选第一个可用配方
            var all = GetAllRecipes();
            if (all.Count > 0)
            {
                _currentRecipeName = all[0].Name;
                _logService?.Warn(LogCategory.RECIPE, "System",
                    string.Format("[RECIPE] 配方 '{0}' 不存在，自动切换到 '{1}'", recipeName, _currentRecipeName));
            }
            else
            {
                // 完全没有任何配方 → 创建默认 "配方1"
                CreateRecipe("配方1");
                _currentRecipeName = "配方1";
                _logService?.Warn(LogCategory.RECIPE, "System", "[RECIPE] 无可用配方，已创建默认配方 '配方1'");
            }
        }

        private bool RecipeExists(string name)
        {
            return Directory.Exists(Path.Combine(_recipeRoot, name));
        }

        /// <summary>
        /// 获取所有配方列表
        /// </summary>
        public List<Recipe> GetAllRecipes()
        {
            var recipes = new List<Recipe>();

            try
            {
                foreach (var dir in Directory.GetDirectories(_recipeRoot))
                {
                    var recipe = new Recipe
                    {
                        Name = Path.GetFileName(dir),
                        FolderPath = dir,
                        CreatedAt = Directory.GetCreationTime(dir),
                        VppFiles = Directory.GetFiles(dir, "*.vpp")
                            .OrderByDescending(f => new FileInfo(f).LastWriteTime)
                            .Select(f => Path.GetFileName(f))
                            .ToList()
                    };
                    recipes.Add(recipe);
                }
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.RECIPE, "System", $"获取配方列表失败: {ex.Message}");
            }

            return recipes.OrderBy(r => r.Name).ToList();
        }

        /// <summary>
        /// 获取指定配方
        /// </summary>
        public Recipe GetRecipe(string name)
        {
            string path = Path.Combine(_recipeRoot, name);
            if (!Directory.Exists(path))
                return null;

            return new Recipe
            {
                Name = name,
                FolderPath = path,
                CreatedAt = Directory.GetCreationTime(path),
                VppFiles = Directory.GetFiles(path, "*.vpp")
                    .Select(f => Path.GetFileName(f))
                    .ToList()
            };
        }

        /// <summary>
        /// 创建新配方
        /// </summary>
        public Recipe CreateRecipe(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                throw new ArgumentException("配方名称不能为空");

            string path = Path.Combine(_recipeRoot, name);
            if (Directory.Exists(path))
                throw new ArgumentException($"配方 '{name}' 已存在");

            Directory.CreateDirectory(path);
            _logService?.Info(LogCategory.RECIPE, "System", $"已创建配方: {name}");

            var recipe = new Recipe
            {
                Name = name,
                FolderPath = path,
                CreatedAt = DateTime.Now,
                VppFiles = new List<string>()
            };

            OnRecipeListChanged?.Invoke();
            return recipe;
        }

        /// <summary>
        /// 复制配方
        /// </summary>
        public Recipe CopyRecipe(string sourceName, string newName)
        {
            string sourcePath = Path.Combine(_recipeRoot, sourceName);
            if (!Directory.Exists(sourcePath))
                throw new ArgumentException($"源配方 '{sourceName}' 不存在");

            string destPath = Path.Combine(_recipeRoot, newName);
            if (Directory.Exists(destPath))
                throw new ArgumentException($"目标配方 '{newName}' 已存在");

            // 复制整个文件夹
            CopyDirectory(sourcePath, destPath);

            _logService?.Info(LogCategory.RECIPE, "System",
                $"已复制配方: '{sourceName}' → '{newName}'");

            OnRecipeListChanged?.Invoke();
            return GetRecipe(newName);
        }

        /// <summary>
        /// 重命名配方
        /// </summary>
        public bool RenameRecipe(string oldName, string newName)
        {
            string oldPath = Path.Combine(_recipeRoot, oldName);
            string newPath = Path.Combine(_recipeRoot, newName);

            if (!Directory.Exists(oldPath))
                throw new ArgumentException($"配方 '{oldName}' 不存在");
            if (Directory.Exists(newPath))
                throw new ArgumentException($"名称 '{newName}' 已存在");

            Directory.Move(oldPath, newPath);

            if (_currentRecipeName == oldName)
                _currentRecipeName = newName;

            _logService?.Info(LogCategory.RECIPE, "System",
                $"已重命名配方: '{oldName}' → '{newName}'");

            OnRecipeListChanged?.Invoke();
            return true;
        }

        /// <summary>
        /// 删除配方
        /// </summary>
        public bool DeleteRecipe(string name)
        {
            if (name == "配方1")
            {
                _logService?.Warn(LogCategory.RECIPE, "System", "不能删除默认配方");
                return false;
            }

            string path = Path.Combine(_recipeRoot, name);
            if (!Directory.Exists(path))
                return false;

            Directory.Delete(path, true);
            _logService?.Info(LogCategory.RECIPE, "System", $"已删除配方: {name}");

            if (_currentRecipeName == name)
                SwitchRecipe("配方1");

            OnRecipeListChanged?.Invoke();
            return true;
        }

        /// <summary>
        /// 切换当前配方
        /// </summary>
        public bool SwitchRecipe(string name)
        {
            var recipe = GetRecipe(name);
            if (recipe == null)
            {
                _logService?.Error(LogCategory.RECIPE, "System", $"配方 '{name}' 不存在");
                return false;
            }

            string oldRecipe = _currentRecipeName;
            _currentRecipeName = name;

            _logService?.Info(LogCategory.RECIPE, "System",
                $"[RECIPE] Recipe: \"{oldRecipe}\" → \"{name}\"");

            OnRecipeChanged?.Invoke(recipe);
            return true;
        }

        /// <summary>
        /// 获取下一个可用的配方名称
        /// </summary>
        public string GetNextRecipeName()
        {
            var recipes = GetAllRecipes();
            int maxNum = 0;
            foreach (var r in recipes)
            {
                if (r.Name.StartsWith("配方") && int.TryParse(r.Name.Substring(2), out int n) && n > maxNum)
                    maxNum = n;
            }
            return string.Format("配方{0}", maxNum + 1);
        }

        /// <summary>
        /// 在目录中查找 .vpp 文件（多个时选最新修改日期）
        /// </summary>
        public static string FindVppFile(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return null;
                var files = Directory.GetFiles(dir, "*.vpp");
                if (files.Length == 0) return null;
                // 排除 CalibJob.vpp 以免检测管线误加载标定 VPP
                files = files.Where(f =>
                    !Path.GetFileName(f).StartsWith("CalibJob",
                        StringComparison.OrdinalIgnoreCase)).ToArray();
                if (files.Length == 0) return null;
                return files.OrderByDescending(f => new FileInfo(f).LastWriteTime).First();
            }
            catch { return null; }
        }

        /// <summary>
        /// 在目录中查找 .onnx 文件（多个时选最新修改日期）
        /// </summary>
        public static string FindOnnxFile(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return null;
                var files = Directory.GetFiles(dir, "*.onnx");
                if (files.Length == 0) return null;
                return files.OrderByDescending(f => new FileInfo(f).LastWriteTime).First();
            }
            catch { return null; }
        }

        /// <summary>
        /// 获取全局默认 VPP 路径（优先从第一个工位的配方目录取，不存在则返回模板路径）
        /// </summary>
        public string EnsureDefaultVpp()
        {
            // 优先：当前配方/工位1/ 下查找 *.vpp
            string stationDir = Path.Combine(_recipeRoot, _currentRecipeName, "工位1");
            string foundVpp = FindVppFile(stationDir);
            if (!string.IsNullOrEmpty(foundVpp)) return foundVpp;

            // 回退：Config/DefaultJob.vpp（模板文件）
            string templatePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Config", "DefaultJob.vpp");
            string dir = Path.GetDirectoryName(templatePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            return templatePath;
        }

        private void CopyDirectory(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);

            foreach (var file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destFile, true);
            }

            foreach (var dir in Directory.GetDirectories(sourceDir))
            {
                string destSubDir = Path.Combine(destDir, Path.GetFileName(dir));
                CopyDirectory(dir, destSubDir);
            }
        }
    }
}
