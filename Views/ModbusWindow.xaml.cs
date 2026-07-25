using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using VisionInspection.Models;
using VisionInspection.Services;

namespace VisionInspection.Views
{
    /// <summary>
    /// Modbus 配置窗口
    /// 支持 TCP 和 RTU 模式的参数配置、寄存器管理、通讯日志显示
    /// </summary>
    public partial class ModbusWindow : Window
    {
        private ModbusService _service;
        private ModbusConfig _config;
        private ObservableCollection<ModbusRegister> _registers;

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="service">Modbus 通讯服务实例</param>
        /// <param name="config">Modbus 配置</param>
        public ModbusWindow(ModbusService service, ModbusConfig config)
        {
            InitializeComponent();

            _service = service;
            _config = config;
            _registers = new ObservableCollection<ModbusRegister>(_config.Registers);
            GridRegisters.ItemsSource = _registers;

            // 根据配置类型初始化 UI
            if (_config.Type == CommunicationType.ModbusTCP)
            {
                CmbMode.SelectedIndex = 0;
                TxtIp.Text = _config.IpAddress;
                TxtPort.Text = _config.Port.ToString();
            }
            else
            {
                CmbMode.SelectedIndex = 1;
                PanelTcp.Visibility = Visibility.Collapsed;
                PanelRtu.Visibility = Visibility.Visible;
                CmbPort.Text = _config.PortName;
            }

            TxtSlaveId.Text = _config.SlaveId.ToString();
            TxtInterval.Text = _config.PollingIntervalMs.ToString();

            // 通讯事件绑定（线程安全，通过 Dispatcher 回到 UI 线程）
            _service.OnDataReceived += (id, data) =>
                Dispatcher.BeginInvoke(new Action(() => AppendHexLog("RX", data)));
            _service.OnDataSent += (id, data) =>
                Dispatcher.BeginInvoke(new Action(() => AppendHexLog("TX", data)));
            _service.OnError += msg =>
                Dispatcher.BeginInvoke(new Action(() => AppendLog("ERROR: " + msg)));

            // 寄存器更新事件（更新 DataGrid 中的 CurrentValue）
            _service.OnRegistersUpdated += updates =>
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    foreach (var reg in _registers)
                    {
                        if (updates.ContainsKey(reg.Name))
                            reg.CurrentValue = updates[reg.Name];
                    }
                    GridRegisters.Items.Refresh();
                }));

            // 填充可用串口列表
            foreach (var port in System.IO.Ports.SerialPort.GetPortNames())
                CmbPort.Items.Add(port);
        }

        /// <summary>
        /// 模式切换（TCP / RTU）
        /// </summary>
        private void CmbMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbMode.SelectedIndex == 0)
            {
                PanelTcp.Visibility = Visibility.Visible;
                PanelRtu.Visibility = Visibility.Collapsed;
            }
            else
            {
                PanelTcp.Visibility = Visibility.Collapsed;
                PanelRtu.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// 启动按钮：从 UI 读取配置，保存到 config，然后启动通讯
        /// </summary>
        private void BtnStart_Click(object sender, RoutedEventArgs e)
        {
            // 从 UI 读取配置
            _config.Type = CmbMode.SelectedIndex == 0
                ? CommunicationType.ModbusTCP
                : CommunicationType.ModbusRTU;

            _config.IpAddress = TxtIp.Text;

            int port;
            int.TryParse(TxtPort.Text, out port);
            _config.Port = port;

            _config.PortName = CmbPort.Text;

            byte slaveId;
            byte.TryParse(TxtSlaveId.Text, out slaveId);
            _config.SlaveId = slaveId;

            int interval;
            int.TryParse(TxtInterval.Text, out interval);
            _config.PollingIntervalMs = interval;

            // 同步寄存器列表
            _config.Registers = new System.Collections.Generic.List<ModbusRegister>(_registers);

            // 启动通讯
            _service.Start();
        }

        /// <summary>
        /// 停止按钮
        /// </summary>
        private void BtnStop_Click(object sender, RoutedEventArgs e)
        {
            _service.Stop();
        }

        /// <summary>
        /// 追加 HEX 格式的通讯日志
        /// </summary>
        private void AppendHexLog(string dir, byte[] data)
        {
            string hex = BitConverter.ToString(data).Replace("-", " ");
            TxtLog.AppendText(string.Format("[{0:HH:mm:ss}] {1}: {2}\n", DateTime.Now, dir, hex));
            TxtLog.ScrollToEnd();
        }

        /// <summary>
        /// 追加普通文本日志
        /// </summary>
        private void AppendLog(string msg)
        {
            TxtLog.AppendText(string.Format("[{0:HH:mm:ss}] {1}\n", DateTime.Now, msg));
            TxtLog.ScrollToEnd();
        }
    }
}