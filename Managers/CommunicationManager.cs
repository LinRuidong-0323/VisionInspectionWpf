using System;
using System.IO.Ports;
using VisionInspection.Models;
using VisionInspection.Services;

namespace VisionInspection.Managers
{
    /// <summary>
    /// 统一管理 TCP 与串口通信服务的创建、重建和释放。
    /// </summary>
    public sealed class CommunicationManager : IDisposable
    {
        private readonly LogService _logService;

        public TcpConfig TcpConfig { get; private set; }
        public SerialConfig SerialConfig { get; private set; }
        public TcpCommunicationService TcpService { get; private set; }
        public SerialCommunicationService SerialService { get; private set; }

        public event Action<bool> TcpStatusChanged;
        public event Action<bool> SerialStatusChanged;
        public event Action<string> TcpError;
        public event Action<string> SerialError;

        public CommunicationManager(LogService logService)
        {
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));
            TcpConfig = new TcpConfig
            {
                Role = TcpRole.Server,
                IPAddress = "127.0.0.1",
                Port = 2000,
                TimeoutMs = 3000,
                ByteOrder = ByteOrder.BigEndian,
                Encoding = "ASCII",
                AutoReplyEnabled = true,
                AutoReplyMessage = "{Result}"
            };
            SerialConfig = new SerialConfig
            {
                PortName = "COM1",
                BaudRate = 115200,
                DataBits = 8,
                StopBits = StopBits.One,
                Parity = Parity.None
            };
            TcpService = new TcpCommunicationService(_logService, TcpConfig);
            SerialService = new SerialCommunicationService(_logService, SerialConfig);
            BindTcpService();
            BindSerialService();
        }

        public TcpCommunicationService ReconfigureTcp(TcpConfig config)
        {
            TcpService?.Stop();
            TcpConfig = config ?? throw new ArgumentNullException(nameof(config));
            TcpService = new TcpCommunicationService(_logService, TcpConfig);
            BindTcpService();
            return TcpService;
        }

        public SerialCommunicationService ReconfigureSerial(SerialConfig config)
        {
            SerialService?.Stop();
            SerialConfig = config ?? throw new ArgumentNullException(nameof(config));
            SerialService = new SerialCommunicationService(_logService, SerialConfig);
            BindSerialService();
            return SerialService;
        }

        public void StopTcp()
        {
            TcpService?.Stop();
        }

        public void StopSerial()
        {
            SerialService?.Stop();
        }

        public void Dispose()
        {
            TcpService?.Stop();
            SerialService?.Dispose();
        }

        private void BindTcpService()
        {
            TcpService.OnStatusChanged += running => TcpStatusChanged?.Invoke(running);
            TcpService.OnError += message => TcpError?.Invoke(message);
        }

        private void BindSerialService()
        {
            SerialService.OnStatusChanged += running => SerialStatusChanged?.Invoke(running);
            SerialService.OnError += message => SerialError?.Invoke(message);
        }
    }
}
