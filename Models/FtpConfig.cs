namespace VisionInspection.Models
{
    /// <summary>
    /// FTP 上传配置
    /// </summary>
    public class FtpConfig
    {
        /// <summary>FTP 服务器地址（含 ftp:// 前缀）</summary>
        public string Server { get; set; } = "ftp://192.168.1.1";

        /// <summary>端口号（默认 21）</summary>
        public int Port { get; set; } = 21;

        /// <summary>用户名</summary>
        public string Username { get; set; } = "admin";

        /// <summary>密码</summary>
        public string Password { get; set; } = "";

        /// <summary>远程路径（如 /VisionResults/）</summary>
        public string RemotePath { get; set; } = "/VisionResults/";

        /// <summary>是否启用自动上传</summary>
        public bool AutoUpload { get; set; } = false;

        /// <summary>自动上传条件：All / OK / NG</summary>
        public string AutoUploadCondition { get; set; } = "All";

        /// <summary>使用被动模式</summary>
        public bool UsePassive { get; set; } = true;

        /// <summary>使用 SSL 加密</summary>
        public bool UseSsl { get; set; } = false;

        /// <summary>超时时间（秒）</summary>
        public int TimeoutSeconds { get; set; } = 30;
    }
}