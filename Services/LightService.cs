using System;
using System.IO.Ports;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// 通用光源控制器通讯服务
    /// 支持串口和 TCP 两种通讯方式，通过命令模板控制多通道光源亮度
    /// 实现 ICommunicationService 接口，可被系统统一管理
    /// </summary>
    public class LightService : ICommunicationService, IDisposable
    {
        private readonly ILogService _logService;
        private readonly LightConfig _config;

        // TCP 模式
        private TcpClient _tcpClient;
        private NetworkStream _netStream;

        // 串口模式
        private SerialPort _serialPort;

        private readonly object _lock = new object();
        private volatile bool _isRunning;

        /// <summary>通讯名称（用于日志和 UI 显示）</summary>
        public string Name
        {
            get
            {
                if (_config.CommType == CommunicationType.TCPServer)
                    return string.Format("光源-TCP ({0}:{1})", _config.IpAddress, _config.Port);
                return string.Format("光源-串口 ({0}:{1})", _config.PortName, _config.BaudRate);
            }
        }

        /// <summary>是否正在运行</summary>
        public bool IsRunning { get { return _isRunning; } }

        #region 事件

        /// <summary>接收到数据时触发</summary>
        public event Action<string, byte[]> OnDataReceived;

        /// <summary>发送数据时触发</summary>
        public event Action<string, byte[]> OnDataSent;

        /// <summary>状态变更时触发</summary>
        public event Action<bool> OnStatusChanged;

        /// <summary>错误发生时触发</summary>
        public event Action<string> OnError;

        /// <summary>通道亮度变化时触发（通道索引, 亮度值）</summary>
        public event Action<int, int> OnChannelChanged;

        #endregion

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="logService">日志服务</param>
        /// <param name="config">光源配置</param>
        public LightService(ILogService logService, LightConfig config)
        {
            _logService = logService;
            _config = config ?? new LightConfig();
        }

        #region 启动/停止

        /// <summary>
        /// 启动光源通讯
        /// </summary>
        public bool Start()
        {
            lock (_lock)
            {
                if (_isRunning)
                    return true;

                try
                {
                    if (_config.CommType == CommunicationType.TCPServer)
                    {
                        _tcpClient = new TcpClient();
                        _tcpClient.Connect(_config.IpAddress, _config.Port);
                        _netStream = _tcpClient.GetStream();
                        _tcpClient.ReceiveTimeout = _config.TimeoutMs;
                        _tcpClient.SendTimeout = _config.TimeoutMs;
                    }
                    else
                    {
                        _serialPort = new SerialPort(
                            _config.PortName,
                            _config.BaudRate,
                            _config.Parity,
                            _config.DataBits,
                            _config.StopBits);
                        _serialPort.ReadTimeout = _config.TimeoutMs;
                        _serialPort.WriteTimeout = _config.TimeoutMs;
                        _serialPort.Open();
                    }

                    _isRunning = true;
                    _logService?.Info(LogCategory.TCP, "System", Name + " 已启动");
                    OnStatusChanged?.Invoke(true);
                    return true;
                }
                catch (Exception ex)
                {
                    _logService?.Error(LogCategory.TCP, "System", Name + " 启动失败: " + ex.Message);
                    OnError?.Invoke(ex.Message);
                    return false;
                }
            }
        }

        /// <summary>
        /// 停止光源通讯
        /// </summary>
        public void Stop()
        {
            lock (_lock)
            {
                _isRunning = false;

                try { _netStream?.Close(); } catch { }
                try { _tcpClient?.Close(); } catch { }
                try
                {
                    if (_serialPort != null && _serialPort.IsOpen)
                        _serialPort.Close();
                }
                catch { }

                _logService?.Info(LogCategory.TCP, "System", Name + " 已停止");
                OnStatusChanged?.Invoke(false);
            }
        }

        #endregion

        #region 发送（ICommunicationService 接口）

        /// <summary>
        /// 发送字符串数据
        /// </summary>
        public void Send(string data)
        {
            if (string.IsNullOrEmpty(data)) return;
            byte[] bytes = Encoding.ASCII.GetBytes(data);
            Send(bytes);
        }

        /// <summary>
        /// 发送字节数据
        /// </summary>
        public void Send(byte[] data)
        {
            lock (_lock)
            {
                if (!_isRunning || data == null)
                    return;

                try
                {
                    if (_netStream != null)
                    {
                        _netStream.Write(data, 0, data.Length);
                        _netStream.Flush();
                    }
                    else if (_serialPort != null && _serialPort.IsOpen)
                    {
                        _serialPort.Write(data, 0, data.Length);
                    }

                    OnDataSent?.Invoke("SEND", data);
                }
                catch (Exception ex)
                {
                    OnError?.Invoke("发送失败: " + ex.Message);
                }
            }
        }

        #endregion

        #region 光源控制方法

        /// <summary>
        /// 设置单个通道亮度
        /// </summary>
        /// <param name="channelIndex">通道索引（1-based）</param>
        /// <param name="value">亮度值（0-255）</param>
        /// <returns>true 表示发送成功</returns>
        public bool SetChannel(int channelIndex, int value)
        {
            if (channelIndex < 1 || channelIndex > _config.Channels.Count)
            {
                OnError?.Invoke(string.Format("通道索引越界: {0}（有效范围 1-{1}）", channelIndex, _config.Channels.Count));
                return false;
            }

            // 限制值为 0-255
            if (value < 0) value = 0;
            if (value > 255) value = 255;

            string cmd = BuildCommand(channelIndex, value);
            if (string.IsNullOrEmpty(cmd))
            {
                OnError?.Invoke("命令模板为空，无法生成指令");
                return false;
            }

            try
            {
                Send(cmd);

                // 尝试读取响应（如果有配置响应格式）
                if (!string.IsNullOrEmpty(_config.ResponseFormat))
                {
                    byte[] resp = ReadResponse();
                    if (resp != null)
                        OnDataReceived?.Invoke("RECV", resp);
                }

                // 更新通道值
                _config.Channels[channelIndex - 1].Value = value;
                OnChannelChanged?.Invoke(channelIndex, value);
                return true;
            }
            catch (Exception ex)
            {
                OnError?.Invoke("发送通道指令失败: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 设置所有通道亮度为统一值
        /// </summary>
        /// <param name="value">亮度值（0-255）</param>
        public void SetAllChannels(int value)
        {
            if (value < 0) value = 0;
            if (value > 255) value = 255;

            for (int i = 0; i < _config.Channels.Count; i++)
            {
                SetChannel(i + 1, value);
            }
        }

        /// <summary>
        /// 加载各通道的默认亮度值
        /// </summary>
        public void LoadDefaults()
        {
            for (int i = 0; i < _config.Channels.Count; i++)
            {
                SetChannel(i + 1, _config.Channels[i].DefaultValue);
            }
        }

        #endregion

        #region 命令模板解析

        /// <summary>
        /// 从命令模板构建最终发送的指令字符串
        /// 支持的占位符：
        ///   {ch}        — 通道索引（1-based，原样替换）
        ///   {val}       — 亮度值（原样替换，不格式化）
        ///   {val:000}   — 亮度值，十进制补零到指定位数（示例：255 → "255", 8 → "008"）
        ///   {val:H00}   — 亮度值，十六进制大写补零（示例：255 → "FF", 8 → "08"）
        /// </summary>
        /// <param name="channelIndex">通道索引</param>
        /// <param name="value">亮度值</param>
        /// <returns>构建好的指令字符串</returns>
        private string BuildCommand(int channelIndex, int value)
        {
            string template = _config.CommandTemplate;
            if (string.IsNullOrEmpty(template))
                return string.Empty;

            string result = template;

            // 替换通道索引
            result = result.Replace("{ch}", channelIndex.ToString());

            // 替换格式化亮度值：{val:格式说明符}
            // 支持 {val:000}（十进制补零）和 {val:H00}（十六进制补零）
            result = Regex.Replace(result, @"\{val:(\d+)\}", match =>
            {
                int width = int.Parse(match.Groups[1].Value);
                return value.ToString(new string('0', width));
            });

            result = Regex.Replace(result, @"\{val:H(\d+)\}", match =>
            {
                int width = int.Parse(match.Groups[1].Value);
                return value.ToString("X" + width);
            });

            // 替换未格式化的亮度值
            result = result.Replace("{val}", value.ToString());

            // 将字符串中的转义字符序列（如 \r\n）转换为实际的控制字符
            result = UnescapeString(result);

            return result;
        }

        /// <summary>
        /// 将字符串中的 \\r, \\n 等转义序列转换为实际的控制字符
        /// </summary>
        private string UnescapeString(string input)
        {
            if (string.IsNullOrEmpty(input))
                return input;

            // 使用 Regex.Unescape 处理标准转义符
            // 但需要先保护已有的反斜杠
            return Regex.Unescape(input);
        }

        #endregion

        #region 接收

        /// <summary>
        /// 读取响应数据（用于校验）
        /// </summary>
        private byte[] ReadResponse()
        {
            try
            {
                byte[] buffer = new byte[256];
                int read = 0;

                if (_netStream != null && _netStream.DataAvailable)
                {
                    read = _netStream.Read(buffer, 0, buffer.Length);
                }
                else if (_serialPort != null && _serialPort.IsOpen && _serialPort.BytesToRead > 0)
                {
                    read = _serialPort.Read(buffer, 0, buffer.Length);
                }

                if (read > 0)
                {
                    byte[] result = new byte[read];
                    Array.Copy(buffer, result, read);
                    return result;
                }
            }
            catch
            {
                // 读取响应失败不中断主流程
            }
            return null;
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            Stop();
            _tcpClient?.Dispose();
            _netStream?.Dispose();
            _serialPort?.Dispose();
        }

        #endregion
    }
}