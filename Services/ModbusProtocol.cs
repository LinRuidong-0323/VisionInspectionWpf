using System;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// Modbus 协议辅助类
    /// 提供 CRC 校验、MBAP 报文头构建、异常响应检测、寄存器值解码
    /// </summary>
    public static class ModbusProtocol
    {
        private static readonly ushort[] CrcTable = GenerateCrcTable();

        /// <summary>
        /// 生成 CRC-16 (Modbus) 查表
        /// </summary>
        private static ushort[] GenerateCrcTable()
        {
            var table = new ushort[256];
            for (int i = 0; i < 256; i++)
            {
                ushort crc = 0;
                ushort c = (ushort)i;
                for (int j = 0; j < 8; j++)
                {
                    if (((crc ^ c) & 0x0001) != 0)
                        crc = (ushort)((crc >> 1) ^ 0xA001);
                    else
                        crc >>= 1;
                    c >>= 1;
                }
                table[i] = crc;
            }
            return table;
        }

        /// <summary>
        /// 计算 Modbus RTU CRC-16 校验值（返回低字节在前、高字节在后的两个字节）
        /// </summary>
        public static byte[] CalculateCrc(byte[] data)
        {
            ushort crc = 0xFFFF;
            for (int i = 0; i < data.Length; i++)
            {
                byte index = (byte)(crc ^ data[i]);
                crc = (ushort)((crc >> 8) ^ CrcTable[index]);
            }
            return new byte[] { (byte)(crc & 0xFF), (byte)(crc >> 8) };
        }

        /// <summary>
        /// 构建 Modbus TCP MBAP 报文头（7 字节）
        /// </summary>
        /// <param name="transactionId">事务标识符</param>
        /// <param name="length">后续字节数（单元标识符 + PDU 长度）</param>
        /// <param name="unitId">单元标识符（从站地址）</param>
        public static byte[] BuildMbapHeader(ushort transactionId, ushort length, byte unitId = 1)
        {
            return new byte[] {
                (byte)(transactionId >> 8), (byte)(transactionId & 0xFF),   // 事务标识符
                0, 0,                                                       // 协议标识符（Modbus = 0）
                (byte)(length >> 8), (byte)(length & 0xFF),                // 后续字节长度
                unitId                                                      // 单元标识符
            };
        }

        /// <summary>
        /// 检测 Modbus 响应是否为异常响应
        /// </summary>
        /// <param name="response">响应报文</param>
        /// <param name="exceptionCode">输出异常码</param>
        /// <returns>true 表示异常响应</returns>
        public static bool IsExceptionResponse(byte[] response, out byte exceptionCode)
        {
            exceptionCode = 0;
            if (response == null || response.Length < 3)
                return false;

            // TCP 模式：功能码在索引 7
            // RTU 模式：功能码在索引 1
            int funcIdx = response.Length >= 8 ? 7 : 1;
            byte func = response[funcIdx];
            if ((func & 0x80) != 0)
            {
                exceptionCode = response[funcIdx + 1];
                return true;
            }
            return false;
        }

        /// <summary>
        /// 校验 Modbus TCP 响应的 MBAP 头及完整帧长度。
        /// </summary>
        public static bool ValidateTcpFrame(byte[] response, ushort expectedTransactionId, out string error)
        {
            error = null;
            if (response == null || response.Length < 9)
            {
                error = "TCP 响应长度不足";
                return false;
            }

            ushort transactionId = (ushort)((response[0] << 8) | response[1]);
            ushort protocolId = (ushort)((response[2] << 8) | response[3]);
            ushort length = (ushort)((response[4] << 8) | response[5]);
            if (transactionId != expectedTransactionId)
            {
                error = "TCP 事务标识不匹配";
                return false;
            }
            if (protocolId != 0)
            {
                error = "TCP 协议标识无效";
                return false;
            }
            if (length < 3 || response.Length != 6 + length)
            {
                error = "TCP MBAP 长度字段无效";
                return false;
            }
            return true;
        }

        /// <summary>
        /// 校验 Modbus RTU 响应的 CRC-16。
        /// </summary>
        public static bool ValidateRtuFrame(byte[] response, out string error)
        {
            error = null;
            if (response == null || response.Length < 5)
            {
                error = "RTU 响应长度不足";
                return false;
            }

            byte[] data = new byte[response.Length - 2];
            Buffer.BlockCopy(response, 0, data, 0, data.Length);
            byte[] crc = CalculateCrc(data);
            if (response[response.Length - 2] != crc[0] || response[response.Length - 1] != crc[1])
            {
                error = "RTU CRC 校验失败";
                return false;
            }
            return true;
        }

        /// <summary>
        /// 按明确的传输类型检查 Modbus 异常响应，避免 TCP/RTU 长度猜测。
        /// </summary>
        public static bool IsExceptionResponse(byte[] response, bool isTcp, out byte exceptionCode)
        {
            exceptionCode = 0;
            int functionIndex = isTcp ? 7 : 1;
            if (response == null || response.Length <= functionIndex + 1)
                return false;

            if ((response[functionIndex] & 0x80) == 0)
                return false;

            exceptionCode = response[functionIndex + 1];
            return true;
        }

        /// <summary>
        /// 将 Modbus 响应字节数组解码为对应的数据类型值
        /// </summary>
        public static object DecodeRegisterValue(byte[] bytes, ModbusDataType type)
        {
            if (bytes == null || bytes.Length < 2)
                return 0;

            switch (type)
            {
                case ModbusDataType.UInt16:
                    return (ushort)((bytes[0] << 8) | bytes[1]);

                case ModbusDataType.Int16:
                    return (short)((bytes[0] << 8) | bytes[1]);

                case ModbusDataType.Coil:
                case ModbusDataType.DiscreteInput:
                    return bytes[0] != 0;

                case ModbusDataType.UInt32:
                    if (bytes.Length >= 4)
                        return (uint)((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]);
                    return 0u;

                case ModbusDataType.Int32:
                    if (bytes.Length >= 4)
                        return (int)((bytes[0] << 24) | (bytes[1] << 16) | (bytes[2] << 8) | bytes[3]);
                    return 0;

                case ModbusDataType.Float32:
                    if (bytes.Length >= 4)
                    {
                        // Modbus 浮点数通常按字交换存储（CDAB 顺序），这里做字节序转换
                        var arr = new byte[] { bytes[2], bytes[3], bytes[0], bytes[1] };
                        return BitConverter.ToSingle(arr, 0);
                    }
                    return 0f;

                default:
                    return (ushort)((bytes[0] << 8) | bytes[1]);
            }
        }
    }
}
