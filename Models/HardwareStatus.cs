namespace PlcSimulator.Models;

/// <summary>
/// 腔体操作状态
/// </summary>
public enum ChamberOperationState
{
    Idle,
    Measuring,
    Calibrating,
    Paused
}

/// <summary>
/// 测试结果
/// </summary>
public enum TestResult
{
    None,
    OK,
    NG,
    Fail
}

/// <summary>
/// 硬件设备状态（来自硬件设备的二进制协议）
/// </summary>
public class HardwareStatus
{
    /// <summary>
    /// 继电器状态 (1-8路) - data[2]
    /// </summary>
    public byte Relay1_8 { get; set; }

    /// <summary>
    /// 继电器状态 (9-14路) - data[1]
    /// </summary>
    public byte Relay9_14 { get; set; }

    /// <summary>
    /// 灯状态 - data[3]
    /// </summary>
    public byte LampStatus { get; set; }

    /// <summary>
    /// 按钮/IO状态 - data[4]
    /// </summary>
    public byte IoStatus { get; set; }

    /// <summary>
    /// P1真空值 (高8位+低8位)
    /// </summary>
    public ushort P1VacuumRaw { get; set; }

    /// <summary>
    /// P2真空值
    /// </summary>
    public ushort P2VacuumRaw { get; set; }

    /// <summary>
    /// P3真空值 (进气真空度)
    /// </summary>
    public ushort P3VacuumRaw { get; set; }

    /// <summary>
    /// P4真空值 (质谱室)
    /// </summary>
    public ushort P4VacuumRaw { get; set; }

    /// <summary>
    /// 将P1原始值转换为电压(V)
    /// </summary>
    public double P1Voltage => 10.0 * P1VacuumRaw / 12288.0;

    /// <summary>
    /// 将P2原始值转换为电压(V)
    /// </summary>
    public double P2Voltage => 10.0 * P2VacuumRaw / 12288.0;

    /// <summary>
    /// 将P3原始值转换为电压(V)
    /// </summary>
    public double P3Voltage => 10.0 * P3VacuumRaw / 12288.0;

    /// <summary>
    /// 将P4原始值转换为电压(V)
    /// </summary>
    public double P4Voltage => 10.0 * P4VacuumRaw / 12288.0;

    /// <summary>
    /// 解析二进制数据
    /// </summary>
    public static HardwareStatus Parse(byte[] data)
    {
        if (data == null || data.Length < 14)
            throw new ArgumentException("数据长度不足14字节");

        return new HardwareStatus
        {
            Relay9_14 = data[1],
            Relay1_8 = data[2],
            LampStatus = data[3],
            IoStatus = data[4],
            P1VacuumRaw = (ushort)((data[5] << 8) | data[6]),
            P2VacuumRaw = (ushort)((data[7] << 8) | data[8]),
            P3VacuumRaw = (ushort)((data[9] << 8) | data[10]),
            P4VacuumRaw = (ushort)((data[11] << 8) | data[12])
        };
    }

    /// <summary>
    /// 生成发送到硬件的14字节命令
    /// </summary>
    public static byte[] CreateCommand(byte relay9_14, byte relay1_8, byte lamp, byte io)
    {
        var data = new byte[14];
        data[0] = 0xFE;  // 开始位
        data[1] = relay9_14;
        data[2] = relay1_8;
        data[3] = lamp;
        data[4] = io;
        data[13] = 0xFF; // 结束位
        return data;
    }

    public override string ToString()
    {
        return $"P1={P1Voltage:F2}V P2={P2Voltage:F2}V P3={P3Voltage:F2}V P4={P4Voltage:F2}V " +
               $"Lamp=0x{LampStatus:X2} IO=0x{IoStatus:X2}";
    }
}

/// <summary>
/// 设备终端状态（发送给设备终端软件的文本协议）
/// </summary>
public class DeviceTerminalStatus
{
    /// <summary>
    /// 设备状态: RUNUP|STANDBY|Error|Calibration|Measure
    /// </summary>
    public string Status { get; set; } = "STANDBY";

    /// <summary>
    /// P3真空值(mbar)
    /// </summary>
    public double P3VacuumValue { get; set; } = 4.5;

    /// <summary>
    /// 测试结果: OK|NG|Fail
    /// </summary>
    public TestResult Result { get; set; } = TestResult.OK;

    /// <summary>
    /// 测试值(mbar)
    /// </summary>
    public double TestValue { get; set; } = 1.00E-7;

    /// <summary>
    /// 失败原因: None|Stop|HighVacuum|FilamentOff
    /// </summary>
    public string FailReason { get; set; } = "None";

    /// <summary>
    /// 结束时间
    /// </summary>
    public DateTime EndTime { get; set; }

    /// <summary>
    /// 生成设备状态字符串
    /// </summary>
    public string ToStatusString()
    {
        return $"{Status},{P3VacuumValue},{Result},{TestValue:E2},{FailReason},{EndTime:yy-MM-dd-HH-mm-ss}\r\n";
    }

    public override string ToString()
    {
        return ToStatusString().Trim();
    }
}
