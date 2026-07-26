using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Net.Sockets;
using System.Threading;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// Modbus TCP/RTU 通讯服务。所有请求响应事务由同一把锁串行化，避免轮询与业务写入交叉读取响应帧。
    /// </summary>
    public class ModbusService : ICommunicationService, IDisposable
    {
        private readonly ILogService _logService;
        private readonly ModbusConfig _config;
        private readonly object _lock = new object();
        private TcpClient _tcpClient;
        private NetworkStream _netStream;
        private SerialPort _serialPort;
        private Thread _pollThread;
        private CancellationTokenSource _cts;
        private int _transactionId;
        private volatile bool _isRunning;

        public ModbusService(ILogService logService, ModbusConfig config)
        {
            _logService = logService;
            _config = config ?? new ModbusConfig();
        }

        public string Name
        {
            get
            {
                return _config.Type == CommunicationType.ModbusTCP
                    ? string.Format("ModbusTCP ({0}:{1})", _config.IpAddress, _config.Port)
                    : string.Format("ModbusRTU ({0}:{1})", _config.PortName, _config.BaudRate);
            }
        }

        public bool IsRunning { get { return _isRunning; } }

        public event Action<string, byte[]> OnDataReceived;
        public event Action<string, byte[]> OnDataSent;
        public event Action<bool> OnStatusChanged;
        public event Action<string> OnError;
        public event Action<Dictionary<string, object>> OnRegistersUpdated;

        public bool Start()
        {
            lock (_lock)
            {
                if (_isRunning)
                    return true;

                try
                {
                    EnsureConnected();
                    _isRunning = true;
                    _cts = new CancellationTokenSource();
                    _pollThread = new Thread(PollLoop) { IsBackground = true, Name = "ModbusPollThread" };
                    _pollThread.Start();
                    _logService?.Info(LogCategory.TCP, "System", Name + " 已启动");
                    OnStatusChanged?.Invoke(true);
                    return true;
                }
                catch (Exception ex)
                {
                    CloseConnection();
                    ReportError("启动失败: " + ex.Message);
                    return false;
                }
            }
        }

        public void Stop()
        {
            bool notify;
            lock (_lock)
            {
                notify = _isRunning;
                _isRunning = false;
                if (_cts != null)
                    _cts.Cancel();
                CloseConnection();
            }
            if (notify)
            {
                _logService?.Info(LogCategory.TCP, "System", Name + " 已停止");
                OnStatusChanged?.Invoke(false);
            }
        }

        public void Send(string data)
        {
            byte[] bytes = ParseHexOrAscii(data);
            if (bytes != null)
                Send(bytes);
        }

        public void Send(byte[] data)
        {
            if (data == null || data.Length == 0)
                return;
            lock (_lock)
            {
                if (!_isRunning)
                    return;
                try
                {
                    EnsureConnected();
                    WriteRequest(data);
                    OnDataSent?.Invoke("Modbus", data);
                }
                catch (Exception ex)
                {
                    CloseConnection();
                    ReportError("发送失败: " + ex.Message);
                }
            }
        }

        public bool ReadHoldingRegisters(byte slaveId, ushort startAddr, ushort count, out ushort[] values)
        {
            values = null;
            if (count == 0)
                return false;

            byte[] request = BuildRequest(slaveId, 0x03, startAddr, count);
            byte[] response = SendAndReceive(request);
            if (response == null)
                return false;

            bool isTcp = IsTcp;
            byte exceptionCode;
            if (ModbusProtocol.IsExceptionResponse(response, isTcp, out exceptionCode))
            {
                ReportError(string.Format("Modbus 读取异常码: 0x{0:X2}", exceptionCode));
                return false;
            }

            int byteCountIndex = isTcp ? 8 : 2;
            int dataIndex = isTcp ? 9 : 3;
            int expectedByteCount = count * 2;
            int expectedLength = dataIndex + expectedByteCount + (isTcp ? 0 : 2);
            if (response.Length != expectedLength || response[byteCountIndex] != expectedByteCount)
            {
                ReportError("Modbus 读取响应长度或字节计数不匹配");
                return false;
            }

            values = new ushort[count];
            for (int i = 0; i < count; i++)
                values[i] = (ushort)((response[dataIndex + i * 2] << 8) | response[dataIndex + i * 2 + 1]);
            return true;
        }

        public bool WriteSingleRegister(byte slaveId, ushort addr, ushort value)
        {
            byte[] request = BuildRequest(slaveId, 0x06, addr, value);
            byte[] response = SendAndReceive(request);
            if (response == null)
                return false;

            bool isTcp = IsTcp;
            byte exceptionCode;
            if (ModbusProtocol.IsExceptionResponse(response, isTcp, out exceptionCode))
            {
                ReportError(string.Format("Modbus 写入异常码: 0x{0:X2}", exceptionCode));
                return false;
            }

            int addressIndex = isTcp ? 8 : 2;
            int valueIndex = isTcp ? 10 : 4;
            int expectedLength = isTcp ? 12 : 8;
            ushort echoedAddress = (ushort)((response[addressIndex] << 8) | response[addressIndex + 1]);
            ushort echoedValue = (ushort)((response[valueIndex] << 8) | response[valueIndex + 1]);
            if (response.Length != expectedLength || echoedAddress != addr || echoedValue != value)
            {
                ReportError("Modbus 写入响应校验失败");
                return false;
            }
            return true;
        }

        private bool IsTcp { get { return _config.Type == CommunicationType.ModbusTCP; } }

        private byte[] BuildRequest(byte slaveId, byte functionCode, ushort firstValue, ushort secondValue)
        {
            byte[] pdu = new byte[]
            {
                functionCode,
                (byte)(firstValue >> 8), (byte)(firstValue & 0xFF),
                (byte)(secondValue >> 8), (byte)(secondValue & 0xFF)
            };
            if (IsTcp)
            {
                ushort transactionId = unchecked((ushort)Interlocked.Increment(ref _transactionId));
                byte[] mbap = ModbusProtocol.BuildMbapHeader(transactionId, (ushort)(1 + pdu.Length), slaveId);
                byte[] frame = new byte[mbap.Length + pdu.Length];
                Buffer.BlockCopy(mbap, 0, frame, 0, mbap.Length);
                Buffer.BlockCopy(pdu, 0, frame, mbap.Length, pdu.Length);
                return frame;
            }

            byte[] rtu = new byte[1 + pdu.Length + 2];
            rtu[0] = slaveId;
            Buffer.BlockCopy(pdu, 0, rtu, 1, pdu.Length);
            byte[] crcInput = new byte[1 + pdu.Length];
            Buffer.BlockCopy(rtu, 0, crcInput, 0, crcInput.Length);
            byte[] crc = ModbusProtocol.CalculateCrc(crcInput);
            rtu[rtu.Length - 2] = crc[0];
            rtu[rtu.Length - 1] = crc[1];
            return rtu;
        }

        private byte[] SendAndReceive(byte[] request)
        {
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                lock (_lock)
                {
                    if (!_isRunning)
                        return null;
                    try
                    {
                        EnsureConnected();
                        WriteRequest(request);
                        OnDataSent?.Invoke("Modbus", request);
                        byte[] response = IsTcp ? ReadTcpResponse(request) : ReadRtuResponse();
                        ValidateResponse(request, response);
                        OnDataReceived?.Invoke("Modbus", response);
                        return response;
                    }
                    catch (Exception ex)
                    {
                        CloseConnection();
                        if (attempt == 2)
                        {
                            ReportError("通讯失败: " + ex.Message);
                            return null;
                        }
                        _logService?.Warn(LogCategory.TCP, "System", "Modbus 通讯中断，正在重连: " + ex.Message);
                    }
                }
                Thread.Sleep(50);
            }
            return null;
        }

        private void EnsureConnected()
        {
            if (IsTcp)
            {
                if (_tcpClient != null && _tcpClient.Connected && _netStream != null)
                    return;
                CloseConnection();
                TcpClient client = new TcpClient();
                try
                {
                    IAsyncResult result = client.BeginConnect(_config.IpAddress, _config.Port, null, null);
                    if (!result.AsyncWaitHandle.WaitOne(GetTimeoutMs()))
                        throw new TimeoutException("TCP 连接超时");
                    client.EndConnect(result);
                    client.ReceiveTimeout = GetTimeoutMs();
                    client.SendTimeout = GetTimeoutMs();
                    NetworkStream stream = client.GetStream();
                    stream.ReadTimeout = GetTimeoutMs();
                    stream.WriteTimeout = GetTimeoutMs();
                    _tcpClient = client;
                    _netStream = stream;
                }
                catch
                {
                    client.Close();
                    throw;
                }
            }
            else
            {
                if (_serialPort != null && _serialPort.IsOpen)
                    return;
                CloseConnection();
                _serialPort = new SerialPort(_config.PortName, _config.BaudRate, _config.Parity, _config.DataBits, _config.StopBits);
                _serialPort.ReadTimeout = GetTimeoutMs();
                _serialPort.WriteTimeout = GetTimeoutMs();
                _serialPort.Open();
            }
        }

        private void WriteRequest(byte[] request)
        {
            if (IsTcp)
            {
                _netStream.Write(request, 0, request.Length);
                _netStream.Flush();
            }
            else
            {
                _serialPort.Write(request, 0, request.Length);
            }
        }

        private byte[] ReadTcpResponse(byte[] request)
        {
            byte[] header = ReadExactly(_netStream, 6);
            ushort length = (ushort)((header[4] << 8) | header[5]);
            if (length < 3 || length > 254)
                throw new InvalidOperationException("TCP MBAP 长度字段无效");
            byte[] body = ReadExactly(_netStream, length);
            byte[] response = new byte[header.Length + body.Length];
            Buffer.BlockCopy(header, 0, response, 0, header.Length);
            Buffer.BlockCopy(body, 0, response, header.Length, body.Length);
            return response;
        }

        private byte[] ReadRtuResponse()
        {
            byte[] prefix = ReadExactly(_serialPort, 2);
            byte[] tail;
            if ((prefix[1] & 0x80) != 0)
            {
                tail = ReadExactly(_serialPort, 3);
            }
            else if (prefix[1] == 0x03)
            {
                byte[] byteCount = ReadExactly(_serialPort, 1);
                byte[] dataAndCrc = ReadExactly(_serialPort, byteCount[0] + 2);
                tail = new byte[byteCount.Length + dataAndCrc.Length];
                Buffer.BlockCopy(byteCount, 0, tail, 0, byteCount.Length);
                Buffer.BlockCopy(dataAndCrc, 0, tail, byteCount.Length, dataAndCrc.Length);
            }
            else if (prefix[1] == 0x06)
            {
                tail = ReadExactly(_serialPort, 6);
            }
            else
                throw new InvalidOperationException("不支持的 RTU 响应功能码");

            byte[] response = new byte[prefix.Length + tail.Length];
            Buffer.BlockCopy(prefix, 0, response, 0, prefix.Length);
            Buffer.BlockCopy(tail, 0, response, prefix.Length, tail.Length);
            return response;
        }

        private void ValidateResponse(byte[] request, byte[] response)
        {
            if (response == null)
                throw new InvalidOperationException("未收到响应");
            if (IsTcp)
            {
                ushort transactionId = (ushort)((request[0] << 8) | request[1]);
                string error;
                if (!ModbusProtocol.ValidateTcpFrame(response, transactionId, out error))
                    throw new InvalidOperationException(error);
                if (response[6] != request[6])
                    throw new InvalidOperationException("TCP 单元标识不匹配");
                if (response[7] != request[7] && response[7] != (byte)(request[7] | 0x80))
                    throw new InvalidOperationException("TCP 功能码不匹配");
            }
            else
            {
                string error;
                if (!ModbusProtocol.ValidateRtuFrame(response, out error))
                    throw new InvalidOperationException(error);
                if (response[0] != request[0])
                    throw new InvalidOperationException("RTU 从站地址不匹配");
                if (response[1] != request[1] && response[1] != (byte)(request[1] | 0x80))
                    throw new InvalidOperationException("RTU 功能码不匹配");
            }
        }

        private static byte[] ReadExactly(NetworkStream stream, int length)
        {
            byte[] buffer = new byte[length];
            int offset = 0;
            while (offset < length)
            {
                int read = stream.Read(buffer, offset, length - offset);
                if (read == 0)
                    throw new InvalidOperationException("TCP 连接已关闭");
                offset += read;
            }
            return buffer;
        }

        private static byte[] ReadExactly(SerialPort port, int length)
        {
            byte[] buffer = new byte[length];
            int offset = 0;
            while (offset < length)
                offset += port.Read(buffer, offset, length - offset);
            return buffer;
        }

        private int GetTimeoutMs()
        {
            return Math.Max(100, _config.TimeoutMs);
        }

        private void CloseConnection()
        {
            try { if (_netStream != null) _netStream.Close(); } catch { }
            try { if (_tcpClient != null) _tcpClient.Close(); } catch { }
            try { if (_serialPort != null) _serialPort.Close(); } catch { }
            _netStream = null;
            _tcpClient = null;
            _serialPort = null;
        }

        private void PollLoop()
        {
            CancellationTokenSource source = _cts;
            while (_isRunning && source != null && !source.IsCancellationRequested)
            {
                try
                {
                    if (_config.Registers != null && _config.Registers.Count > 0)
                    {
                        Dictionary<string, object> updates = new Dictionary<string, object>();
                        foreach (ModbusRegister reg in _config.Registers)
                        {
                            ushort count = (reg.DataType == ModbusDataType.UInt32 || reg.DataType == ModbusDataType.Int32 || reg.DataType == ModbusDataType.Float32) ? (ushort)2 : (ushort)1;
                            ushort[] values;
                            if (ReadHoldingRegisters(_config.SlaveId, reg.Address, count, out values) && values.Length > 0)
                            {
                                List<byte> bytes = new List<byte>();
                                foreach (ushort value in values)
                                {
                                    bytes.Add((byte)(value >> 8));
                                    bytes.Add((byte)(value & 0xFF));
                                }
                                reg.CurrentValue = ModbusProtocol.DecodeRegisterValue(bytes.ToArray(), reg.DataType);
                                updates[reg.Name] = reg.CurrentValue;
                            }
                        }
                        if (updates.Count > 0)
                            OnRegistersUpdated?.Invoke(updates);
                    }
                }
                catch (Exception ex)
                {
                    _logService?.Warn(LogCategory.TCP, "System", "Modbus 轮询异常: " + ex.Message);
                }
                Thread.Sleep(Math.Max(50, _config.PollingIntervalMs));
            }
        }

        private byte[] ParseHexOrAscii(string data)
        {
            if (string.IsNullOrEmpty(data))
                return null;
            data = data.Replace(" ", "");
            try { return HexToBytes(data); }
            catch { return System.Text.Encoding.ASCII.GetBytes(data); }
        }

        private static byte[] HexToBytes(string hex)
        {
            if (hex.Length % 2 != 0)
                throw new FormatException("十六进制长度必须为偶数");
            byte[] bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        private void ReportError(string message)
        {
            _logService?.Error(LogCategory.TCP, "System", Name + " " + message);
            OnError?.Invoke(message);
        }

        public void Dispose()
        {
            Stop();
            if (_cts != null)
                _cts.Dispose();
        }
    }
}
