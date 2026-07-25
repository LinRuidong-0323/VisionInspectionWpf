using System;
using System.Collections.Generic;
using System.IO.Ports;

namespace VisionInspection.Models
{
    /// <summary>
    /// 光源控制器配置
    /// 支持串口和TCP通讯，最多8个通道，可自定义命令模板
    /// </summary>
    public class LightConfig
    {
        /// <summary>通讯类型：SerialPort 或 TCPServer</summary>
        public CommunicationType CommType { get; set; } = CommunicationType.SerialPort;

        // ── 串口参数 ──
        /// <summary>串口名称</summary>
        public string PortName { get; set; } = "COM1";

        /// <summary>波特率</summary>
        public int BaudRate { get; set; } = 9600;

        /// <summary>数据位</summary>
        public int DataBits { get; set; } = 8;

        /// <summary>停止位</summary>
        public StopBits StopBits { get; set; } = StopBits.One;

        /// <summary>校验位</summary>
        public Parity Parity { get; set; } = Parity.None;

        // ── TCP 参数 ──
        /// <summary>TCP IP 地址</summary>
        public string IpAddress { get; set; } = "127.0.0.1";

        /// <summary>TCP 端口号</summary>
        public int Port { get; set; } = 5000;

        /// <summary>通讯超时（毫秒）</summary>
        public int TimeoutMs { get; set; } = 500;

        // ── 通道与命令模板 ──
        /// <summary>通道列表（最多8个）</summary>
        public List<LightChannel> Channels { get; set; } = new List<LightChannel>();

        /// <summary>
        /// 命令模板字符串
        /// 支持占位符：{ch} = 通道号, {val:000} = 3位十进制填充, {val:H00} = 2位大16进制
        /// 示例: "CH{ch}={val:000}\r\n"
        /// </summary>
        public string CommandTemplate { get; set; } = "CH{ch}={val:000}\r\n";

        /// <summary>响应格式（用于校验响应，为空则不校验）</summary>
        public string ResponseFormat { get; set; } = "";

        /// <summary>
        /// 构造函数，默认创建4个通道
        /// </summary>
        public LightConfig()
        {
            for (int i = 0; i < 4; i++)
                Channels.Add(new LightChannel
                {
                    Name = "通道" + (i + 1),
                    Index = i + 1,
                    Value = 0,
                    DefaultValue = 128
                });
        }
    }

    /// <summary>
    /// 光源通道定义
    /// </summary>
    public class LightChannel
    {
        /// <summary>通道名称</summary>
        public string Name { get; set; } = "";

        /// <summary>通道索引（1-based）</summary>
        public int Index { get; set; } = 1;

        /// <summary>当前亮度值（0-255）</summary>
        public int Value { get; set; } = 0;

        /// <summary>默认亮度值（0-255）</summary>
        public int DefaultValue { get; set; } = 128;
    }
}