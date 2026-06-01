using System.Threading;
using PlcSimulator.Models;

namespace PlcSimulator.Services;

/// <summary>
/// IO 状态位掩码（与 RGA 项目 Rga14ValveProtocol 保持一致）
/// </summary>
public static class IoStatusBits
{
    /// <summary>IO Start 启动信号</summary>
    public const byte IoStart = 0x01;
    /// <summary>IO End 停止信号</summary>
    public const byte IoEnd = 0x02;
    /// <summary>IO RatedSpeed 额定转速</summary>
    public const byte IoRatedSpeed = 0x04;
    /// <summary>IO Alarm 真空报警信号</summary>
    public const byte IoAlarm = 0x08;
}

/// <summary>
/// 腔体状态
/// </summary>
public class ChamberContext
{
    public int ChamberId { get; set; }
    public ChamberOperationState OperationState { get; set; } = ChamberOperationState.Idle;
    public TestResult Result { get; set; } = TestResult.None;
    public string FailReason { get; set; } = "None";
    public bool IsBusy => OperationState != ChamberOperationState.Idle;
    public DateTime? StartTime { get; set; }
    public DateTime? EndTime { get; set; }
    public double CurrentVacuum { get; set; }
    public bool MeasureCommandSent { get; set; } // 防止重复发送测量指令
    public bool CalibrationCommandSent { get; set; } // 防止重复发送校准指令

    public void Reset()
    {
        OperationState = ChamberOperationState.Idle;
        StartTime = null;
        EndTime = null;
        Result = TestResult.None;
        FailReason = "None";
        MeasureCommandSent = false;
    }
}

/// <summary>
/// 网关服务 - 整合硬件通讯和设备终端通讯
/// </summary>
public class GatewayService : IDisposable
{
    private readonly HardwareService _hardwareService = new();
    private readonly ProtocolConverter _converter = new();
    private readonly ChamberContext[] _chambers = new ChamberContext[16];
    private HardwareStatus? _lastHardwareStatus;
    private DeviceTerminalStatus _terminalStatus = new();
    private readonly object _lock = new();
    private CancellationTokenSource? _vacuumPollCts;
    private CancellationTokenSource? _monitorPollCts;
    private SynchronizationContext? _syncContext;

    // 当前阀门状态（用于轮询时保持阀门状态）
    private byte _currentRelay9_14 = 0x00;
    private byte _currentRelay1_8 = 0x00;

    private DateTime _lastPressureLogTime = DateTime.MinValue;

    // 事件
    public event Action<string>? OnLogMessage;
    public event Action<HardwareStatus>? OnHardwareStatusChanged;
    public event Action<DeviceTerminalStatus>? OnTerminalStatusChanged;
    public event Action<int, string>? OnChamberStateChanged;
    public event Action<int, TestResult, string>? OnOperationCompleted;
    public event Action<bool>? OnHardwareConnectedChanged;
    public event Action<int>? OnVacuumReached; // 真空度达到阈值，通知发送TCP指令
    public event Action<int>? OnCalibrationVacuumReached; // 校准真空度达到阈值

    // 属性
    public HardwareService Hardware => _hardwareService;
    public bool IsHardwareConnected => _hardwareService.IsConnected;
    public DeviceTerminalStatus TerminalStatus => _terminalStatus;
    public double VacuumThreshold { get; set; } = 5e-1;
    /// <summary>
    /// 真空规电压偏移量（V），与 RGA 项目 system.json VacuumGaugeVoltageOffset 一致。
    /// 公式：p = 10^((U - (6.143 + offset)) / 1.286)
    /// </summary>
    public double VacuumGaugeVoltageOffset { get; set; }
    /// <summary>
    /// 选中的真空值索引（0=P1, 1=P2, 2=P3, 3=P4），由 MainForm 下拉框控制
    /// </summary>
    public int SelectedVacuumIndex { get; set; } = 2; // 默认P3

    public GatewayService()
    {
        for (int i = 0; i < 16; i++)
        {
            _chambers[i] = new ChamberContext { ChamberId = i + 1 };
        }

        // 订阅硬件事件
        _hardwareService.OnStatusReceived += OnHardwareStatus;
        _hardwareService.OnLogMessage += msg => _syncContext?.Post(_ => OnLogMessage?.Invoke(msg), null);
        _hardwareService.OnConnectionChanged += connected => _syncContext?.Post(_ => OnHardwareConnectedChanged?.Invoke(connected), null);
    }

    /// <summary>
    /// 由 MainForm.Load 调用，设置 UI 线程的 SynchronizationContext
    /// </summary>
    public void SetSynchronizationContext(SynchronizationContext? context)
    {
        _syncContext = context;
        _hardwareService.SetSynchronizationContext(context);
    }

    /// <summary>
    /// 获取腔体状态
    /// </summary>
    public ChamberContext GetChamber(int chamberId)
    {
        if (chamberId < 1 || chamberId > 16)
            throw new ArgumentOutOfRangeException(nameof(chamberId));
        return _chambers[chamberId - 1];
    }

    /// <summary>
    /// 处理设备终端命令
    /// </summary>
    public string ProcessTerminalCommand(string command)
    {
        var cmd = _converter.ParseTerminalCommand(command);

        lock (_lock)
        {
            return cmd.Type switch
            {
                CommandType.Measure => HandleMeasure(cmd.ChamberId, cmd.Action),
                CommandType.Calibration => HandleCalibration(cmd.ChamberId, cmd.Action),
                CommandType.DeviceStatus => HandleDeviceStatus(),
                _ => "FAIL\r\n"
            };
        }
    }

    private string HandleMeasure(int chamberId, string action)
    {
        if (chamberId < 1 || chamberId > 16)
            return "FAIL\r\n";

        var chamber = GetChamber(chamberId);

        switch (action.ToUpper())
        {
            case "START":
                if (chamber.IsBusy)
                    return "FAIL  忙碌\r\n";

                chamber.Reset();
                chamber.MeasureCommandSent = false;
                chamber.OperationState = ChamberOperationState.Measuring;
                chamber.StartTime = DateTime.Now;

                Log($"腔体{chamberId}: 启动测量");
                return "OK  已启动\r\n";

            case "STOP":
                if (chamber.OperationState != ChamberOperationState.Measuring)
                    return "FAIL\r\n";

                chamber.OperationState = ChamberOperationState.Idle;
                chamber.EndTime = DateTime.Now;
                chamber.Result = TestResult.NG;
                chamber.FailReason = "Stop";

                _syncContext?.Post(_ => OnChamberStateChanged?.Invoke(chamberId, "Stopped"), null);
                _syncContext?.Post(_ => OnOperationCompleted?.Invoke(chamberId, TestResult.NG, "Stop"), null);
                Log($"腔体{chamberId}: 停止测量");
                return "OK\r\n";

            default:
                return "FAIL\r\n";
        }
    }

    private string HandleCalibration(int chamberId, string action)
    {
        if (chamberId < 1 || chamberId > 16)
            return "FAIL\r\n";

        var chamber = GetChamber(chamberId);

        switch (action.ToUpper())
        {
            case "START":
                if (chamber.IsBusy)
                    return "FAIL\r\n";

                chamber.Reset();
                chamber.MeasureCommandSent = false;
                chamber.OperationState = ChamberOperationState.Calibrating;
                chamber.StartTime = DateTime.Now;

                _syncContext?.Post(_ => OnChamberStateChanged?.Invoke(chamberId, "Calibrating"), null);
                Log($"腔体{chamberId}: 启动校准");
                return "OK\r\n";

            case "STOP":
                if (chamber.OperationState != ChamberOperationState.Calibrating)
                    return "FAIL\r\n";

                chamber.OperationState = ChamberOperationState.Idle;
                chamber.EndTime = DateTime.Now;

                _syncContext?.Post(_ => OnChamberStateChanged?.Invoke(chamberId, "Stopped"), null);
                Log($"腔体{chamberId}: 停止校准");
                return "OK\r\n";

            default:
                return "FAIL\r\n";
        }
    }

    private string HandleDeviceStatus()
    {
        var response = _terminalStatus.ToStatusString();
        return response;
    }

    /// <summary>
    /// 打开V1V3阀门（抽真空）
    /// V1=0x01(data[2]第1路), V3=0x04(data[2]第3路)
    /// </summary>
    public void OpenValves(int chamberId)
    {
        lock (_lock)
        {
            _currentRelay9_14 = 0x00;
            _currentRelay1_8 = 0x05; // V1=0x01, V3=0x04
            _hardwareService.SendControl(_currentRelay9_14, _currentRelay1_8, 0x00, 0x00);
            Log($"腔体{chamberId}: 打开V1V3阀门");
        }
    }

    /// <summary>
    /// 关闭所有阀门
    /// </summary>
    public void CloseValves(int chamberId)
    {
        lock (_lock)
        {
            _currentRelay9_14 = 0x00;
            _currentRelay1_8 = 0x00;
            _hardwareService.SendControl(_currentRelay9_14, _currentRelay1_8, 0x00, 0x00);
            Log($"腔体{chamberId}: 关闭所有阀门");
        }
    }

    /// <summary>
    /// 打开V3V10阀门（放气）
    /// V3=0x04(data[2]第3路), V10=0x02(data[1]第10路)
    /// </summary>
    public void OpenV3V10Valves(int chamberId)
    {
        lock (_lock)
        {
            _currentRelay9_14 = 0x02; // V10
            _currentRelay1_8 = 0x04; // V3
            _hardwareService.SendControl(_currentRelay9_14, _currentRelay1_8, 0x00, 0x00);
            Log($"腔体{chamberId}: 打开V3V10阀门");
        }
    }

    /// <summary>
    /// 打开放气阀门（V3V10）
    /// </summary>
    public void OpenVentingValves(int chamberId)
    {
        OpenV3V10Valves(chamberId);
    }

    /// <summary>
    /// 关闭放气阀门（V3V10）
    /// </summary>
    public void CloseVentingValves(int chamberId)
    {
        lock (_lock)
        {
            _currentRelay9_14 = 0x00;
            _currentRelay1_8 = 0x00;
            _hardwareService.SendControl(_currentRelay9_14, _currentRelay1_8, 0x00, 0x00);
            Log($"腔体{chamberId}: 关闭V3V10阀门");
        }
    }

    /// <summary>
    /// 控制单个电磁阀开关
    /// valve: 1=V1, 2=V3, 3=V10
    /// </summary>
    public void ToggleValve(int valve, bool on)
    {
        lock (_lock)
        {
            byte mask = valve switch
            {
                1 => 0x01, // V1 (data[2] bit0)
                2 => 0x04, // V3 (data[2] bit2)
                3 => 0x02, // V10 (data[1] bit1)
                _ => 0x00
            };

            if (valve == 3)
            {
                // V10 在 relay9_14
                _currentRelay9_14 = on ? (byte)(_currentRelay9_14 | mask) : (byte)(_currentRelay9_14 & ~mask);
                _hardwareService.SendControl(_currentRelay9_14, _currentRelay1_8, 0x00, 0x00);
            }
            else
            {
                // V1/V3 在 relay1_8
                _currentRelay1_8 = on ? (byte)(_currentRelay1_8 | mask) : (byte)(_currentRelay1_8 & ~mask);
                _hardwareService.SendControl(_currentRelay9_14, _currentRelay1_8, 0x00, 0x00);
            }
            Log($"手动{(on ? "打开" : "关闭")} V{(valve == 1 ? "1" : valve == 2 ? "3" : "10")}阀门");
        }
    }

    /// <summary>
    /// 关闭所有阀门（紧急停止用）
    /// </summary>
    public void CloseAllValves()
    {
        lock (_lock)
        {
            _currentRelay1_8 = 0x00;
            _currentRelay9_14 = 0x00;
            _hardwareService.SendControl(_currentRelay9_14, _currentRelay1_8, 0x00, 0x00);
            Log("紧急关闭所有阀门");
        }
    }

    /// <summary>
    /// 触发真空报警
    /// </summary>
    public void TriggerVacuumAlarm(int chamberId)
    {
        lock (_lock)
        {
            var chamber = GetChamber(chamberId);

            if (chamber.OperationState == ChamberOperationState.Measuring ||
                chamber.OperationState == ChamberOperationState.Calibrating)
            {
                chamber.OperationState = ChamberOperationState.Idle;
                chamber.EndTime = DateTime.Now;
                chamber.Result = TestResult.Fail;
                chamber.FailReason = "VacuumError";
                chamber.MeasureCommandSent = false;

                _syncContext?.Post(_ => OnChamberStateChanged?.Invoke(chamberId, "VacuumError"), null);
                _syncContext?.Post(_ => OnOperationCompleted?.Invoke(chamberId, TestResult.Fail, "VacuumError"), null);
                Log($"腔体{chamberId}: 真空报警");
            }
        }
    }

    /// <summary>
    /// 触发防呆报警
    /// </summary>
    public void TriggerV2NGAlarm(int chamberId)
    {
        lock (_lock)
        {
            var chamber = GetChamber(chamberId);

            if (chamber.OperationState == ChamberOperationState.Measuring ||
                chamber.OperationState == ChamberOperationState.Calibrating)
            {
                chamber.OperationState = ChamberOperationState.Idle;
                chamber.EndTime = DateTime.Now;
                chamber.Result = TestResult.NG;
                chamber.FailReason = "V2NG";
                chamber.MeasureCommandSent = false;

                _syncContext?.Post(_ => OnChamberStateChanged?.Invoke(chamberId, "V2NG"), null);
                _syncContext?.Post(_ => OnOperationCompleted?.Invoke(chamberId, TestResult.NG, "V2NG"), null);
                Log($"腔体{chamberId}: 防呆报警");
            }
            else
            {
                // 开始测量流程：打开V1V3阀门抽真空
                chamber.Reset();
                chamber.OperationState = ChamberOperationState.Measuring;
                chamber.StartTime = DateTime.Now;

                // 打开V1V3阀门
                OpenValves(chamberId);

                // 开始轮询真空计
                StartVacuumPolling(chamberId);

                Log($"腔体{chamberId}: 开始测量流程");
            }
        }
    }

    /// <summary>
    /// 模拟操作完成
    /// </summary>
    public void CompleteOperation(int chamberId, TestResult result = TestResult.OK, string failReason = "None")
    {
        lock (_lock)
        {
            var chamber = GetChamber(chamberId);

            if (chamber.OperationState != ChamberOperationState.Measuring &&
                chamber.OperationState != ChamberOperationState.Calibrating)
                return;

            chamber.OperationState = ChamberOperationState.Idle;
            chamber.EndTime = DateTime.Now;
            chamber.Result = result;
            chamber.FailReason = failReason;
            chamber.MeasureCommandSent = false;

            _syncContext?.Post(_ => OnChamberStateChanged?.Invoke(chamberId, result.ToString()), null);
            _syncContext?.Post(_ => OnOperationCompleted?.Invoke(chamberId, result, failReason), null);
            Log($"腔体{chamberId}: 操作完成 - {result}");
        }
    }

    private void OnHardwareStatus(HardwareStatus status)
    {
        if (status == null) return;
        _lastHardwareStatus = status;

        // 根据选择的真空值索引获取对应电压并换算为真空度
        double voltage = SelectedVacuumIndex switch
        {
            0 => status.P1Voltage,
            1 => status.P2Voltage,
            2 => status.P3Voltage,
            3 => status.P4Voltage,
            _ => status.P3Voltage
        };
        if (voltage <= 0 || double.IsNaN(voltage) || double.IsInfinity(voltage))
            voltage = 0;

        double pressure = 0;
        if (voltage > 0)
        {
            // p = 10^((U - c) / 1.286), c = 6.143 + VacuumGaugeVoltageOffset
            double c = 6.143 + VacuumGaugeVoltageOffset;
            pressure = Math.Pow(10.0, (voltage - c) / 1.286);
            if (double.IsNaN(pressure) || double.IsInfinity(pressure))
                pressure = 0;
        }

        // 更新所有腔体的真空度（硬件只有一套真空规，所有腔体共用）
        foreach (var chamber in _chambers)
        {
            chamber.CurrentVacuum = pressure;
        }

        // 检查正在测量的腔体真空度是否达到阈值
        CheckVacuumThreshold(pressure);

        // 检查 IO 报警信号（使用 IoStatusBits 常量）
        if ((status.IoStatus & IoStatusBits.IoAlarm) != 0) // bit3 = 真空报警
        {
            // 找到正在操作的腔体
            for (int i = 0; i < 16; i++)
            {
                if (_chambers[i].IsBusy)
                {
                    TriggerVacuumAlarm(i + 1);
                    break;
                }
            }
        }

        _syncContext?.Post(_ => OnHardwareStatusChanged?.Invoke(status), null);
    }

    /// <summary>
    /// 检查真空度是否达到阈值，达到则关闭阀门
    /// </summary>
    private void CheckVacuumThreshold(double pressure)
    {
        // 日志：每2秒输出一次当前压力值（避免刷屏）
        if ((DateTime.Now - _lastPressureLogTime).TotalSeconds >= 2.0)
        {
            _lastPressureLogTime = DateTime.Now;
            Log($"真空度: {pressure:E1} mbar / 阈值: {VacuumThreshold:E1} mbar");
        }

        foreach (var chamber in _chambers)
        {
            if (chamber.OperationState == ChamberOperationState.Measuring)
            {
                // 真空度低于阈值（绝对值更小），达到抽真空目标
                if (pressure < VacuumThreshold)
                {
                    if (!chamber.MeasureCommandSent)
                    {
                        // 标记已发送，防止重复
                        chamber.MeasureCommandSent = true;

                        // 关闭阀门
                        CloseValves(chamber.ChamberId);
                        Log($"腔体{chamber.ChamberId}: 真空度 {pressure:E1} mbar 已达到阈值，关闭阀门，触发Measure");

                        // 通知UI发送TCP指令
                        _syncContext?.Post(_ => OnVacuumReached?.Invoke(chamber.ChamberId), null);
                    }
                    else
                    {
                        Log($"腔体{chamber.ChamberId}: 真空度已达到阈值，但MeasureCommandSent=true，跳过");
                    }
                }
            }
            else if (chamber.OperationState == ChamberOperationState.Calibrating)
            {
                // 校准模式：真空度达到阈值后通知UI
                if (pressure < VacuumThreshold)
                {
                    if (!chamber.CalibrationCommandSent)
                    {
                        // 标记已发送，防止重复触发
                        chamber.CalibrationCommandSent = true;

                        // 关闭阀门
                        CloseValves(chamber.ChamberId);
                        Log($"腔体{chamber.ChamberId}: 校准真空度 {pressure:E1} mbar 已达到阈值 {VacuumThreshold:E1} mbar，关闭阀门，发送Calib");

                        // 通知UI真空已就绪，可以开始校准
                        _syncContext?.Post(_ => OnCalibrationVacuumReached?.Invoke(chamber.ChamberId), null);
                    }
                    else
                    {
                        Log($"腔体{chamber.ChamberId}: 校准真空度已达到阈值，但CalibrationCommandSent=true，跳过");
                    }
                }
            }
        }
    }

    /// <summary>
    /// 开始校准真空轮询
    /// </summary>
    public void StartVacuumPollingForCalibration(int chamberId)
    {
        _vacuumPollCts?.Cancel();
        _vacuumPollCts = new CancellationTokenSource();
        _ = VacuumPollLoop(chamberId, _vacuumPollCts.Token);
    }

    /// <summary>
    /// 停止真空轮询
    /// </summary>
    public void StopVacuumPolling()
    {
        _vacuumPollCts?.Cancel();
        _vacuumPollCts = null;
    }

    /// <summary>
    /// 开始轮询真空计（发送轮询命令并接收真空度数据）
    /// </summary>
    private void StartVacuumPolling(int chamberId)
    {
        _vacuumPollCts?.Cancel();
        _vacuumPollCts = new CancellationTokenSource();
        _ = VacuumPollLoop(chamberId, _vacuumPollCts.Token);
    }

    private async Task VacuumPollLoop(int chamberId, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                // 发送带电磁阀状态的轮询命令（保持当前阀门状态）
                // 真空度数据由 OnHardwareStatus 回调处理（来自控制板真实数据）
                _hardwareService.SendPollWithValves(_currentRelay9_14, _currentRelay1_8);

                await Task.Delay(100, token); // 100ms轮询一次
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"真空度轮询错误: {ex.Message}");
                await Task.Delay(100, token);
            }
        }
    }

    /// <summary>
    /// 启动全局监控轮询（软件启动即启用，每秒轮询控制板并输出P1状态）
    /// </summary>
    public void StartMonitorPoll()
    {
        if (_monitorPollCts != null) return; // 已启动
        _monitorPollCts = new CancellationTokenSource();
        _ = MonitorPollLoop(_monitorPollCts.Token);
        Log("全局监控轮询已启动（每秒）");
    }

    /// <summary>
    /// 停止全局监控轮询
    /// </summary>
    public void StopMonitorPoll()
    {
        _monitorPollCts?.Cancel();
        _monitorPollCts = null;
        Log("全局监控轮询已停止");
    }

    private async Task MonitorPollLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (_hardwareService.IsConnected)
                {
                    // 发送带当前阀门状态的轮询命令（每100ms）
                    _hardwareService.SendPollWithValves(_currentRelay9_14, _currentRelay1_8);
                    // P1状态由 OnHardwareStatus -> OnHardwareStatusChanged 事件在UI层输出日志
                }
                await Task.Delay(100, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"监控轮询错误: {ex.Message}");
                await Task.Delay(100, token);
            }
        }
    }

    /// <summary>
    /// 停止测量（终止当前测量并关闭阀门）
    /// </summary>
    public void StopMeasure(int chamberId)
    {
        lock (_lock)
        {
            var chamber = GetChamber(chamberId);
            
            if (chamber.OperationState == ChamberOperationState.Measuring ||
                chamber.OperationState == ChamberOperationState.Calibrating)
            {
                StopVacuumPolling();
                CloseValves(chamberId);
                chamber.OperationState = ChamberOperationState.Idle;
                chamber.EndTime = DateTime.Now;
                chamber.Result = TestResult.NG;
                chamber.FailReason = "用户停止";
                chamber.MeasureCommandSent = false;
                chamber.CalibrationCommandSent = false;
                
                _syncContext?.Post(_ => OnChamberStateChanged?.Invoke(chamberId, "Stopped"), null);
                _syncContext?.Post(_ => OnOperationCompleted?.Invoke(chamberId, TestResult.NG, "用户停止"), null);
                Log($"腔体{chamberId}: 测量已停止");
            }
        }
    }

    /// <summary>
    /// 开始校准（设置腔体状态为 Calibrating）
    /// </summary>
    public void StartCalibration(int chamberId)
    {
        lock (_lock)
        {
            var chamber = GetChamber(chamberId);
            chamber.OperationState = ChamberOperationState.Calibrating;
            chamber.MeasureCommandSent = false;
            chamber.CalibrationCommandSent = false;
            _syncContext?.Post(_ => OnChamberStateChanged?.Invoke(chamberId, "Calibrating"), null);
            Log($"腔体{chamberId}: 开始校准");
        }
    }

    /// <summary>
    /// 获取当前真空度值（mbar）
    /// </summary>
    public double GetCurrentVacuumValue(int index = 0)
    {
        if (_lastHardwareStatus == null)
            return 0;
        return index switch
        {
            0 => ConvertVoltageToMbar(_lastHardwareStatus.P1Voltage),
            1 => ConvertVoltageToMbar(_lastHardwareStatus.P2Voltage),
            2 => ConvertVoltageToMbar(_lastHardwareStatus.P3Voltage),
            3 => ConvertVoltageToMbar(_lastHardwareStatus.P4Voltage),
            _ => ConvertVoltageToMbar(_lastHardwareStatus.P1Voltage)
        };
    }

    /// <summary>
    /// 将电压值转换为真空度(mbar)
    /// 公式: p = 10^((U - (6.143 + VacuumGaugeVoltageOffset)) / 1.286)，与 RGA 项目 VacuumGaugePressure 保持一致
    /// </summary>
    private double ConvertVoltageToMbar(double voltage)
    {
        if (voltage <= 0 || double.IsNaN(voltage) || double.IsInfinity(voltage))
            return 0;
        // p = 10^((U - c) / 1.286), c = 6.143 + VacuumGaugeVoltageOffset
        double c = 6.143 + VacuumGaugeVoltageOffset;
        var pressure = Math.Pow(10.0, (voltage - c) / 1.286);
        return double.IsNaN(pressure) || double.IsInfinity(pressure) ? 0 : pressure;
    }

    public void Dispose()
    {
        _hardwareService.Dispose();
    }

    private void Log(string message)
    {
        _syncContext?.Post(_ => OnLogMessage?.Invoke($"[Gateway] {message}"), null);
    }
}
