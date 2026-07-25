using System;
using System.Windows;
using VisionInspection.Models;
using VisionInspection.Services;

namespace VisionInspection.Views
{
    /// <summary>
    /// FTP 上传配置窗口
    /// </summary>
    public partial class FtpWindow : Window
    {
        private readonly FtpUploadService _ftpService;
        private readonly FtpConfig _config;

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="ftpService">FTP 上传服务实例</param>
        /// <param name="config">FTP 配置</param>
        public FtpWindow(FtpUploadService ftpService, FtpConfig config)
        {
            InitializeComponent();
            _ftpService = ftpService;
            _config = config ?? new FtpConfig();
            LoadCurrentConfig();
        }

        /// <summary>
        /// 从配置对象加载 UI
        /// </summary>
        private void LoadCurrentConfig()
        {
            TxtServer.Text = _config.Server ?? "ftp://192.168.1.1";

            int port = _config.Port;
            if (port <= 0) port = 21;
            TxtPort.Text = port.ToString();

            TxtUsername.Text = _config.Username ?? "admin";
            TxtPassword.Password = _config.Password ?? "";
            TxtRemotePath.Text = _config.RemotePath ?? "/VisionResults/";

            ChkPassive.IsChecked = _config.UsePassive;
            ChkSsl.IsChecked = _config.UseSsl;

            int timeout = _config.TimeoutSeconds;
            if (timeout <= 0) timeout = 30;
            TxtTimeout.Text = timeout.ToString();

            ChkAutoUpload.IsChecked = _config.AutoUpload;

            // 自动上传条件
            var cond = _config.AutoUploadCondition ?? "All";
            if (cond == "OK")
                CmbCondition.SelectedIndex = 1;
            else if (cond == "NG")
                CmbCondition.SelectedIndex = 2;
            else
                CmbCondition.SelectedIndex = 0;
        }

        /// <summary>
        /// 从 UI 控件读取并构建 FtpConfig
        /// </summary>
        private FtpConfig BuildConfig()
        {
            var cfg = new FtpConfig();

            cfg.Server = TxtServer.Text?.Trim() ?? "ftp://192.168.1.1";

            int port;
            int.TryParse(TxtPort.Text, out port);
            cfg.Port = port > 0 ? port : 21;

            cfg.Username = TxtUsername.Text?.Trim() ?? "admin";
            cfg.Password = TxtPassword.Password ?? "";
            cfg.RemotePath = TxtRemotePath.Text?.Trim() ?? "/VisionResults/";

            cfg.UsePassive = ChkPassive.IsChecked == true;
            cfg.UseSsl = ChkSsl.IsChecked == true;

            int timeout;
            int.TryParse(TxtTimeout.Text, out timeout);
            cfg.TimeoutSeconds = timeout > 0 ? timeout : 30;

            cfg.AutoUpload = ChkAutoUpload.IsChecked == true;

            // 自动上传条件
            if (CmbCondition.SelectedIndex == 1)
                cfg.AutoUploadCondition = "OK";
            else if (CmbCondition.SelectedIndex == 2)
                cfg.AutoUploadCondition = "NG";
            else
                cfg.AutoUploadCondition = "All";

            return cfg;
        }

        /// <summary>
        /// 测试连接按钮
        /// </summary>
        private void BtnTestConnection_Click(object sender, RoutedEventArgs e)
        {
            var tempConfig = BuildConfig();
            _ftpService.SetConfig(tempConfig);

            TxtTestResult.Text = "正在测试连接...";
            TxtTestResult.Foreground = System.Windows.Media.Brushes.Gray;

            // 在后台线程测试连接，避免阻塞 UI
            System.Threading.Tasks.Task.Run(() =>
            {
                var result = _ftpService.TestConnection();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (result)
                    {
                        TxtTestResult.Text = "连接成功!";
                        TxtTestResult.Foreground = System.Windows.Media.Brushes.Green;
                    }
                    else
                    {
                        TxtTestResult.Text = "连接失败";
                        TxtTestResult.Foreground = System.Windows.Media.Brushes.Red;
                    }
                }));
            });
        }

        /// <summary>
        /// 保存按钮
        /// </summary>
        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            var cfg = BuildConfig();

            // 将新配置写入原 FtpConfig 对象
            _config.Server = cfg.Server;
            _config.Port = cfg.Port;
            _config.Username = cfg.Username;
            _config.Password = cfg.Password;
            _config.RemotePath = cfg.RemotePath;
            _config.UsePassive = cfg.UsePassive;
            _config.UseSsl = cfg.UseSsl;
            _config.TimeoutSeconds = cfg.TimeoutSeconds;
            _config.AutoUpload = cfg.AutoUpload;
            _config.AutoUploadCondition = cfg.AutoUploadCondition;

            // 应用配置到服务
            _ftpService.SetConfig(_config);

            this.DialogResult = true;
            this.Close();
        }

        /// <summary>
        /// 取消按钮
        /// </summary>
        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            this.DialogResult = false;
            this.Close();
        }
    }
}