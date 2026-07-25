using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Net.Sockets;
using System.Threading;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// Modbus 通讯服务实现
    /// 支持 Modbus TCP 和 Modbus RTU 两种模式
    /// 实现 ICommunicationService 接口，可被系统统一管理
    /// </summary>
    public class ModbusService : ICommunicationService, IDisposable
    {
        private readonly ILogService _logService;
        private readonly ModbusConfig _config;

        // TCP 模式
        private TcpClient _tcpClient;
        private NetworkStream _netStream;

        // RTU 模式
        private SerialPort _serialPort;

        // 轮询线程
        private Thread _pollThread;
        private CancellationTokenSource _cts;
        private readonly object _lock = new object();
        private ushort _transactionId;
        private volatile bool _isRunning;

        /// <summary>通讯名称（用于日志和 UI 显示）</summary>
        public string Name
        {
            get
            {
                if (_config.Type == CommunicationType.ModbusTCP)
                    return string.Format("ModbusTCP ({0}:{1})", _config.IpAddress, _config.Port);
                return string.Format("ModbusRTU ({0}:{1})", _config.PortName, _config.BaudRate);
            }
        }

        /// <summary>是否正在运行</summary>
        public bool IsRunning => _isRunning;

        #region 事件

        /// <summary>接收到数据时触发</summary>
        public event Action<string, byte[]> OnDataReceived;

        /// <summary>发送数据时触发</summary>
        public event Action<string, byte[]> OnDataSent;

        /// <summary>状态变更时触发</summary>
        public event Action<bool> OnStatusChanged;

        /// <summary>错误发生时触发</summary>
        public event Action<string> OnError;

        /// <summary>寄存器值更新时触发（key=寄存器名称, value=当前值）</summary>
        public event Action<Dictionary<string, object>> OnRegistersUpdated;

        #endregion

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="logService">日志服务</param>
        /// <param name="config">Modbus 配置</param>
        public ModbusService(ILogService logService, ModbusConfig config)
        {
            _logService = logService;
            _config = config ?? new ModbusConfig();
        }

        #region 启动/停止

        /// <summary>
        /// 启动 Modbus 通讯
        /// </summary>
        public bool Start()
        {
            lock (_lock)
            {
                if (_isRunning)
                    return true;

                try
                {
                    if (_config.Type == CommunicationType.ModbusTCP)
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
                    _cts = new CancellationTokenSource();
                    _pollThread = new Thread(PollLoop)
                    {
                        IsBackground = true,
                        Name = "ModbusPollThread"
                    };
                    _pollThread.Start();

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
        /// 停止 Modbus 通讯
        /// </summary>
        public void Stop()
        {
            lock (_lock)
            {
                _isRunning = false;
                _cts?.Cancel();

                try { _netStream?.Close(); } catch { }
                try { _tcpClient?.Close(); } catch { }
                try { _serialPort?.Close(); } catch { }

                _logService?.Info(LogCategory.TCP, "System", Name + " 已停止");
                OnStatusChanged?.Invoke(false);
            }
        }

        #endregion

        #region 发送

        /// <summary>
        /// 发送字符串数据（自动尝试解析为 HEX 或 ASCII）
        /// </summary>
        public void Send(string data)
        {
            var bytes = ParseHexOrAscii(data);
            if (bytes != null)
                Send(bytes);
        }

        /// <summary>
        /// 发送字节数据
        /// </summary>
        public void Send(byte[] data)
        {
            lock (_lock)
            {
                if (!_isRunning)
                    return;

                try
                {
                    if (_netStream != null)
                    {
                        _netStream.Write(data, 0, data.Length);
                        _netStream.Flush();
                    }
                    else if (_serialPort != null)
                    {
                        _serialPort.Write(data, 0, data.Length);
                    }

                    OnDataSent?.Invoke("Modbus", data);
                }
                catch (Exception ex)
                {
                    OnError?.Invoke("发送失败: " + ex.Message);
                }
            }
        }

        #endregion

        #region Modbus 功能操作

        /// <summary>
        /// 读取保持寄存器（功能码 0x03）
        /// </summary>
        /// <param name="slaveId">从站地址</param>
        /// <param name="startAddr">起始地址</param>
        /// <param name="count">寄存器数量</param>
        /// <param name="values">输出读取到的值</param>
        /// <returns>true 表示读取成功</returns>
        public bool ReadHoldingRegisters(byte slaveId, ushort startAddr, ushort count, out ushort[] values)
        {
            values = null;

            var req = BuildReadRequest(slaveId, 0x03, startAddr, count);
            var resp = SendAndReceive(req);
            if (resp == null)
                return false;

            byte exceptionCode;
            if (ModbusProtocol.IsExceptionResponse(resp, out exceptionCode))
            {
                OnError?.Invoke(string.Format("Modbus 异常码: 0x{0:X2}", exceptionCode));
                return false;
            }

            // 解析响应数据
            int dataIdx = resp.Length >= 8 ? 9 : 3;               // TCP: MBAP(7) + 功能码(1) + 字节数(1)
            int byteCount = resp[dataIdx - 1];                     // RTU: 从站(1) + 功能码(1) + 字节数(1)
            values = new ushort[byteCount / 2];
            for (int i = 0; i < values.Length; i++)
                values[i] = (ushort)((resp[dataIdx + i * 2] << 8) | resp[dataIdx + i * 2 + 1]);

            return true;
        }

        /// <summary>
        /// 写单个保持寄存器（功能码 0x06）
        /// </summary>
        /// <param name="slaveId">从站地址</param>
        /// <param name="addr">寄存器地址</param>
        /// <param name="value">写入值</param>
        /// <returns>true 表示写入成功</returns>
        public bool WriteSingleRegister(byte slaveId, ushort addr, ushort value)
        {
            var req = new byte[8]
            {
                slaveId, 0x06,
                (byte)(addr >> 8), (byte)(addr & 0xFF),
                (byte)(value >> 8), (byte)(value & 0xFF),
                0, 0
            };
            var crc = ModbusProtocol.CalculateCrc(
                new byte[] { slaveId, 0x06, (byte)(addr >> 8), (byte)(addr & 0xFF), (byte)(value >> 8), (byte)(value & 0xFF) });
            req[6] = crc[0];
            req[7] = crc[1];

            var resp = SendAndReceive(req);
            return resp != null;
        }

        #endregion

        #region 内部方法

        /// <summary>
        /// 构建读取请求报文（TCP 或 RTU 格式）
        /// </summary>
        private byte[] BuildReadRequest(byte slaveId, byte funcCode, ushort startAddr, ushort count)
        {
            var pdu = new byte[]
            {
                slaveId,
                funcCode,
                (byte)(startAddr >> 8), (byte)(startAddr & 0xFF),
                (byte)(count >> 8), (byte)(count & 0xFF)
            };

            if (_config.Type == CommunicationType.ModbusTCP)
            {
                _transactionId++;
                ushort len = (ushort)(pdu.Length - 1);             // 单元标识符 + PDU（不含从站地址）的长度
                var mbap = ModbusProtocol.BuildMbapHeader(_transactionId, len, slaveId);
                var adu = new byte[mbap.Length + pdu.Length - 1];   // MBAP + PDU（去掉重复的从站地址）
                Array.Copy(mbap, 0, adu, 0, mbap.Length);
                Array.Copy(pdu, 1, adu, mbap.Length, pdu.Length - 1);
                return adu;
            }

            // RTU: PDU + CRC
            var crc = ModbusProtocol.CalculateCrc(pdu);
            var rtuFrame = new byte[pdu.Length + 2];
            Array.Copy(pdu, 0, rtuFrame, 0, pdu.Length);
            rtuFrame[pdu.Length] = crc[0];
            rtuFrame[pdu.Length + 1] = crc[1];
            return rtuFrame;
        }

        /// <summary>
        /// 发送请求并接收响应
        /// </summary>
        private byte[] SendAndReceive(byte[] request)
        {
            try
            {
                if (_netStream != null)
                {
                    _netStream.Write(request, 0, request.Length);
                    OnDataSent?.Invoke("Modbus", request);

                    var resp = new byte[256];
                    int read = _netStream.Read(resp, 0, resp.Length);
                    var result = new byte[read];
                    Array.Copy(resp, result, read);
                    OnDataReceived?.Invoke("Modbus", result);
                    return result;
                }
                else if (_serialPort != null)
                {
                    _serialPort.Write(request, 0, request.Length);
                    OnDataSent?.Invoke("Modbus", request);

                    // RTU 模式下等待设备响应（3.5 字符时间）
                    Thread.Sleep(50);

                    var resp = new byte[256];
                    int read = _serialPort.Read(resp, 0, resp.Length);
                    var result = new byte[read];
                    Array.Copy(resp, result, read);
                    OnDataReceived?.Invoke("Modbus", result);
                    return result;
                }
            }
            catch (Exception ex)
            {
                _logService?.Warn(LogCategory.TCP, "System", "Modbus通讯异常: " + ex.Message);
            }
            return null;
        }

        /// <summary>
        /// 寄存器轮询循环（后台线程）
        /// </summary>
        private void PollLoop()
        {
            while (_isRunning && !_cts.Token.IsCancellationRequested)
            {
                try
                {
                    if (_config.Registers.Count > 0)
                    {
                        var updates = new Dictionary<string, object>();
                        foreach (var reg in _config.Registers)
                        {
                            // 32 位类型需要读取 2 个寄存器
                            ushort count = (reg.DataType == ModbusDataType.UInt32 ||
                                            reg.DataType == ModbusDataType.Int32 ||
                                            reg.DataType == ModbusDataType.Float32)
                                ? (ushort)2
                                : (ushort)1;

                            ushort[] vals;
                            if (ReadHoldingRegisters(_config.SlaveId, reg.Address, count, out vals) && vals.Length > 0)
                            {
                                var bytes = new List<byte>();
                                foreach (var v in vals)
                                {
                                    bytes.Add((byte)(v >> 8));
                                    bytes.Add((byte)(v & 0xFF));
                                }
                                reg.CurrentValue = ModbusProtocol.DecodeRegisterValue(bytes.ToArray(), reg.DataType);
                                updates[reg.Name] = reg.CurrentValue;
                            }
                        }

                        if (updates.Count > 0)
                            OnRegistersUpdated?.Invoke(updates);
                    }
                }
                catch
                {
                    // 轮询异常不中断循环
                }

                Thread.Sleep(_config.PollingIntervalMs);
            }
        }

        /// <summary>
        /// 尝试将输入字符串解析为 HEX 或 ASCII
        /// </summary>
        private byte[] ParseHexOrAscii(string data)
        {
            if (string.IsNullOrEmpty(data))
                return null;

            data = data.Replace(" ", "");
            try
            {
                return HexToBytes(data);
            }
            catch
            {
                return System.Text.Encoding.ASCII.GetBytes(data);
            }
        }

        /// <summary>
        /// HEX 字符串转字节数组
        /// </summary>
        private byte[] HexToBytes(string hex)
        {
            if (hex.Length % 2 != 0)
                throw new FormatException("Hex length must be even");

            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            Stop();
            _cts?.Dispose();
        }

        #endregion
    }
}