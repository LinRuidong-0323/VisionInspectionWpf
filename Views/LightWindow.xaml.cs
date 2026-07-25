using System;
using System.Collections.ObjectModel;
using System.IO.Ports;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VisionInspection.Models;
using VisionInspection.Services;
using VisionInspection.Utils;

namespace VisionInspection.Views
{
    /// <summary>
    /// 光源控制器配置窗口
    /// 支持串口和 TCP 两种通讯模式，8 通道亮度控制，命令模板编辑
    /// </summary>
    public partial class LightWindow : Window
    {
        private LightService _service;
        private LightConfig _config;
        private ObservableCollection<CommLogRow> _logRows = new ObservableCollection<CommLogRow>();
        private bool _suppressSliderEvent;

        // 8 个滑条和标签的映射（通过 Tag 或名称查找）
        // Tag 用于区分通道索引

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="service">光源通讯服务实例</param>
        /// <param name="config">光源配置</param>
        public LightWindow(LightService service, LightConfig config)
        {
            InitializeComponent();

            _service = service;
            _config = config ?? new LightConfig();

            GridLog.ItemsSource = _logRows;

            // 从配置加载 UI
            LoadConfigToUi();

            // 填充串口列表
            RefreshPortList();

            // 绑定通讯事件
            BindServiceEvents();
        }

        #region 配置加载

        /// <summary>
        /// 将 LightConfig 加载到 UI 控件
        /// </summary>
        private void LoadConfigToUi()
        {
            // 通讯模式
            if (_config.CommType == CommunicationType.TCPServer)
            {
                CmbMode.SelectedIndex = 1;
                PanelTcp.Visibility = Visibility.Visible;
                PanelSerial.Visibility = Visibility.Collapsed;
            }
            else
            {
                CmbMode.SelectedIndex = 0;
                PanelTcp.Visibility = Visibility.Collapsed;
                PanelSerial.Visibility = Visibility.Visible;
            }

            // 串口参数
            CmbPort.Text = _config.PortName;
            SelectBaudRate(_config.BaudRate);
            SelectDataBits(_config.DataBits);
            SelectStopBits(_config.StopBits);
            SelectParity(_config.Parity);

            // TCP 参数
            TxtIp.Text = _config.IpAddress;
            TxtPort.Text = _config.Port.ToString();

            // 超时
            TxtTimeout.Text = _config.TimeoutMs.ToString();

            // 命令模板
            TxtCmdTemplate.Text = _config.CommandTemplate;
            UpdateTemplateHint();

            // 通道数据加载到滑条和标签
            _suppressSliderEvent = true;
            for (int i = 0; i < _config.Channels.Count && i < 8; i++)
            {
                var ch = _config.Channels[i];
                SetChannelNameText(i + 1, ch.Name);
                SetSliderValue(i + 1, ch.Value);
            }
            _suppressSliderEvent = false;

            // 如果通道数 > 4，展开 5-8 通道面板
            if (_config.Channels.Count > 4)
            {
                GridCh5to8.Visibility = Visibility.Visible;
                BtnToggleMore.Content = "▲ 隐藏5-8通道";
            }
        }

        /// <summary>
        /// 从 UI 控件回写配置到 LightConfig
        /// </summary>
        private void SaveUiToConfig()
        {
            _config.CommType = CmbMode.SelectedIndex == 1
                ? CommunicationType.TCPServer
                : CommunicationType.SerialPort;

            _config.PortName = CmbPort.Text;
            _config.BaudRate = GetSelectedBaudRate();
            _config.DataBits = GetSelectedDataBits();
            _config.StopBits = GetSelectedStopBits();
            _config.Parity = GetSelectedParity();

            _config.IpAddress = TxtIp.Text;
            int port;
            int.TryParse(TxtPort.Text, out port);
            _config.Port = port;

            int timeout;
            int.TryParse(TxtTimeout.Text, out timeout);
            if (timeout > 0) _config.TimeoutMs = timeout;

            _config.CommandTemplate = TxtCmdTemplate.Text;

            // 同步通道数据
            for (int i = 0; i < _config.Channels.Count && i < 8; i++)
            {
                _config.Channels[i].Value = GetSliderValue(i + 1);
            }
        }

        #endregion

        #region 控件选择辅助

        private void SelectBaudRate(int baud)
        {
            for (int i = 0; i < CmbBaud.Items.Count; i++)
            {
                var item = CmbBaud.Items[i] as ComboBoxItem;
                if (item != null && item.Content.ToString() == baud.ToString())
                {
                    CmbBaud.SelectedIndex = i;
                    return;
                }
            }
        }

        private int GetSelectedBaudRate()
        {
            var item = CmbBaud.SelectedItem as ComboBoxItem;
            if (item != null)
            {
                int val;
                int.TryParse(item.Content.ToString(), out val);
                return val;
            }
            return 9600;
        }

        private void SelectDataBits(int bits)
        {
            for (int i = 0; i < CmbDataBits.Items.Count; i++)
            {
                var item = CmbDataBits.Items[i] as ComboBoxItem;
                if (item != null && item.Content.ToString() == bits.ToString())
                {
                    CmbDataBits.SelectedIndex = i;
                    return;
                }
            }
        }

        private int GetSelectedDataBits()
        {
            var item = CmbDataBits.SelectedItem as ComboBoxItem;
            if (item != null)
            {
                int val;
                int.TryParse(item.Content.ToString(), out val);
                return val;
            }
            return 8;
        }

        private void SelectStopBits(StopBits stopBits)
        {
            if (stopBits == StopBits.OnePointFive)
                CmbStopBits.SelectedIndex = 1;
            else if (stopBits == StopBits.Two)
                CmbStopBits.SelectedIndex = 2;
            else
                CmbStopBits.SelectedIndex = 0;
        }

        private StopBits GetSelectedStopBits()
        {
            var content = (CmbStopBits.SelectedItem as ComboBoxItem)?.Content?.ToString();
            if (content == "1.5") return StopBits.OnePointFive;
            if (content == "2") return StopBits.Two;
            return StopBits.One;
        }

        private void SelectParity(Parity parity)
        {
            if (parity == Parity.Odd)
                CmbParity.SelectedIndex = 1;
            else if (parity == Parity.Even)
                CmbParity.SelectedIndex = 2;
            else
                CmbParity.SelectedIndex = 0;
        }

        private Parity GetSelectedParity()
        {
            var content = (CmbParity.SelectedItem as ComboBoxItem)?.Content?.ToString();
            if (content == "Odd") return Parity.Odd;
            if (content == "Even") return Parity.Even;
            return Parity.None;
        }

        #endregion

        #region 滑块访问

        private Slider GetSliderByIndex(int index)
        {
            switch (index)
            {
                case 1: return SldCh1;
                case 2: return SldCh2;
                case 3: return SldCh3;
                case 4: return SldCh4;
                case 5: return SldCh5;
                case 6: return SldCh6;
                case 7: return SldCh7;
                case 8: return SldCh8;
                default: return null;
            }
        }

        private TextBlock GetValueTextByIndex(int index)
        {
            switch (index)
            {
                case 1: return TxtCh1Val;
                case 2: return TxtCh2Val;
                case 3: return TxtCh3Val;
                case 4: return TxtCh4Val;
                case 5: return TxtCh5Val;
                case 6: return TxtCh6Val;
                case 7: return TxtCh7Val;
                case 8: return TxtCh8Val;
                default: return null;
            }
        }

        private TextBlock GetNameTextByIndex(int index)
        {
            switch (index)
            {
                case 1: return TxtCh1Name;
                case 2: return TxtCh2Name;
                case 3: return TxtCh3Name;
                case 4: return TxtCh4Name;
                case 5: return TxtCh5Name;
                case 6: return TxtCh6Name;
                case 7: return TxtCh7Name;
                case 8: return TxtCh8Name;
                default: return null;
            }
        }

        private void SetSliderValue(int index, int value)
        {
            var slider = GetSliderByIndex(index);
            if (slider != null)
            {
                slider.Value = value;
                UpdateChannelValueText(index, value);
            }
        }

        private int GetSliderValue(int index)
        {
            var slider = GetSliderByIndex(index);
            if (slider != null)
                return (int)slider.Value;
            return 0;
        }

        private void SetChannelNameText(int index, string name)
        {
            var txt = GetNameTextByIndex(index);
            if (txt != null)
                txt.Text = name;
        }

        private void UpdateChannelValueText(int index, int value)
        {
            var txt = GetValueTextByIndex(index);
            if (txt != null)
                txt.Text = value.ToString();
        }

        #endregion

        #region 事件绑定

        /// <summary>
        /// 绑定通讯服务事件
        /// </summary>
        private void BindServiceEvents()
        {
            if (_service == null) return;

            _service.OnDataReceived += (id, data) =>
                Dispatcher.BeginInvoke(new Action(() => AddLogRow("RECV", data)));

            _service.OnDataSent += (id, data) =>
                Dispatcher.BeginInvoke(new Action(() => AddLogRow("SEND", data)));

            _service.OnStatusChanged += running =>
                Dispatcher.BeginInvoke(new Action(() => UpdateButtonStates(running)));

            _service.OnError += msg =>
                Dispatcher.BeginInvoke(new Action(() =>
                    AppendDetailLog("ERROR: " + msg)));

            _service.OnChannelChanged += (ch, val) =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _suppressSliderEvent = true;
                    SetSliderValue(ch, val);
                    _suppressSliderEvent = false;
                }));
        }

        /// <summary>
        /// 解绑通讯服务事件
        /// </summary>
        #endregion

        #region 日志

        private void AddLogRow(string direction, byte[] data)
        {
            string hex = ByteFormatHelper.BytesToHexString(data);
            string ascii = ByteFormatHelper.BytesToReadableAscii(data);
            _logRows.Insert(0, new CommLogRow
            {
                Time = DateTime.Now.ToString("HH:mm:ss.fff"),
                Direction = direction,
                Hex = hex,
                Ascii = ascii
            });
            while (_logRows.Count > 500) _logRows.RemoveAt(_logRows.Count - 1);
            AppendDetailLog(string.Format("{0}: {1}", direction, hex));
        }

        private void AppendDetailLog(string msg)
        {
            TxtDetailLog.AppendText(
                string.Format("[{0:HH:mm:ss.fff}] {1}\n", DateTime.Now, msg));
            TxtDetailLog.ScrollToEnd();
        }

        #endregion

        #region UI 事件

        /// <summary>
        /// 通讯模式切换
        /// </summary>
        private void CmbMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (PanelTcp == null || PanelSerial == null) return;

            if (CmbMode.SelectedIndex == 1)
            {
                PanelSerial.Visibility = Visibility.Collapsed;
                PanelTcp.Visibility = Visibility.Visible;
            }
            else
            {
                PanelSerial.Visibility = Visibility.Visible;
                PanelTcp.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 刷新串口列表
        /// </summary>
        private void BtnRefreshPorts_Click(object sender, RoutedEventArgs e)
        {
            RefreshPortList();
        }

        private void RefreshPortList()
        {
            string currentSelection = CmbPort.Text;
            CmbPort.Items.Clear();
            foreach (string name in SerialPort.GetPortNames())
                CmbPort.Items.Add(name);
            if (CmbPort.Items.Count > 0)
            {
                if (!string.IsNullOrEmpty(currentSelection) && CmbPort.Items.Contains(currentSelection))
                    CmbPort.SelectedItem = currentSelection;
                else
                    CmbPort.SelectedIndex = 0;
            }
        }

        /// <summary>
        /// 启动按钮
        /// </summary>
        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            // 停止旧连接
            _service?.Stop();

            // 保存 UI 到配置（修改 config 对象本身，与 ModbusWindow 模式一致）
            SaveUiToConfig();

            // 直接重启 service（service 持有同一个 config 引用）
            _service.Start();
        }

        /// <summary>
        /// 停止按钮
        /// </summary>
        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _service?.Stop();
        }

        /// <summary>
        /// 更新按钮启用状态
        /// </summary>
        private void UpdateButtonStates(bool running)
        {
            BtnStart.IsEnabled = !running;
            BtnStop.IsEnabled = running;
        }

        /// <summary>
        /// 滑块值变化 -> 发送通道设置指令
        /// </summary>
        private void Slider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressSliderEvent) return;

            var slider = sender as Slider;
            if (slider == null) return;

            int channelIndex;
            if (!int.TryParse(slider.Tag?.ToString(), out channelIndex))
                return;

            int value = (int)slider.Value;
            UpdateChannelValueText(channelIndex, value);

            // 发送设置指令
            if (_service != null && _service.IsRunning)
            {
                _service.SetChannel(channelIndex, value);
            }
        }

        /// <summary>
        /// 命令模板文本变化，更新提示
        /// </summary>
        private void TxtCmdTemplate_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateTemplateHint();
        }

        private void UpdateTemplateHint()
        {
            if (TxtCmdTemplate == null || TxtTemplateHint == null) return;
            TxtTemplateHint.Text = "当前模板: " + TxtCmdTemplate.Text;
        }

        /// <summary>
        /// 加载默认值
        /// </summary>
        private void BtnLoadDefaults_Click(object sender, RoutedEventArgs e)
        {
            if (_service != null && _service.IsRunning)
            {
                _service.LoadDefaults();
            }
            else
            {
                // 离线模式：仅更新滑条
                _suppressSliderEvent = true;
                for (int i = 0; _config != null && i < _config.Channels.Count && i < 8; i++)
                {
                    SetSliderValue(i + 1, _config.Channels[i].DefaultValue);
                }
                _suppressSliderEvent = false;
                AppendDetailLog("INFO: 已加载默认亮度值（离线模式）");
            }
        }

        /// <summary>
        /// 全部点亮
        /// </summary>
        private void BtnAllOn_Click(object sender, RoutedEventArgs e)
        {
            _suppressSliderEvent = true;
            for (int i = 1; i <= 8; i++)
                SetSliderValue(i, 255);
            _suppressSliderEvent = false;

            if (_service != null && _service.IsRunning)
            {
                _service.SetAllChannels(255);
            }
        }

        /// <summary>
        /// 全部熄灭
        /// </summary>
        private void BtnAllOff_Click(object sender, RoutedEventArgs e)
        {
            _suppressSliderEvent = true;
            for (int i = 1; i <= 8; i++)
                SetSliderValue(i, 0);
            _suppressSliderEvent = false;

            if (_service != null && _service.IsRunning)
            {
                _service.SetAllChannels(0);
            }
        }

        /// <summary>
        /// 发送自定义指令按钮
        /// </summary>
        private void BtnSendCmd_Click(object sender, RoutedEventArgs e)
        {
            if (_service == null || !_service.IsRunning)
            {
                AppendDetailLog("WARN: 通讯未启动，无法发送指令");
                return;
            }

            // 使用模板构建一个示例指令（通道1，值128）
            string cmd = TxtCmdTemplate.Text;
            if (string.IsNullOrEmpty(cmd))
            {
                AppendDetailLog("WARN: 命令模板为空");
                return;
            }

            _service.Send(cmd);
            AppendDetailLog("INFO: 已发送自定义指令");
        }

        /// <summary>
        /// 切换 5-8 通道显示/隐藏
        /// </summary>
        private void BtnToggleMore_Click(object sender, RoutedEventArgs e)
        {
            if (GridCh5to8.Visibility == Visibility.Visible)
            {
                GridCh5to8.Visibility = Visibility.Collapsed;
                BtnToggleMore.Content = "▼ 显示5-8通道";
            }
            else
            {
                GridCh5to8.Visibility = Visibility.Visible;
                BtnToggleMore.Content = "▲ 隐藏5-8通道";
            }
        }

        /// <summary>
        /// 清空通讯日志
        /// </summary>
        private void BtnClearLog_Click(object sender, RoutedEventArgs e)
        {
            _logRows.Clear();
            TxtDetailLog.Clear();
        }

        /// <summary>
        /// 窗口关闭时停止服务
        /// </summary>
        private void Window_Closed(object sender, EventArgs e)
        {
            // 事件绑定随窗口生命周期自动释放，无需手动解绑
        }

        #endregion
    }
}