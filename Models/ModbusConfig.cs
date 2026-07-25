using System.Collections.Generic;
using System.IO.Ports;

namespace VisionInspection.Models
{
    /// <summary>
    /// Modbus 通讯配置
    /// </summary>
    public class ModbusConfig
    {
        /// <summary>通讯类型：ModbusTCP 或 ModbusRTU</summary>
        public CommunicationType Type { get; set; } = CommunicationType.ModbusTCP;

        /// <summary>TCP 模式：IP 地址</summary>
        public string IpAddress { get; set; } = "127.0.0.1";

        /// <summary>TCP 模式：端口号（默认 502）</summary>
        public int Port { get; set; } = 502;

        /// <summary>RTU 模式：串口名称（如 COM1）</summary>
        public string PortName { get; set; } = "COM1";

        /// <summary>RTU 模式：波特率</summary>
        public int BaudRate { get; set; } = 9600;

        /// <summary>RTU 模式：数据位</summary>
        public int DataBits { get; set; } = 8;

        /// <summary>RTU 模式：停止位</summary>
        public StopBits StopBits { get; set; } = StopBits.One;

        /// <summary>RTU 模式：校验位</summary>
        public Parity Parity { get; set; } = Parity.None;

        /// <summary>从站地址</summary>
        public byte SlaveId { get; set; } = 1;

        /// <summary>通讯超时（毫秒）</summary>
        public int TimeoutMs { get; set; } = 1000;

        /// <summary>轮询间隔（毫秒）</summary>
        public int PollingIntervalMs { get; set; } = 200;

        /// <summary>寄存器列表</summary>
        public List<ModbusRegister> Registers { get; set; } = new List<ModbusRegister>();
    }

    /// <summary>
    /// Modbus 寄存器定义
    /// </summary>
    public class ModbusRegister
    {
        /// <summary>寄存器名称（自定义标识）</summary>
        public string Name { get; set; } = "Reg0";

        /// <summary>寄存器地址</summary>
        public ushort Address { get; set; }

        /// <summary>数据类型</summary>
        public ModbusDataType DataType { get; set; } = ModbusDataType.UInt16;

        /// <summary>当前读取值</summary>
        public object CurrentValue { get; set; }
    }

    /// <summary>
    /// Modbus 数据类型
    /// </summary>
    public enum ModbusDataType
    {
        /// <summary>线圈（位）</summary>
        Coil,

        /// <summary>离散输入（位）</summary>
        DiscreteInput,

        /// <summary>无符号16位整数</summary>
        UInt16,

        /// <summary>有符号16位整数</summary>
        Int16,

        /// <summary>无符号32位整数</summary>
        UInt32,

        /// <summary>有符号32位整数</summary>
        Int32,

        /// <summary>32位浮点数</summary>
        Float32
    }
}