using PlcSimulator.Models;

namespace PlcSimulator.Services;

/// <summary>
/// 协议转换服务
/// 处理硬件状态到设备终端状态的转换
/// </summary>
public class ProtocolConverter
{
    /// <summary>
    /// 从硬件状态转换为设备终端状态
    /// </summary>
    public DeviceTerminalStatus ConvertToTerminalStatus(HardwareStatus hardwareStatus)
    {
        return new DeviceTerminalStatus
        {
            // 状态由业务逻辑决定，这里使用默认值
            Status = "STANDBY",
            // P3真空值：从硬件P3电压转换为mbar
            // 公式：P3VacuumValue = P3Voltage * 某系数（根据实际情况调整）
            // 这里假设电压直接映射或使用固定转换
            P3VacuumValue = ConvertVoltageToMbar(hardwareStatus.P3Voltage),
            Result = TestResult.OK,
            TestValue = 1.00E-7,
            FailReason = "None",
            EndTime = DateTime.Now
        };
    }

    /// <summary>
    /// 将电压值转换为真空度(mbar)
    /// 公式: p = 10^((U - c) / 1.286)，与 HardwareService 和 RGA 项目一致
    /// c = 6.143 (mbar 单位)
    /// </summary>
    private double ConvertVoltageToMbar(double voltage)
    {
        if (voltage <= 0 || double.IsNaN(voltage) || double.IsInfinity(voltage))
            return 0;
        // 与 GatewayService.OnHardwareStatus 和 RGA 项目 VacuumGaugePressure 保持一致
        const double c = 6.143; // mbar 单位常数
        const double slope = 1.286;
        return Math.Pow(10.0, (voltage - c) / slope);
    }

    /// <summary>
    /// 解析设备终端发来的命令
    /// </summary>
    public TerminalCommand ParseTerminalCommand(string command)
    {
        var parts = command.Trim().Split(',');
        if (parts.Length < 1)
            return new TerminalCommand { Type = CommandType.Unknown };

        var cmd = parts[0].Trim().ToUpper();

        return cmd switch
        {
            "MEASURE" when parts.Length >= 3 => new TerminalCommand
            {
                Type = CommandType.Measure,
                ChamberId = int.TryParse(parts[1], out var id) ? id : 0,
                Action = parts[2].Trim().ToUpper()
            },
            "CALI" when parts.Length >= 3 => new TerminalCommand
            {
                Type = CommandType.Calibration,
                ChamberId = int.TryParse(parts[1], out var id) ? id : 0,
                Action = parts[2].Trim().ToUpper()
            },
            "DEVICE" when parts.Length >= 2 && parts[1].Trim().ToUpper() == "STATUS" => new TerminalCommand
            {
                Type = CommandType.DeviceStatus
            },
            _ => new TerminalCommand { Type = CommandType.Unknown }
        };
    }
}

/// <summary>
/// 命令类型
/// </summary>
public enum CommandType
{
    Unknown,
    Measure,
    Calibration,
    DeviceStatus
}

/// <summary>
/// 解析后的终端命令
/// </summary>
public class TerminalCommand
{
    public CommandType Type { get; set; }
    public int ChamberId { get; set; }
    public string Action { get; set; } = "";
}
