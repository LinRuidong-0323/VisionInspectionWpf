using System;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// FTP 上传服务
    /// 支持单文件上传、目录批量上传、异步上传、连接测试
    /// </summary>
    public class FtpUploadService
    {
        private readonly ILogService _logService;
        private FtpConfig _config;
        private readonly object _uploadLock = new object();

        /// <summary>是否正在上传中</summary>
        public bool IsUploading { get; private set; }

        public FtpUploadService(ILogService logService)
        {
            _logService = logService;
        }

        /// <summary>设置 FTP 配置</summary>
        public void SetConfig(FtpConfig config)
        {
            _config = config;
        }

        /// <summary>
        /// 上传单个文件到 FTP 服务器
        /// </summary>
        /// <param name="localPath">本地文件完整路径</param>
        /// <param name="remoteFileName">远程文件名（为 null 则使用本地文件名）</param>
        /// <returns>上传是否成功</returns>
        public bool UploadFile(string localPath, string remoteFileName = null)
        {
            if (_config == null)
            {
                _logService?.Error(LogCategory.FTP, "System", "FTP 配置未设置，无法上传");
                return false;
            }

            // 异步保存可能与本次读取存在竞争，等待文件出现（最多等待 2 秒）
            if (!File.Exists(localPath))
            {
                int retries = 0;
                while (retries < 20 && !File.Exists(localPath))
                {
                    System.Threading.Thread.Sleep(100);
                    retries++;
                }
            }

            if (!File.Exists(localPath))
            {
                _logService?.Error(LogCategory.FTP, "System", "FTP 上传失败: 本地文件不存在 - " + localPath);
                return false;
            }

            if (IsUploading)
            {
                _logService?.Warn(LogCategory.FTP, "System", "FTP 上传进行中，跳过: " + localPath);
                return false;
            }

            lock (_uploadLock)
            {
                IsUploading = true;
            }

            try
            {
                // 确保远程目录存在
                var remoteDir = EnsureRemoteDirectory(_config.RemotePath);

                // 确定远程文件名
                var fileName = remoteFileName ?? Path.GetFileName(localPath);
                var remotePath = remoteDir.TrimEnd('/') + "/" + fileName;

                // 读取本地文件
                var fileBytes = File.ReadAllBytes(localPath);

                // 创建 FTP 请求
                var request = CreateRequest(remotePath, WebRequestMethods.Ftp.UploadFile);
                request.ContentLength = fileBytes.Length;

                // 写入请求流
                using (var requestStream = request.GetRequestStream())
                {
                    requestStream.Write(fileBytes, 0, fileBytes.Length);
                }

                // 获取响应
                using (var response = (FtpWebResponse)request.GetResponse())
                {
                    var status = response.StatusDescription;
                    _logService?.Info(LogCategory.FTP, "System",
                        string.Format("FTP 上传成功: {0} -> {1} ({2})", localPath, remotePath, status));
                }

                return true;
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.FTP, "System",
                    "FTP 上传失败: " + localPath + " - " + ex.Message);
                return false;
            }
            finally
            {
                lock (_uploadLock)
                {
                    IsUploading = false;
                }
            }
        }

        /// <summary>
        /// 批量上传目录中的所有文件到 FTP
        /// </summary>
        /// <param name="localDir">本地目录路径</param>
        /// <param name="remoteSubDir">远程子目录（相对于配置的 RemotePath）</param>
        /// <returns>成功上传的文件数量</returns>
        public int UploadDirectory(string localDir, string remoteSubDir = "")
        {
            if (_config == null)
            {
                _logService?.Error(LogCategory.FTP, "System", "FTP 配置未设置，无法上传");
                return 0;
            }

            if (!Directory.Exists(localDir))
            {
                _logService?.Error(LogCategory.FTP, "System", "FTP 目录上传失败: 本地目录不存在 - " + localDir);
                return 0;
            }

            var files = Directory.GetFiles(localDir);
            var successCount = 0;

            foreach (var file in files)
            {
                if (UploadFile(file))
                    successCount++;
            }

            _logService?.Info(LogCategory.FTP, "System",
                string.Format("FTP 批量上传完成: {0}/{1} 个文件成功", successCount, files.Length));
            return successCount;
        }

        /// <summary>
        /// 异步上传单个文件（通过回调返回结果）
        /// </summary>
        /// <param name="localPath">本地文件路径</param>
        /// <param name="callback">回调函数 (成功与否, 状态信息)</param>
        public void UploadAsync(string localPath, Action<bool, string> callback)
        {
            var capturedPath = localPath;
            var capturedCallback = callback;
            var capturedService = this;

            Task.Run(() =>
            {
                try
                {
                    var success = capturedService.UploadFile(capturedPath);
                    capturedCallback?.Invoke(success, success ? "上传成功" : "上传失败");
                }
                catch (Exception ex)
                {
                    capturedCallback?.Invoke(false, "上传异常: " + ex.Message);
                }
            });
        }

        /// <summary>
        /// 测试 FTP 服务器连接
        /// </summary>
        /// <returns>连接是否成功</returns>
        public bool TestConnection()
        {
            if (_config == null)
            {
                _logService?.Error(LogCategory.FTP, "System", "FTP 配置未设置，无法测试连接");
                return false;
            }

            try
            {
                // 尝试列出远程目录内容
                var request = CreateRequest(_config.RemotePath, WebRequestMethods.Ftp.ListDirectory);
                using (var response = (FtpWebResponse)request.GetResponse())
                {
                    _logService?.Info(LogCategory.FTP, "System",
                        string.Format("FTP 连接测试成功: {0} ({1})",
                            _config.Server, response.StatusDescription));
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logService?.Error(LogCategory.FTP, "System",
                    "FTP 连接测试失败: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 创建 FtpWebRequest 并设置通用属性
        /// </summary>
        private FtpWebRequest CreateRequest(string remotePath, string method)
        {
            var builder = new UriBuilder(_config.Server)
            {
                Port = _config.Port
            };

            // 拼接远程路径
            if (!string.IsNullOrEmpty(remotePath))
            {
                var path = remotePath.StartsWith("/") ? remotePath : "/" + remotePath;
                builder.Path = path;
            }

            var uri = builder.Uri;
            var request = (FtpWebRequest)WebRequest.Create(uri);
            request.Method = method;
            request.Credentials = new NetworkCredential(_config.Username, _config.Password);
            request.EnableSsl = _config.UseSsl;
            request.UsePassive = _config.UsePassive;
            request.KeepAlive = false;
            request.Timeout = _config.TimeoutSeconds * 1000;

            return request;
        }

        /// <summary>
        /// 确保 FTP 远程目录存在，如果不存在则创建
        /// </summary>
        /// <param name="remoteDir">远程目录路径</param>
        /// <returns>远程目录路径</returns>
        private string EnsureRemoteDirectory(string remoteDir)
        {
            if (string.IsNullOrEmpty(remoteDir))
                return "/";

            var dir = remoteDir.TrimEnd('/');

            // 递归创建目录
            var parts = dir.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            var currentPath = "";

            foreach (var part in parts)
            {
                currentPath += "/" + part;
                try
                {
                    var request = CreateRequest(currentPath, WebRequestMethods.Ftp.MakeDirectory);
                    using (var response = (FtpWebResponse)request.GetResponse())
                    {
                        _logService?.Debug(LogCategory.FTP, "System",
                            "FTP 创建目录: " + currentPath);
                    }
                }
                catch (WebException ex)
                {
                    // 550/409 表示目录已存在，这是正常的
                    if (ex.Response is FtpWebResponse ftpResponse &&
                        (ftpResponse.StatusCode == FtpStatusCode.ActionNotTakenFileUnavailable ||
                         ftpResponse.StatusCode == FtpStatusCode.ActionNotTakenFilenameNotAllowed))
                    {
                        // 目录已存在，忽略
                    }
                    else
                    {
                        _logService?.Debug(LogCategory.FTP, "System",
                            "FTP 创建目录 " + currentPath + " 跳过: " + ex.Message);
                    }
                }
                catch (Exception ex)
                {
                    _logService?.Debug(LogCategory.FTP, "System",
                        "FTP 创建目录异常 " + currentPath + ": " + ex.Message);
                }
            }

            return dir;
        }
    }
}