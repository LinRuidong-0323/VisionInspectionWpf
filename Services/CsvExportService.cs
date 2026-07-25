using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using VisionInspection.Data;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    public class CsvExportService
    {
        private readonly DatabaseHelper _db;
        private readonly ILogService _logService;

        public CsvExportService(DatabaseHelper db, ILogService logService)
        {
            _db = db;
            _logService = logService;
        }

        public int ExportToFile(string filePath, DateTime? from = null, DateTime? to = null)
        {
            var results = _db.GetAllInspectionResults(from, to);
            if (results.Count == 0) return 0;

            var allKeys = new HashSet<string>();
            foreach (var r in results)
            {
                if (r.Variables != null)
                {
                    foreach (var k in r.Variables.Keys)
                        allKeys.Add(k);
                }
            }

            var sortedKeys = allKeys.OrderBy(k => k).ToList();

            var sb = new StringBuilder();
            // BOM for Excel Chinese support
            sb.Append("﻿");
            sb.AppendLine(string.Join(",", new[] { "时间", "配方", "作业", "判定", "耗时ms", "图片路径" }.Concat(sortedKeys)));

            foreach (var r in results)
            {
                var row = new List<string>
                {
                    r.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                    Escape(r.RecipeName),
                    Escape(r.JobName),
                    r.Verdict.ToString(),
                    r.CycleTimeMs.ToString("F1"),
                    Escape(r.ImagePath)
                };

                foreach (var k in sortedKeys)
                {
                    if (r.Variables != null && r.Variables.TryGetValue(k, out var v))
                        row.Add(Escape(v?.ToString() ?? ""));
                    else
                        row.Add("");
                }

                sb.AppendLine(string.Join(",", row));
            }

            File.WriteAllText(filePath, sb.ToString(), Encoding.UTF8);
            _logService?.Info(LogCategory.SYSTEM, "System", "CSV导出完成: " + results.Count + " 条, 路径: " + filePath);
            return results.Count;
        }

        private string Escape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (s.Contains(",") || s.Contains("\"") || s.Contains("\n"))
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }
    }
}