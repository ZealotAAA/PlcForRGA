using System.IO.Ports;
using System.Threading;
using PlcSimulator.Models;

namespace PlcSimulator.Services;

/// <summary>
/// 硬件设备通讯服务（串口）
/// </summary>
public class HardwareService : IDisposable
{
    private SerialPort? _serialPort;
    private CancellationTokenSource? _readCts;
    private bool _isConnected;
    private SynchronizationContext? _syncContext;

    public event Action<HardwareStatus>? OnStatusReceived;
    public event Action<string>? OnLogMessage;
    public event Action<bool>? OnConnectionChanged;

    public bool IsConnected => _isConnected;

    public HardwareService()
    {
        // 延迟捕获 SynchronizationContext，由 MainForm.Load 时主动设置
    }

    /// <summary>
    /// 由 MainForm.Load 调用，设置 UI 线程的 SynchronizationContext
    /// </summary>
    public void SetSynchronizationContext(SynchronizationContext? context)
    {
        _syncContext = context;
    }

    public string[] GetAvailablePorts()
    {
        return SerialPort.GetPortNames();
    }

    public bool Connect(string portName, int baudRate = 115200)
    {
        try
        {
            Disconnect();

            _serialPort = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
            {
                ReadTimeout = 2000,
                WriteTimeout = 2000
            };

            _serialPort.Open();

            // 验证设备：发送轮询并等待响应
            var pollCommand = new byte[14];
            pollCommand[0] = 0xFE;
            pollCommand[13] = 0xFF;

            _serialPort.Write(pollCommand, 0, pollCommand.Length);
            Log($"发送设备验证轮询...");

            // 等待响应（最多2秒）
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool gotResponse = false;

            while (sw.ElapsedMilliseconds < 2000)
            {
                if (_serialPort.BytesToRead >= 14)
                {
                    var response = new byte[14];
                    _serialPort.Read(response, 0, 14);

                    // 验证是否为有效的RGA响应帧（0xFE...0xFF）
                    if (response[0] == 0xFE && response[13] == 0xFF)
                    {
                        gotResponse = true;
                        Log($"设备验证成功: {BitConverter.ToString(response).Replace("-", " ")}");
                        break;
                    }
                }
                Thread.Sleep(10);
            }

            if (!gotResponse)
            {
                Log($"设备验证失败: 未收到有效响应（可能是别的设备或端口被占用）");
                _serialPort.Close();
                _serialPort.Dispose();
                _serialPort = null;
                _isConnected = false;
                return false;
            }

            _isConnected = true;
            Log($"硬件串口已连接: {portName} @ {baudRate}bps");

            // 开始读取数据
            _readCts = new CancellationTokenSource();
            Task.Run(() => ReadLoop(_readCts.Token));

            _syncContext?.Post(_ => OnConnectionChanged?.Invoke(true), null);
            return true;
        }
        catch (Exception ex)
        {
            Log($"硬件串口连接失败: {ex.Message}");
            _isConnected = false;
            return false;
        }
    }

    public void Disconnect()
    {
        try
        {
            _readCts?.Cancel();
            _readCts?.Dispose();
            _readCts = null;

            if (_serialPort != null && _serialPort.IsOpen)
            {
                _serialPort.Close();
                _serialPort.Dispose();
                _serialPort = null;
            }

            _isConnected = false;
            _syncContext?.Post(_ => OnConnectionChanged?.Invoke(false), null);
            Log("硬件串口已断开");
        }
        catch (Exception ex)
        {
            Log($"断开串口错误: {ex.Message}");
        }
    }

    /// <summary>
    /// 发送命令到硬件设备
    /// </summary>
    public bool SendCommand(byte[] command)
    {
        if (_serialPort == null || !_serialPort.IsOpen)
        {
            Log("串口未连接，无法发送命令");
            return false;
        }

        try
        {
            _serialPort.Write(command, 0, command.Length);
            Log($"» {BitConverter.ToString(command).Replace("-", " ")}");
            return true;
        }
        catch (Exception ex)
        {
            Log($"发送命令失败: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// 发送控制命令（继电器、灯等）
    /// </summary>
    public bool SendControl(byte relay9_14, byte relay1_8, byte lamp, byte io)
    {
        var command = HardwareStatus.CreateCommand(relay9_14, relay1_8, lamp, io);
        return SendCommand(command);
    }

    /// <summary>
    /// 发送轮询请求（data[4]-data[12]发送0x00获取硬件状态）
    /// </summary>
    public bool SendPoll()
    {
        var command = new byte[14];
        command[0] = 0xFE;
        command[13] = 0xFF;
        // 其他字节默认为0
        return SendCommand(command);
    }

    /// <summary>
    /// 发送带电磁阀状态的轮询请求（保持当前阀门状态）
    /// </summary>
    public bool SendPollWithValves(byte relay9_14, byte relay1_8)
    {
        var command = new byte[14];
        command[0] = 0xFE;
        command[1] = relay9_14;  // V10等
        command[2] = relay1_8;   // V1/V3
        command[13] = 0xFF;
        return SendCommand(command);
    }

    private async Task ReadLoop(CancellationToken token)
    {
        var overflow = new List<byte>();

        while (!token.IsCancellationRequested && _serialPort != null && _serialPort.IsOpen)
        {
            try
            {
                int available = _serialPort.BytesToRead;
                if (available <= 0)
                {
                    await Task.Delay(50, token);
                    continue;
                }

                var readBuf = new byte[available];
                int bytesRead = _serialPort.Read(readBuf, 0, available);
                overflow.AddRange(readBuf.Take(bytesRead));

                int pos = 0;
                while (pos + 14 <= overflow.Count)
                {
                    int feIdx = -1;
                    for (int i = pos; i < pos + 14; i++)
                    {
                        if (overflow[i] == 0xFE)
                        {
                            feIdx = i;
                            break;
                        }
                    }

                    if (feIdx == -1)
                    {
                        overflow.RemoveRange(0, pos + 14);
                        break;
                    }

                    if (feIdx + 13 < overflow.Count && overflow[feIdx + 13] == 0xFF)
                    {
                        var frame = overflow.Skip(feIdx).Take(14).ToArray();
                        var status = HardwareStatus.Parse(frame);
                        var hex = BitConverter.ToString(frame).Replace("-", " ");
                        _syncContext?.Post(_ => OnStatusReceived?.Invoke(status), null);
                        _syncContext?.Post(_ => OnLogMessage?.Invoke($"<< {hex}"), null);

                        overflow.RemoveRange(0, feIdx + 14);
                    }
                    else
                    {
                        if (feIdx > 0)
                        {
                            var discarded = BitConverter.ToString(overflow.Take(feIdx).ToArray()).Replace("-", " ");
                            _syncContext?.Post(_ => OnLogMessage?.Invoke($"[Hardware] 丢弃前导字节: {discarded}"), null);
                            overflow.RemoveRange(0, feIdx);
                        }
                        break;
                    }
                }

                await Task.Delay(50, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (TimeoutException)
            {
                await Task.Delay(50, token);
            }
            catch (Exception ex)
            {
                _syncContext?.Post(_ => OnLogMessage?.Invoke($"[Hardware] 读取错误: {ex.Message}"), null);
                await Task.Delay(100, token);
            }
        }
    }

    private void Log(string message)
    {
        _syncContext?.Post(_ => OnLogMessage?.Invoke($"[Hardware] {message}"), null);
    }

    public void Dispose()
    {
        Disconnect();
    }
}
