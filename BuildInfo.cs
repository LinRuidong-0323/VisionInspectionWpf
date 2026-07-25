using System;
using System.IO;
using System.Reflection;

namespace VisionInspection
{
    /// <summary>
    /// 构建信息：版本号 + 编译日期
    /// 每次发布前更新版本号
    /// </summary>
    public static class BuildInfo
    {
        /// <summary>主版本号（手动更新）</summary>
        public const string Version = "2.4.0";

        /// <summary>编译日期（自动读取 EXE 文件修改时间）</summary>
        public static string BuildDate
        {
            get
            {
                try
                {
                    string exePath = Assembly.GetExecutingAssembly().Location;
                    return File.GetLastWriteTime(exePath).ToString("yyyy-MM-dd HH:mm");
                }
                catch
                {
                    return DateTime.Now.ToString("yyyy-MM-dd");
                }
            }
        }

        /// <summary>完整版本字符串</summary>
        public static string FullVersion => $"v{Version} ({BuildDate})";
    }
}
