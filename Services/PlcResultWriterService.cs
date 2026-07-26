using System;
using System.Globalization;
using VisionInspection.Models;

namespace VisionInspection.Services
{
    /// <summary>
    /// 将统一检测结果写回 PLC 的服务。
    /// 工位地址可配置为 Result:100、PLCResult=100 或 InspectionResult:100；
    /// 仅配置一个纯数字地址时，也将其视为结果寄存器地址。
    /// </summary>
    public sealed class PlcResultWriterService
    {
        private readonly ModbusService _modbusService;
        private readonly ModbusConfig _modbusConfig;
        private readonly ILogService _logService;

        public PlcResultWriterService(ModbusService modbusService, ModbusConfig modbusConfig, ILogService logService)
        {
            _modbusService = modbusService;
            _modbusConfig = modbusConfig ?? new ModbusConfig();
            _logService = logService;
        }

        public bool WriteResult(StationConfig station, InspectionResult result)
        {
            if (result == null)
                return false;

            ushort registerAddress;
            if (!TryGetResultRegisterAddress(station, out registerAddress))
            {
                _logService?.Debug(LogCategory.TCP, "PLC", string.Format("工位 {0} 未配置检测结果寄存器，跳过 PLC 回写", result.StationName));
                return false;
            }

            if (_modbusService == null)
            {
                _logService?.Error(LogCategory.TCP, "PLC", "PLC 回写服务不可用");
                return false;
            }

            if (!_modbusService.IsRunning && !_modbusService.Start())
            {
                _logService?.Error(LogCategory.TCP, "PLC", "PLC 通信启动失败，未回写检测结果");
                return false;
            }

            ushort value = GetRegisterValue(result.Verdict);
            bool written = _modbusService.WriteSingleRegister(_modbusConfig.SlaveId, registerAddress, value);
            string verdict = result.Verdict == InspectionVerdict.OK ? "OK" : result.Verdict == InspectionVerdict.NG ? "NG" : "Error";
            if (written)
            {
                _logService?.Info(LogCategory.TCP, "PLC", string.Format("PLC 回写成功：工位={0}，结果={1}，寄存器={2}，值={3}", result.StationName, verdict, registerAddress, value == ushort.MaxValue ? -1 : value));
            }
            else
            {
                _logService?.Error(LogCategory.TCP, "PLC", string.Format("PLC 回写失败：工位={0}，结果={1}，寄存器={2}", result.StationName, verdict, registerAddress));
            }
            return written;
        }

        public static ushort GetRegisterValue(InspectionVerdict verdict)
        {
            switch (verdict)
            {
                case InspectionVerdict.OK:
                    return 1;
                case InspectionVerdict.NG:
                    return 0;
                default:
                    return ushort.MaxValue;
            }
        }

        public static bool TryGetResultRegisterAddress(StationConfig station, out ushort address)
        {
            address = 0;
            if (station == null || station.Addresses == null || station.Addresses.Count == 0)
                return false;

            ushort? soleNumericAddress = null;
            int numericAddressCount = 0;
            foreach (string configuredAddress in station.Addresses)
            {
                if (string.IsNullOrWhiteSpace(configuredAddress))
                    continue;

                string value = configuredAddress.Trim();
                int separator = value.IndexOfAny(new[] { ':', '=' });
                if (separator >= 0)
                {
                    string key = value.Substring(0, separator).Trim();
                    string registerText = value.Substring(separator + 1).Trim();
                    if ((string.Equals(key, "Result", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "PLCResult", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(key, "InspectionResult", StringComparison.OrdinalIgnoreCase))
                        && ushort.TryParse(registerText, NumberStyles.Integer, CultureInfo.InvariantCulture, out address))
                        return true;
                    continue;
                }

                ushort numericAddress;
                if (ushort.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out numericAddress))
                {
                    soleNumericAddress = numericAddress;
                    numericAddressCount++;
                }
            }

            if (numericAddressCount == 1 && soleNumericAddress.HasValue)
            {
                address = soleNumericAddress.Value;
                return true;
            }
            return false;
        }
    }
}
