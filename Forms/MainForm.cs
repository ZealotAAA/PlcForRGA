using PlcSimulator.Models;
using PlcSimulator.Services;
using System.Net.Sockets;
using System.Net;
using System.Windows.Forms;
using System.Drawing;

namespace PlcSimulator.Forms;

public class MainForm : Form
{
    // 服务
    private readonly GatewayService _gateway = new();

    // 控件 - 连接配置
    private TextBox _txtServerIp = null!;
    private TextBox _txtServerPort = null!;
    private Button _btnConnect = null!;
    private Label _lblConnectStatus = null!;

    // TCP
    private TcpClient? _tcpClient;
    private NetworkStream? _tcpStream;
    private CancellationTokenSource? _clientCts;
    private bool _isClientConnected = false;
    private readonly object _tcpWriteLock = new();

    private void SafeInvoke(Action action)
    {
        if (IsHandleCreated && !IsDisposed)
        {
            Invoke(action);
        }
    }

    // 控件 - 硬件串口
    private ComboBox _cmbComPort = null!;
    private ComboBox _cmbBaudRate = null!;
    private Button _btnConnectCom = null!;
    private Label _lblComStatus = null!;

    // 控件 - 腔体
    private Panel _pnlChambers = null!;
    private Label[] _lblChamberStates = new Label[16];
    private Label[] _lblChamberVacuumValues = new Label[16];

    // 控件 - 腔体控制
    private ComboBox _cmbChamberSelect = null!;
    private TextBox _txtVacuumThreshold = null!;
    private Button _btnV2NGAlarm = null!;
    private Button _btnComplete = null!;
    private Button _btnMeasureStart = null!;

    // 控件 - 状态显示
    private TextBox _txtLog = null!;

    // 指标 - 上行状态
    private Label _lblDeviceStatus = null!;
    private Label _lblP3Vacuum = null!;
    private ComboBox _cmbVacuumSelect = null!; // 真空值选择 P1/P2/P3/P4
    private int _selectedVacuumIndex = 2; // 选中的真空值索引（默认P3）
    private Label _lblTestResult = null!;
    private Label _lblTestPressure = null!;
    private Label _lblFailReason = null!;
    private Label _lblEndTime = null!;

    // 指标 - 下行状态（电磁阀）
    private Label _lblHardwareV1 = null!;
    private Label _lblHardwareV3 = null!;
    private Label _lblHardwareV10 = null!;
    private Button _btnHardwareV1 = null!;
    private Button _btnHardwareV3 = null!;
    private Button _btnHardwareV10 = null!;

    private int _selectedChamber = 1;
    private bool _waitingForMeasureResponse = false; // 等待测量响应
    private bool _waitingForCalibrationResponse = false; // 等待校准响应
    private bool _waitingForDeviceStatusResult = false; // MeasEnd后等待Device,Status结果
    private bool _waitingForCalibrationStatusResult = false; // CaliEnd后等待Device,Status结果
    private bool _manualStatusQuery = false; // 是否为手动查询（循环测试期间手动查询RGA）
    private string _currentOperationType = ""; // 当前操作类型：Measure 或 Cali
    private int _pendingChamberId = 0; // 等待 Standby 后待发送的腔体号
    private string _pendingCommand = ""; // 等待 Standby 后待发送的命令
    private DateTime _lastLogTime = DateTime.MinValue; // 上次日志输出时间
    private const int LogIntervalMs = 1000; // 日志输出间隔（毫秒）
    private DateTime _lastValveToggleTime = DateTime.MinValue; // 上次手动阀门操作时间
    private const int ValveToggleProtectMs = 500; // 阀门操作保护期（毫秒）
    private bool _isVentingInProgress = false; // 防止放气流程重复执行
    private CancellationTokenSource? _ventingCts; // 放气流程取消令牌
    private bool _waitingForStopResponse = false; // 等待Stop指令响应
    private bool _waitingForStopInVenting = false; // 抽真空阶段中止时等待OK响应
    private bool _waitingForCalibrationStopResponse = false; // 等待校准Stop指令响应
    private bool _waitingForCalibrationStopInVenting = false; // 抽真空阶段中止时等待OK响应
    private bool _waitingForCycleTestStopResponse = false; // 等待循环测试Stop响应
    private bool _waitingForSingleCycleTestStopResponse = false; // 等待循环单测Stop响应
    private DateTime _stopWaitDeadline = DateTime.MinValue; // Stop等待超时截止时间
    private const int StopWaitTimeoutMs = 5000; // Stop等待超时时间（毫秒）
    private bool _valvesClosedOnTimeout = false; // 超时时是否已关闭阀门
    private bool _waitingForAlarmStatusResponse = false; // 报警后等待Device,Status响应
    private DateTime _alarmStatusWaitDeadline = DateTime.MinValue; // 报警状态等待超时截止时间
    private const int AlarmStatusWaitTimeoutMs = 10000; // 报警状态等待超时时间（毫秒）
    private bool _alarmTriggeredVenting = false; // 报警触发的放气，避免循环测试重复放气
    private string _pendingPostStatusAction = ""; // 收到Status后待执行的动作：StopMeasure, StopCali, Venting, CaliStop等
    private DateTime _statusWaitDeadline = DateTime.MinValue; // OK/FAIL后状态等待超时截止时间
    private const int StatusWaitTimeoutMs = 10000; // OK/FAIL后状态等待超时时间（毫秒）

    // 循环测试相关
    private Button _btnCycleTest = null!;
    private Button _btnCycleSingleTest = null!; // 循环单测按钮
    private Button _btnManualReset = null!; // 手动重置按钮
    private bool _isSingleCycleRunning = false; // 循环单测是否运行中
    private CancellationTokenSource? _singleCycleCts; // 循环单测取消令牌
    private int _singleCycleCount = 0; // 循环单测次数
    private Label _lblCycleTestStatus = null!;
    private bool _isCycleTestRunning = false; // 循环测试是否运行中
    private int _currentCycleChamber = 1; // 当前循环测试的腔体号
    private int _cycleTestCount = 0; // 循环测试总次数
    private CancellationTokenSource? _cycleTestCts; // 循环测试取消令牌

    public MainForm()
    {
        InitializeComponent();
        InitializeEvents();
        UpdateComPorts();
        this.Load += (s, e) =>
        {
            _gateway.SetSynchronizationContext(SynchronizationContext.Current);
            AutoConnectCom();
            AutoConnectRGA();
        };
    }

    private async Task AutoConnectCom()
    {
        await Task.Delay(500); // 等待UI完全加载
        try
        {
            const int baudRate = 115200;
            var ports = _gateway.Hardware.GetAvailablePorts();

            foreach (var portName in ports.OrderBy(p => int.TryParse(p.Replace("COM", ""), out var n) ? n : 999))
            {
                // 跳过大于20的COM口（减少扫描时间）
                if (!int.TryParse(portName.Replace("COM", ""), out var portNum) || portNum > 20)
                    continue;

                AppendLog($"正在检测 {portName}...");

                if (_gateway.Hardware.Connect(portName, baudRate))
                {
                    AppendLog($"自动连接成功: {portName} @ {baudRate}bps");
                    return;
                }
                else
                {
                    AppendLog($"{portName} 不是RGA设备或无响应");
                }
            }

            AppendLog("未检测到RGA设备，请手动选择串口");
        }
        catch (Exception ex)
        {
            AppendLog($"自动连接COM失败: {ex.Message}");
        }
    }

    private async Task AutoConnectRGA()
    {
        await Task.Delay(1000); // 等待UI完全加载后连接
        if (_isClientConnected)
        {
            AppendLog("RGA已连接，跳过自动连接");
            return;
        }
        try
        {
            var ip = _txtServerIp.Text.Trim();
            var port = int.Parse(_txtServerPort.Text.Trim());
            AppendLog($"正在自动连接RGA {ip}:{port}...");
            _tcpClient = new TcpClient();
            _clientCts = new CancellationTokenSource();
            await _tcpClient.ConnectAsync(ip, port);
            _tcpStream = _tcpClient.GetStream();
            _isClientConnected = true;
            _btnConnect.Text = "断开";
            _btnConnect.BackColor = Color.FromArgb(200, 80, 80);
            _lblConnectStatus.Text = $"已连接: {ip}:{port}";
            _lblConnectStatus.ForeColor = Color.Lime;
            AppendLog($"RGA TCP已连接到 {ip}:{port}");
            _ = ReadFromRGA(_clientCts.Token);
        }
        catch (Exception ex)
        {
            AppendLog($"RGA自动连接失败: {ex.Message}");
            // 连接失败时保持UI状态不变
        }
    }

    private void InitializeComponent()
    {
        this.Text = "RGA通讯网关";
        this.Size = new Size(1400, 950);
        this.StartPosition = FormStartPosition.CenterScreen;
        this.BackColor = Color.FromArgb(45, 45, 48);
        this.ForeColor = Color.White;
        this.Font = new Font("Microsoft YaHei UI", 10F);

        var mainLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            RowCount = 4,
            ColumnCount = 2,
            Padding = new Padding(15),
            BackColor = Color.FromArgb(45, 45, 48)
        };

        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 220)); // 连接配置
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 240)); // 状态显示
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));   // 腔体
        mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));   // 日志

        // 第1行
        mainLayout.Controls.Add(CreateConnectionPanel(), 0, 0);
        mainLayout.Controls.Add(CreateHardwarePanel(), 1, 0);

        // 第2行
        mainLayout.Controls.Add(CreateTerminalStatusPanel(), 0, 1);
        mainLayout.Controls.Add(CreateHardwareStatusPanel(), 1, 1);

        // 第3-4行
        var chambersPanel = CreateChambersPanel();
        mainLayout.SetRowSpan(chambersPanel, 2);
        mainLayout.Controls.Add(chambersPanel, 0, 2);

        var logPanel = CreateLogPanel();
        mainLayout.SetRowSpan(logPanel, 2);
        mainLayout.Controls.Add(logPanel, 1, 2);

        this.Controls.Add(mainLayout);
    }

    private Panel CreateConnectionPanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(55, 55, 58),
            Padding = new Padding(15)
        };

        var title = new Label
        {
            Text = "TCP连接",
            Dock = DockStyle.Top,
            Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
            ForeColor = Color.FromArgb(0, 180, 220),
            Padding = new Padding(0, 5, 0, 15)
        };

        // IP地址
        var ipLabel = new Label { Text = "IP地址", Top = 40, Left = 15, Width = 55, ForeColor = Color.FromArgb(150, 150, 150) };
        _txtServerIp = new TextBox
        {
            Text = "192.168.1.54",
            Top = 37,
            Left = 75,
            Width = 130,
            Font = new Font("Microsoft YaHei UI", 10F)
        };

        // 端口
        var portLabel = new Label { Text = "端口", Top = 40, Left = 215, Width = 40, ForeColor = Color.FromArgb(150, 150, 150) };
        _txtServerPort = new TextBox
        {
            Text = "9002",
            Top = 37,
            Left = 260,
            Width = 80,
            Font = new Font("Microsoft YaHei UI", 10F)
        };

        // 连接按钮
        _btnConnect = new Button
        {
            Text = "连接",
            Top = 32,
            Left = 355,
            Width = 90,
            Height = 35,
            BackColor = Color.FromArgb(0, 150, 200),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Microsoft YaHei UI", 10F)
        };

        // 连接状态
        _lblConnectStatus = new Label
        {
            Text = "未连接",
            Top = 40,
            Left = 455,
            Width = 130,
            ForeColor = Color.Red,
            TextAlign = ContentAlignment.MiddleLeft
        };

        panel.Controls.AddRange(new Control[] {
            title,
            ipLabel, _txtServerIp,
            portLabel, _txtServerPort,
            _btnConnect, _lblConnectStatus
        });

        return panel;
    }

    private Panel CreateHardwarePanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(55, 55, 58),
            Padding = new Padding(15)
        };

        var title = new Label
        {
            Text = "硬件设备连接 (串口)",
            Dock = DockStyle.Top,
            Font = new Font("Microsoft YaHei UI", 13F, FontStyle.Bold),
            ForeColor = Color.FromArgb(220, 180, 0),
            Padding = new Padding(0, 5, 0, 15)
        };

        // 串口
        var comLabel = new Label { Text = "串口号", Top = 40, Left = 10, Width = 55 };
        _cmbComPort = new ComboBox
        {
            Top = 37,
            Left = 65,
            Width = 130,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = new Font("Microsoft YaHei UI", 10F)
        };
        _cmbComPort.Items.AddRange(Enumerable.Range(1, 20).Select(i => $"COM{i}").ToArray());
        _cmbComPort.SelectedIndex = 2; // COM3

        // 波特率
        var baudLabel = new Label { Text = "波特率", Top = 40, Left = 205, Width = 50 };
        _cmbBaudRate = new ComboBox
        {
            Top = 37,
            Left = 260,
            Width = 100,
            DropDownStyle = ComboBoxStyle.DropDown,
            Font = new Font("Microsoft YaHei UI", 10F)
        };
        _cmbBaudRate.Items.AddRange(new[] { "9600", "19200", "38400", "57600", "115200" });
        _cmbBaudRate.SelectedIndex = 4; // 115200

        // 连接按钮
        _btnConnectCom = new Button
        {
            Text = "连接",
            Top = 35,
            Left = 390,
            Width = 90,
            Height = 35,
            BackColor = Color.FromArgb(80, 160, 80),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Microsoft YaHei UI", 10F)
        };

        // 状态
        _lblComStatus = new Label
        {
            Text = "未连接",
            Top = 43,
            Left = 490,
            Width = 100,
            ForeColor = Color.Gray
        };

        // 腔体控制
        var chamberLabel = new Label { Text = "腔体", Top = 90, Left = 15, Width = 50 };
        _cmbChamberSelect = new ComboBox
        {
            Top = 87,
            Left = 65,
            Width = 100,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = new Font("Microsoft YaHei UI", 10F)
        };
        for (int i = 1; i <= 16; i++) _cmbChamberSelect.Items.Add($"腔体 {i}");
        _cmbChamberSelect.SelectedIndex = 0;

        _btnV2NGAlarm = new Button
        {
            Text = "测量",
            Top = 85,
            Left = 210,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(0, 150, 200),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        _btnComplete = new Button
        {
            Text = "校准",
            Top = 85,
            Left = 330,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(100, 100, 180),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        _btnMeasureStart = new Button
        {
            Text = "查询RGA",
            Top = 85,
            Left = 450,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(0, 150, 200),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        // 循环测试按钮
        _btnCycleTest = new Button
        {
            Text = "循环测试",
            Top = 130,
            Left = 15,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(180, 100, 50),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        // 循环单测按钮
        _btnCycleSingleTest = new Button
        {
            Text = "循环单测",
            Top = 130,
            Left = 210,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(50, 150, 50),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        // 手动重置按钮
        _btnManualReset = new Button
        {
            Text = "手动重置",
            Top = 130,
            Left = 320,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(128, 128, 128),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        // 循环测试状态标签
        _lblCycleTestStatus = new Label
        {
            Text = "未运行",
            Top = 135,
            Left = 120,
            Width = 80,
            ForeColor = Color.Gray,
            TextAlign = ContentAlignment.MiddleLeft
        };

        // 真空阈值（放在循环测试按钮下方）
        var vacuumLabel = new Label { Text = "真空阈值", Top = 175, Left = 15, Width = 85 };
        _txtVacuumThreshold = new TextBox
        {
            Text = "5E-1",
            Top = 172,
            Left = 100,
            Width = 120,
            Font = new Font("Microsoft YaHei UI", 10F)
        };
        var vacuumUnit = new Label { Text = "mbar", Top = 175, Left = 225, Width = 70 };
        panel.Controls.AddRange(new Control[] {
            title, comLabel, _cmbComPort, baudLabel, _cmbBaudRate,
            _btnConnectCom, _lblComStatus,
            chamberLabel, _cmbChamberSelect, _btnV2NGAlarm, _btnComplete, _btnMeasureStart,
            _btnCycleTest, _btnCycleSingleTest, _btnManualReset, _lblCycleTestStatus,
            vacuumLabel, _txtVacuumThreshold, vacuumUnit
        });

        return panel;
    }

    private Panel CreateTerminalStatusPanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(55, 55, 58),
            Padding = new Padding(15)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            RowCount = 7,
            ColumnCount = 1,
            Height = 168,
            BackColor = Color.Transparent
        };

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));  // 标题行
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));  // 间距
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));  // 第一行指标
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));  // 间距
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));  // 第二行指标
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));  // 间距
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));  // 第三行指标

        // 标题
        var title = new Label
        {
            Text = "设备终端状态 (上行)",
            Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
            ForeColor = Color.FromArgb(0, 220, 120),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            Padding = new Padding(0, 0, 0, 4)
        };

        // 第一行：设备状态、P3真空值
        var row1 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(45, 45, 48),
            ColumnCount = 8,
            RowCount = 1,
            Padding = new Padding(8, 0, 0, 0)
        };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));   // 设备状态 标题
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));   // 间距
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));  // 设备状态 值
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));   // 间距
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));   // P3真空值 标题
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));   // 间距
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));  // P3真空值 值
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 填充剩余空间

        var lblStatusTitle = new Label { Text = "设备状态", Font = new Font("Microsoft YaHei UI", 10F), ForeColor = Color.FromArgb(150, 150, 150), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var lblStatusValue = new Label { Text = "", Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold), ForeColor = Color.Lime, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var lblP3Title = new Label { Text = "真空值", Font = new Font("Microsoft YaHei UI", 10F), ForeColor = Color.FromArgb(150, 150, 150), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var lblP3Value = new Label { Text = "", Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold), ForeColor = Color.Lime, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var sp1_1 = new Label { BackColor = Color.Transparent, Dock = DockStyle.Fill };
        var sp1_2 = new Label { BackColor = Color.Transparent, Dock = DockStyle.Fill };
        var sp1_3 = new Label { BackColor = Color.Transparent, Dock = DockStyle.Fill };

        row1.Controls.Add(lblStatusTitle, 0, 0);
        row1.Controls.Add(sp1_1, 1, 0);
        row1.Controls.Add(lblStatusValue, 2, 0);
        row1.Controls.Add(sp1_2, 3, 0);
        row1.Controls.Add(lblP3Title, 4, 0);
        row1.Controls.Add(sp1_3, 5, 0);
        row1.Controls.Add(lblP3Value, 6, 0);

        // 第二行：测试结果、测试值
        var row2 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(45, 45, 48),
            ColumnCount = 8,
            RowCount = 1,
            Padding = new Padding(8, 0, 0, 0)
        };
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));   // 测试结果 标题
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));   // 间距
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));  // 测试结果 值
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));   // 间距
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));   // 测试值 标题
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));   // 间距
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));  // 测试值 值
        row2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 填充剩余空间

        var lblResultTitle = new Label { Text = "测试结果", Font = new Font("Microsoft YaHei UI", 10F), ForeColor = Color.FromArgb(150, 150, 150), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var lblResultValue = new Label { Text = "", Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold), ForeColor = Color.Lime, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var lblPressureTitle = new Label { Text = "测试值", Font = new Font("Microsoft YaHei UI", 10F), ForeColor = Color.FromArgb(150, 150, 150), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var lblPressureValue = new Label { Text = "", Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold), ForeColor = Color.Lime, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var sp2_1 = new Label { BackColor = Color.Transparent, Dock = DockStyle.Fill };
        var sp2_2 = new Label { BackColor = Color.Transparent, Dock = DockStyle.Fill };
        var sp2_3 = new Label { BackColor = Color.Transparent, Dock = DockStyle.Fill };

        row2.Controls.Add(lblResultTitle, 0, 0);
        row2.Controls.Add(sp2_1, 1, 0);
        row2.Controls.Add(lblResultValue, 2, 0);
        row2.Controls.Add(sp2_2, 3, 0);
        row2.Controls.Add(lblPressureTitle, 4, 0);
        row2.Controls.Add(sp2_3, 5, 0);
        row2.Controls.Add(lblPressureValue, 6, 0);

        // 第三行：FAIL原因、结束时间
        var row3 = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(45, 45, 48),
            ColumnCount = 8,
            RowCount = 1,
            Padding = new Padding(8, 0, 0, 0)
        };
        row3.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));   // FAIL原因 标题
        row3.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));   // 间距
        row3.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));  // FAIL原因 值
        row3.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));   // 间距
        row3.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));   // 结束时间 标题
        row3.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 10));   // 间距
        row3.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 270));  // 结束时间 值
        row3.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));   // 填充剩余空间

        var lblFailTitle = new Label { Text = "FAIL原因", Font = new Font("Microsoft YaHei UI", 10F), ForeColor = Color.FromArgb(150, 150, 150), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var lblFailValue = new Label { Text = "", Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold), ForeColor = Color.Lime, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var lblTimeTitle = new Label { Text = "结束时间", Font = new Font("Microsoft YaHei UI", 10F), ForeColor = Color.FromArgb(150, 150, 150), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var lblTimeValue = new Label { Text = "", Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold), ForeColor = Color.Lime, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        var sp3_1 = new Label { BackColor = Color.Transparent, Dock = DockStyle.Fill };
        var sp3_2 = new Label { BackColor = Color.Transparent, Dock = DockStyle.Fill };
        var sp3_3 = new Label { BackColor = Color.Transparent, Dock = DockStyle.Fill };

        row3.Controls.Add(lblFailTitle, 0, 0);
        row3.Controls.Add(sp3_1, 1, 0);
        row3.Controls.Add(lblFailValue, 2, 0);
        row3.Controls.Add(sp3_2, 3, 0);
        row3.Controls.Add(lblTimeTitle, 4, 0);
        row3.Controls.Add(sp3_3, 5, 0);
        row3.Controls.Add(lblTimeValue, 6, 0);

        _lblDeviceStatus = lblStatusValue;
        _lblP3Vacuum = lblP3Value;
        _lblTestResult = lblResultValue;
        _lblTestPressure = lblPressureValue;
        _lblFailReason = lblFailValue;
        _lblEndTime = lblTimeValue;

        layout.Controls.Add(title, 0, 0);
        layout.Controls.Add(row1, 0, 2);
        layout.Controls.Add(row2, 0, 4);
        layout.Controls.Add(row3, 0, 6);

        panel.Controls.Add(layout);

        return panel;
    }

    private Panel CreateHardwareStatusPanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(55, 55, 58),
            Padding = new Padding(15)
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            RowCount = 3,
            ColumnCount = 1,
            Height = 90,
            BackColor = Color.Transparent
        };

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));  // 标题行
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));   // 间距
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));   // 指标行

        // 标题
        var title = new Label
        {
            Text = "硬件设备状态 (下行)",
            Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
            ForeColor = Color.FromArgb(220, 180, 0),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            Padding = new Padding(0, 0, 0, 4)
        };

        // 指标行背景 - 使用TableLayoutPanel实现横向均匀排列
        var valvePanel = new TableLayoutPanel
        {
            BackColor = Color.FromArgb(45, 45, 48),
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
            Padding = new Padding(8, 0, 8, 0)
        };
        valvePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        valvePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
        valvePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));

        // V1电磁阀
        var panelV1 = new TableLayoutPanel { BackColor = Color.Transparent, Dock = DockStyle.Fill, CellBorderStyle = TableLayoutPanelCellBorderStyle.None };
        panelV1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelV1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelV1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelV1.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _lblHardwareV1 = new Label { Text = "关", Font = new Font("Consolas", 10F, FontStyle.Bold), ForeColor = Color.Gray, TextAlign = ContentAlignment.MiddleCenter, AutoSize = false, Width = 50 };
        var lblV1Title = new Label { Text = "V1", Font = new Font("Microsoft YaHei UI", 9F), ForeColor = Color.FromArgb(150, 150, 150), TextAlign = ContentAlignment.MiddleCenter, AutoSize = false, Width = 46 };
        _btnHardwareV1 = new Button { Text = "开关", Font = new Font("Microsoft YaHei UI", 8F), AutoSize = false, Width = 66, Height = 32, BackColor = Color.FromArgb(80, 80, 80), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        panelV1.Controls.Add(lblV1Title, 0, 0);
        panelV1.Controls.Add(_lblHardwareV1, 1, 0);
        panelV1.Controls.Add(_btnHardwareV1, 2, 0);

        // V3电磁阀
        var panelV3 = new TableLayoutPanel { BackColor = Color.Transparent, Dock = DockStyle.Fill, CellBorderStyle = TableLayoutPanelCellBorderStyle.None };
        panelV3.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelV3.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelV3.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelV3.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _lblHardwareV3 = new Label { Text = "关", Font = new Font("Consolas", 10F, FontStyle.Bold), ForeColor = Color.Gray, TextAlign = ContentAlignment.MiddleCenter, AutoSize = false, Width = 50 };
        var lblV3Title = new Label { Text = "V3", Font = new Font("Microsoft YaHei UI", 9F), ForeColor = Color.FromArgb(150, 150, 150), TextAlign = ContentAlignment.MiddleCenter, AutoSize = false, Width = 46 };
        _btnHardwareV3 = new Button { Text = "开关", Font = new Font("Microsoft YaHei UI", 8F), AutoSize = false, Width = 66, Height = 32, BackColor = Color.FromArgb(80, 80, 80), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        panelV3.Controls.Add(lblV3Title, 0, 0);
        panelV3.Controls.Add(_lblHardwareV3, 1, 0);
        panelV3.Controls.Add(_btnHardwareV3, 2, 0);

        // V10电磁阀
        var panelV10 = new TableLayoutPanel { BackColor = Color.Transparent, Dock = DockStyle.Fill, CellBorderStyle = TableLayoutPanelCellBorderStyle.None };
        panelV10.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelV10.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelV10.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panelV10.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _lblHardwareV10 = new Label { Text = "关", Font = new Font("Consolas", 10F, FontStyle.Bold), ForeColor = Color.Gray, TextAlign = ContentAlignment.MiddleCenter, AutoSize = false, Width = 50 };
        var lblV10Title = new Label { Text = "V10", Font = new Font("Microsoft YaHei UI", 9F), ForeColor = Color.FromArgb(150, 150, 150), TextAlign = ContentAlignment.MiddleCenter, AutoSize = false, Width = 46 };
        _btnHardwareV10 = new Button { Text = "开关", Font = new Font("Microsoft YaHei UI", 8F), AutoSize = false, Width = 66, Height = 32, BackColor = Color.FromArgb(80, 80, 80), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
        panelV10.Controls.Add(lblV10Title, 0, 0);
        panelV10.Controls.Add(_lblHardwareV10, 1, 0);
        panelV10.Controls.Add(_btnHardwareV10, 2, 0);

        valvePanel.Controls.Add(panelV1, 0, 0);
        valvePanel.Controls.Add(panelV3, 1, 0);
        valvePanel.Controls.Add(panelV10, 2, 0);

        layout.Controls.Add(title, 0, 0);
        layout.Controls.Add(valvePanel, 0, 2);

        panel.Controls.Add(layout);

        return panel;
    }

    private Panel CreateChambersPanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(55, 55, 58),
            Padding = new Padding(15)
        };

        // 标题行布局（标题 + 下拉框）
        var titleLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 45,
            BackColor = Color.Transparent,
            ColumnCount = 3,
            RowCount = 1,
            Padding = new Padding(0, 5, 0, 15)
        };
        titleLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150)); // 标题（最小宽度）
        titleLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 20)); // 间距
        titleLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));   // 下拉框

        var title = new Label
        {
            Text = "腔体状态",
            Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold),
            ForeColor = Color.FromArgb(180, 180, 0),
            Dock = DockStyle.Fill,
            AutoSize = false,
            Width = 150
        };

        _cmbVacuumSelect = new ComboBox
        {
            Anchor = AnchorStyles.Top,
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(30, 30, 30),
            ForeColor = Color.Lime,
            Font = new Font("Microsoft YaHei UI", 9F),
            Items = { "P1", "P2", "P3", "P4" },
            SelectedIndex = 2 // 默认选择P3
        };
        _cmbVacuumSelect.SelectedIndexChanged += (s, e) =>
        {
            _selectedVacuumIndex = _cmbVacuumSelect.SelectedIndex;
            _gateway.SelectedVacuumIndex = _selectedVacuumIndex;
        };

        titleLayout.Controls.Add(title, 0, 0);
        titleLayout.Controls.Add(_cmbVacuumSelect, 2, 0);

        _pnlChambers = new Panel { Dock = DockStyle.Fill, AutoScroll = true };

        InitializeChamberPanels();

        panel.Controls.Add(_pnlChambers);
        panel.Controls.Add(titleLayout);

        return panel;
    }

    private void InitializeChamberPanels()
    {
        int cols = 4;
        int cellWidth = 130;
        int cellHeight = 75;
        int hSpacing = 12;
        int vSpacing = 22;

        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = cols,
            RowCount = 4,
            Height = 4 * cellHeight + 5 * vSpacing
        };

        for (int i = 0; i < cols; i++)
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, cellWidth + hSpacing));

        for (int i = 0; i < 4; i++)
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, cellHeight + vSpacing));

        for (int i = 0; i < 16; i++)
        {
            var chamberPanel = new Panel
            {
                Width = cellWidth,
                Height = cellHeight,
                BackColor = Color.FromArgb(35, 35, 38),
                BorderStyle = BorderStyle.FixedSingle,
                Tag = i + 1
            };

            // 标题
            var lblTitle = new Label
            {
                Text = $"腔体 {i + 1}",
                Dock = DockStyle.Top,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                BackColor = Color.FromArgb(70, 70, 75),
                ForeColor = Color.White,
                Height = 25
            };

            // 真空计读数显示
            _lblChamberVacuumValues[i] = new Label
            {
                Text = "--",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Consolas", 16F, FontStyle.Bold),
                ForeColor = Color.Lime
            };
            _lblChamberStates[i] = _lblChamberVacuumValues[i];

            chamberPanel.Controls.Add(_lblChamberStates[i]);
            chamberPanel.Controls.Add(lblTitle);

            grid.Controls.Add(chamberPanel, i % cols, i / cols);
        }

        _pnlChambers.Controls.Add(grid);
    }

    private Panel CreateLogPanel()
    {
        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(55, 55, 58),
            Padding = new Padding(15)
        };

        var title = new Label
        {
            Text = "通信日志",
            Dock = DockStyle.Top,
            Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold),
            ForeColor = Color.FromArgb(180, 180, 180),
            Padding = new Padding(0, 5, 0, 15)
        };

        _txtLog = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            BackColor = Color.FromArgb(20, 20, 22),
            ForeColor = Color.White,
            Font = new Font("Consolas", 9F),
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle
        };

        var btnClear = new Button
        {
            Text = "清除日志",
            Dock = DockStyle.Bottom,
            Height = 32,
            BackColor = Color.FromArgb(80, 80, 85),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 10, 0, 0)
        };
        btnClear.Click += (s, e) => _txtLog.Clear();

        panel.Controls.Add(_txtLog);
        panel.Controls.Add(btnClear);
        panel.Controls.Add(title);

        return panel;
    }

    private void InitializeEvents()
    {
        // TCP连接
        _btnConnect.Click += async (s, e) => await ToggleTcpConnection();

        // 串口
        _btnConnectCom.Click += (s, e) => ToggleCom();
        _btnRefreshCom = new Button { Visible = false }; // 占位

        // 腔体选择
        _cmbChamberSelect.SelectedIndexChanged += (s, e) =>
        {
            _selectedChamber = _cmbChamberSelect.SelectedIndex + 1;
        };

        _btnV2NGAlarm.Click += async (s, e) =>
        {
            // 如果正在等待Stop响应，说明之前的中止指令未收到响应
            if (_waitingForStopResponse)
            {
                AppendLog("正在等待Stop响应，请稍候...");
                return;
            }

            // 如果正在等待抽真空阶段的校准Stop响应
            if (_waitingForCalibrationStopInVenting)
            {
                AppendLog("正在等待校准Stop响应，请稍候...");
                return;
            }

            // 如果正在等待抽真空阶段的测量Stop响应
            if (_waitingForStopInVenting)
            {
                AppendLog("正在等待测量Stop响应，请稍候...");
                return;
            }

            // 如果正在测量（等待响应）且未等待Stop响应，点击则发送Stop指令
            if (_waitingForMeasureResponse)
            {
                // 发送 Measure,腔体号,Stop 指令
                if (_tcpStream != null)
                {
                    try
                    {
                        var stopCmd = System.Text.Encoding.ASCII.GetBytes($"Measure,{_selectedChamber},Stop\r\n");
                        lock (_tcpWriteLock)
                        {
                            _tcpStream.Write(stopCmd);
                        }
                        AppendLog($">> RGA: Measure,{_selectedChamber},Stop");
                        _waitingForStopResponse = true;
                        _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);
                        _btnV2NGAlarm.Text = "等待";
                        _btnV2NGAlarm.BackColor = Color.Orange;
                        return;
                    }
                    catch (Exception ex)
                    {
                        AppendLog($"TCP发送Stop失败: {ex.Message}");
                    }
                }
                else
                {
                    AppendLog("RGA未连接，无法发送Stop指令");
                }
                return;
            }

            // 如果腔体正在操作中（等待真空达到阈值阶段），点击则停止
            var chamber = _gateway.GetChamber(_selectedChamber);
            if (chamber.OperationState == ChamberOperationState.Measuring ||
                chamber.OperationState == ChamberOperationState.Calibrating)
            {
                // 通知 RGA 停止测量/校准
                string stopCmd;
                if (chamber.OperationState == ChamberOperationState.Calibrating)
                {
                    stopCmd = $"Cali,{_selectedChamber},Stop\r\n";
                    _waitingForCalibrationStopInVenting = true;
                }
                else
                {
                    stopCmd = $"Measure,{_selectedChamber},Stop\r\n";
                    _waitingForStopInVenting = true;
                }

                _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);

                if (_tcpStream != null)
                {
                    try
                    {
                        var cmdBytes = System.Text.Encoding.ASCII.GetBytes(stopCmd);
                        lock (_tcpWriteLock)
                        {
                            _tcpStream.Write(cmdBytes);
                        }
                        AppendLog($">> RGA: {stopCmd.Trim()}");

                        // 按钮变为等待状态
                        _btnV2NGAlarm.Text = "等待";
                        _btnV2NGAlarm.BackColor = Color.Orange;
                        return;
                    }
                    catch (Exception ex)
                    {
                        AppendLog($"TCP发送Stop失败: {ex.Message}");
                    }
                }
                else
                {
                    AppendLog("RGA未连接，无法发送Stop指令");
                }
                return;
            }

            // 开始测量前检查其他操作
            if (_waitingForCalibrationResponse || _isCycleTestRunning || _isSingleCycleRunning)
            {
                AppendLog("其他操作正在进行中，请先停止");
                return;
            }

            // 更新真空阈值
            if (TryParseVacuumThreshold(_txtVacuumThreshold.Text, out double threshold))
            {
                _gateway.VacuumThreshold = threshold;
            }

            // 开始测量
            _gateway.TriggerV2NGAlarm(_selectedChamber);

            // 按钮变为中止（红色）
            _btnV2NGAlarm.Text = "中止";
            _btnV2NGAlarm.BackColor = Color.Red;

            // 禁用其他操作按钮（查询RGA按钮保持可用）
            _btnComplete.Enabled = false;
            _btnCycleTest.Enabled = false;
            _btnCycleSingleTest.Enabled = false;

            AppendLog($"测量开始 - 腔体{_selectedChamber} 目标真空度: < {_gateway.VacuumThreshold:E1} mbar");
        };

        _btnComplete.Click += async (s, e) =>
        {
            var chamber = _gateway.GetChamber(_selectedChamber);

            // 如果正在等待校准中止响应
            if (_waitingForCalibrationStopResponse)
            {
                AppendLog("正在等待校准中止响应，请稍候...");
                return;
            }

            // 如果正在等待抽真空阶段的校准Stop响应
            if (_waitingForCalibrationStopInVenting)
            {
                AppendLog("正在等待校准Stop响应，请稍候...");
                return;
            }

            // 如果正在校准（等待CaliEnd响应），点击则发送Stop指令
            if (_waitingForCalibrationResponse)
            {
                if (_tcpStream != null)
                {
                    try
                    {
                        var stopCmd = System.Text.Encoding.ASCII.GetBytes($"Cali,{_selectedChamber},Stop\r\n");
                        lock (_tcpWriteLock)
                        {
                            _tcpStream.Write(stopCmd);
                        }
                        AppendLog($">> RGA: Cali,{_selectedChamber},Stop");
                        _waitingForCalibrationStopResponse = true;
                        _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);
                        _btnComplete.Text = "等待";
                        _btnComplete.BackColor = Color.Orange;
                        return;
                    }
                    catch (Exception ex)
                    {
                        AppendLog($"TCP发送Stop失败: {ex.Message}");
                    }
                }
                else
                {
                    AppendLog("RGA未连接，无法发送Stop指令");
                }
                return;
            }

            // 如果腔体正在校准抽真空阶段，点击则停止
            if (chamber.OperationState == ChamberOperationState.Calibrating)
            {
                // 先发送校准停止指令给RGA设备
                if (_tcpStream != null)
                {
                    try
                    {
                        var stopCmd = System.Text.Encoding.ASCII.GetBytes($"Cali,{_selectedChamber},Stop\r\n");
                        lock (_tcpWriteLock)
                        {
                            _tcpStream.Write(stopCmd);
                        }
                        AppendLog($">> RGA: Cali,{_selectedChamber},Stop");
                        _waitingForCalibrationStopInVenting = true;
                        _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);

                        // 按钮变为等待状态
                        _btnComplete.Text = "等待";
                        _btnComplete.BackColor = Color.Orange;
                        return;
                    }
                    catch (Exception ex)
                    {
                        AppendLog($"TCP发送Stop失败: {ex.Message}");
                    }
                }
                else
                {
                    AppendLog("RGA未连接，无法发送Stop指令");
                }
                return;
            }

            // 开始校准前检查其他操作
            if (_waitingForMeasureResponse || _isCycleTestRunning || _isSingleCycleRunning)
            {
                AppendLog("其他操作正在进行中，请先停止");
                return;
            }

            if (TryParseVacuumThreshold(_txtVacuumThreshold.Text, out double threshold))
            {
                _gateway.VacuumThreshold = threshold;
            }

            // 设置腔体为校准状态并启动真空轮询
            _gateway.StartCalibration(_selectedChamber);
            _gateway.OpenValves(_selectedChamber);
            _gateway.StartVacuumPollingForCalibration(_selectedChamber);

            // 按钮变为校准中
            _btnComplete.Text = "中止";
            _btnComplete.BackColor = Color.Red;

            // 禁用其他操作按钮（查询RGA按钮保持可用）
            _btnV2NGAlarm.Enabled = false;
            _btnCycleTest.Enabled = false;
            _btnCycleSingleTest.Enabled = false;

            AppendLog($"校准开始 - 腔体{_selectedChamber} 目标真空度: < {_gateway.VacuumThreshold:E1} mbar");
        };

        // 查询RGA状态按钮：发送 Device,Status（任何时刻可用）
        _btnMeasureStart.Click += (s, e) =>
        {
            if (_tcpStream == null)
            {
                AppendLog("请先连接RGA");
                return;
            }
            try
            {
                var cmd = System.Text.Encoding.ASCII.GetBytes("Device,Status\r\n");
                lock (_tcpWriteLock)
                {
                    _tcpStream.Write(cmd);
                }
                AppendLog(">> RGA: Device,Status");
                // 标记为手动查询
                _manualStatusQuery = true;
            }
            catch (Exception ex)
            {
                AppendLog($"TCP发送失败: {ex.Message}");
            }
        };

        // 循环测试按钮
        _btnCycleTest.Click += async (s, e) => await ToggleCycleTest();

        // 循环单测按钮
        _btnCycleSingleTest.Click += async (s, e) => await ToggleSingleCycleTest();

        // 手动重置按钮
        _btnManualReset.Click += (s, e) => ManualReset();

        // Gateway事件
        // 注：OnLogMessage 已移除，只打印TCP指令（>> RGA: / << RGA:）
        _gateway.OnHardwareStatusChanged += status => SafeInvoke(() => UpdateHardwareStatus(status));
        _gateway.OnTerminalStatusChanged += status => SafeInvoke(() => UpdateTerminalStatus(status));
        _gateway.OnChamberStateChanged += (id, state) => SafeInvoke(() => UpdateChamberState(id, state));
        _gateway.OnOperationCompleted += (id, result, reason) =>
        {
            SafeInvoke(() =>
            {
                AppendLog($"腔体{id}: 操作完成 - {result}");
                // 测量/校准完成后恢复按钮状态
                if (id == _selectedChamber && (reason == "Stop" || reason == "用户停止" || result.ToString() == "OK"))
                {
                    _btnV2NGAlarm.Text = "测量";
                    _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
                }
            });
        };
        _gateway.OnHardwareConnectedChanged += connected => SafeInvoke(() => UpdateComStatus(connected));
        _gateway.OnVacuumReached += id => SafeInvoke(() => OnVacuumReached(id));
        _gateway.OnCalibrationVacuumReached += id => SafeInvoke(() => OnCalibrationVacuumReached(id));

        // V1阀门手动控制
        _btnHardwareV1.Click += (s, e) =>
        {
            bool currentState = _lblHardwareV1.Text == "开";
            bool newState = !currentState;
            _lblHardwareV1.Text = newState ? "开" : "关";
            _lblHardwareV1.ForeColor = newState ? Color.Lime : Color.Gray;
            _btnHardwareV1.BackColor = newState ? Color.LightGreen : Color.FromArgb(80, 80, 80);
            _gateway.ToggleValve(1, newState);
            _lastValveToggleTime = DateTime.Now;
        };

        // V3阀门手动控制
        _btnHardwareV3.Click += (s, e) =>
        {
            bool currentState = _lblHardwareV3.Text == "开";
            bool newState = !currentState;
            _lblHardwareV3.Text = newState ? "开" : "关";
            _lblHardwareV3.ForeColor = newState ? Color.Lime : Color.Gray;
            _btnHardwareV3.BackColor = newState ? Color.LightGreen : Color.FromArgb(80, 80, 80);
            _gateway.ToggleValve(2, newState);
            _lastValveToggleTime = DateTime.Now;
        };

        // V10阀门手动控制
        _btnHardwareV10.Click += (s, e) =>
        {
            bool currentState = _lblHardwareV10.Text == "开";
            bool newState = !currentState;
            _lblHardwareV10.Text = newState ? "开" : "关";
            _lblHardwareV10.ForeColor = newState ? Color.Lime : Color.Gray;
            _btnHardwareV10.BackColor = newState ? Color.LightGreen : Color.FromArgb(80, 80, 80);
            _gateway.ToggleValve(3, newState);
            _lastValveToggleTime = DateTime.Now;
        };
    }

    /// <summary>
    /// 真空度达到阈值，发送TCP指令 Measure,腔体号,Start
    /// </summary>
    private async void OnVacuumReached(int chamberId)
    {
        // 记录待发送命令
        _pendingChamberId = chamberId;
        _pendingCommand = "Measure";
        AppendLog($"真空已就绪，查询RGA设备状态...");
        SendDeviceStatusOnce();
    }

    /// <summary>
    /// 校准真空度达到阈值，发送TCP指令 Cali,腔体号,Start
    /// </summary>
    private async void OnCalibrationVacuumReached(int chamberId)
    {
        // 防御性检查：确保腔体ID有效
        if (chamberId < 1 || chamberId > 16)
        {
            AppendLog($"警告: 收到无效的腔体ID {chamberId}，使用当前选中腔体 {_selectedChamber}");
            chamberId = _selectedChamber;
        }

        // 记录待发送命令
        _pendingChamberId = chamberId;
        _pendingCommand = "Cali";
        AppendLog($"真空已就绪，查询RGA设备状态...");
        SendDeviceStatusOnce();
    }

    private void ResetMeasureButton()
    {
        _waitingForMeasureResponse = false;
        _waitingForStopResponse = false;
        _waitingForStopInVenting = false;
        _valvesClosedOnTimeout = false;
        _currentOperationType = "";
        _pendingChamberId = 0;
        _pendingCommand = "";
        _btnV2NGAlarm.Text = "测量";
        _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
        _btnV2NGAlarm.Enabled = true;
        // 恢复所有其他按钮
        _btnComplete.Enabled = true;
        _btnMeasureStart.Enabled = true;
        _btnCycleTest.Enabled = true;
        _btnCycleSingleTest.Enabled = true;
        _btnConnectCom.Enabled = true;
        _btnConnect.Enabled = true;
    }

    /// <summary>
    /// 执行校准中止/破空流程：停止校准、关闭阀门、执行破空动作
    /// </summary>
    private async Task ExecuteCalibrationStopProcedure()
    {
        _waitingForCalibrationStopResponse = false;
        _waitingForCalibrationResponse = false;
        _currentOperationType = "";

        try
        {
            // 停止校准
            _gateway.StopMeasure(_selectedChamber);

            // 按钮变回校准状态
            SafeInvoke(() =>
            {
                _btnComplete.Text = "校准";
                _btnComplete.BackColor = Color.FromArgb(100, 100, 180);
                _btnComplete.Enabled = false; // 执行过程中禁用按钮
            });

            // 关闭阀门后，等待0.5s，然后打开V3V10 2s，最后关闭V3V10
            await Task.Delay(500);
            _gateway.OpenVentingValves(_selectedChamber);
            AppendLog($"破空 - 腔体{_selectedChamber} 打开V3V10阀门");
            await Task.Delay(2000);
            _gateway.CloseVentingValves(_selectedChamber);
            AppendLog($"破空完成 - 腔体{_selectedChamber} 关闭V3V10阀门");
        }
        catch (Exception ex)
        {
            AppendLog($"校准中止流程异常: {ex.Message}");
        }
        finally
        {
            SafeInvoke(() => ResetCalibrationButton());
        }
    }

    private void ResetCalibrationButton()
    {
        _waitingForCalibrationResponse = false;
        _waitingForCalibrationStopResponse = false;
        _waitingForCalibrationStatusResult = false;
        _waitingForCalibrationStopInVenting = false;
        _valvesClosedOnTimeout = false;
        _currentOperationType = "";
        _pendingChamberId = 0;
        _pendingCommand = "";
        _btnComplete.Text = "校准";
        _btnComplete.BackColor = Color.FromArgb(100, 100, 180);
        _btnComplete.Enabled = true;
        // 恢复所有其他按钮
        _btnV2NGAlarm.Enabled = true;
        _btnMeasureStart.Enabled = true;
        _btnCycleTest.Enabled = true;
        _btnCycleSingleTest.Enabled = true;
        _btnConnectCom.Enabled = true;
        _btnConnect.Enabled = true;
    }

    /// <summary>
    /// 执行中止/破空流程：停止测量、关闭阀门、执行破空动作
    /// </summary>
    private async Task ExecuteStopProcedure()
    {
        _waitingForStopResponse = false;
        _waitingForStopInVenting = false;
        _waitingForMeasureResponse = false;
        _waitingForCalibrationResponse = false;
        _waitingForCalibrationStopResponse = false;
        _waitingForCalibrationStopInVenting = false;

        try
        {
            // 停止测量
            _gateway.StopMeasure(_selectedChamber);

            // 按钮变回测量状态
            SafeInvoke(() =>
            {
                _btnV2NGAlarm.Text = "测量";
                _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
                _btnV2NGAlarm.Enabled = false; // 执行过程中禁用按钮
            });

            // 关闭V1V3阀门后，等待0.5s，然后打开V3V10 2s，最后关闭V3V10
            await Task.Delay(500);
            _gateway.OpenVentingValves(_selectedChamber);
            AppendLog($"破空 - 腔体{_selectedChamber} 打开V3V10阀门");
            await Task.Delay(2000);
            _gateway.CloseVentingValves(_selectedChamber);
            AppendLog($"破空完成 - 腔体{_selectedChamber} 关闭V3V10阀门");
        }
        catch (Exception ex)
        {
            AppendLog($"中止流程异常: {ex.Message}");
        }
        finally
        {
            SafeInvoke(() => ResetMeasureButton());
        }
    }

    /// <summary>
    /// 检查Stop等待是否超时
    /// </summary>
    private void CheckStopWaitTimeout()
    {
        // 检查测量中止超时 - 5秒内无响应则关闭阀门，继续等待
        if ((_waitingForStopResponse || _waitingForStopInVenting) && DateTime.Now > _stopWaitDeadline)
        {
            if (!_valvesClosedOnTimeout)
            {
                AppendLog("Stop等待超时(5s)，先关闭阀门，继续等待响应...");
                _gateway.CloseAllValves();
                _valvesClosedOnTimeout = true;
            }
            _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);
        }

        // 检查校准中止超时 - 5秒内无响应则关闭阀门，继续等待
        if ((_waitingForCalibrationStopResponse || _waitingForCalibrationStopInVenting) && DateTime.Now > _stopWaitDeadline)
        {
            if (!_valvesClosedOnTimeout)
            {
                AppendLog("校准Stop等待超时(5s)，先关闭阀门，继续等待响应...");
                _gateway.CloseAllValves();
                _valvesClosedOnTimeout = true;
            }
            _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);
        }

        // 检查循环测试中止超时 - 5秒内无响应则关闭阀门，继续等待
        if (_waitingForCycleTestStopResponse && DateTime.Now > _stopWaitDeadline)
        {
            if (!_valvesClosedOnTimeout)
            {
                AppendLog("循环测试Stop等待超时(5s)，先关闭阀门，继续等待响应...");
                _gateway.CloseAllValves();
                _valvesClosedOnTimeout = true;
            }
            _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);
        }

        // 检查循环单测中止超时 - 5秒内无响应则关闭阀门，继续等待
        if (_waitingForSingleCycleTestStopResponse && DateTime.Now > _stopWaitDeadline)
        {
            if (!_valvesClosedOnTimeout)
            {
                AppendLog("循环单测Stop等待超时(5s)，先关闭阀门，继续等待响应...");
                _gateway.CloseAllValves();
                _valvesClosedOnTimeout = true;
            }
            _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);
        }

        // 检查报警状态等待超时
        if (_waitingForAlarmStatusResponse && DateTime.Now > _alarmStatusWaitDeadline)
        {
            AppendLog("报警状态等待超时(10s)，再次问询RGA状态...");
            _alarmStatusWaitDeadline = DateTime.Now.AddMilliseconds(AlarmStatusWaitTimeoutMs);
            try
            {
                var statusCmd = System.Text.Encoding.ASCII.GetBytes("Device,Status\r\n");
                if (_tcpStream != null)
                {
                    lock (_tcpWriteLock)
                    {
                        _tcpStream.Write(statusCmd);
                    }
                    AppendLog(">> RGA: Device,Status");
                }
            }
            catch (Exception ex)
            {
                AppendLog($"Device,Status发送失败: {ex.Message}");
            }
        }

        // 检查OK/FAIL后状态等待超时
        if (!string.IsNullOrEmpty(_pendingPostStatusAction) && DateTime.Now > _statusWaitDeadline)
        {
            AppendLog("OK/FAIL后状态等待超时(10s)，再次问询RGA状态...");
            _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
            SendDeviceStatusQuery();
        }
    }

    /// <summary>
    /// 发送Device,Status问询指令
    /// </summary>
    private void SendDeviceStatusQuery()
    {
        try
        {
            var statusCmd = System.Text.Encoding.ASCII.GetBytes("Device,Status\r\n");
            if (_tcpStream != null)
            {
                lock (_tcpWriteLock)
                {
                    _tcpStream.Write(statusCmd);
                }
                AppendLog(">> RGA: Device,Status");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"Device,Status发送失败: {ex.Message}");
        }
    }

    /// <summary>
    /// 报警触发的破空流程：等待RGA进入Standby后执行破空
    /// </summary>
    private async Task ExecuteAlarmVentingProcedure()
    {
        // 取消之前的放气流程
        _ventingCts?.Cancel();
        _ventingCts = new CancellationTokenSource();
        var token = _ventingCts.Token;

        try
        {
            SafeInvoke(() =>
            {
                // 禁用其他按钮
                _btnV2NGAlarm.Enabled = false;
                _btnComplete.Enabled = false;
                _btnConnectCom.Enabled = false;
                _btnConnect.Enabled = false;
            });

            // 停止测量
            _gateway.StopMeasure(_selectedChamber);
            // 关闭所有阀门
            await Task.Run(() => _gateway.CloseValves(_selectedChamber), token);

            // 打开V3V10阀门破空
            await Task.Run(() => _gateway.OpenV3V10Valves(_selectedChamber), token);
            AppendLog($"破空 - 腔体{_selectedChamber} 打开V3V10阀门");
            await Task.Delay(3000, token);

            // 关闭V3V10阀门
            await Task.Run(() => _gateway.CloseVentingValves(_selectedChamber), token);
            AppendLog($"破空完成 - 腔体{_selectedChamber} 关闭V3V10阀门");
        }
        catch (OperationCanceledException)
        {
            AppendLog("破空流程已取消");
        }
        catch (Exception ex)
        {
            AppendLog($"破空流程异常: {ex.Message}");
        }
        finally
        {
            _isVentingInProgress = false;
            _alarmTriggeredVenting = false;
            _waitingForMeasureResponse = false;
            _waitingForCalibrationResponse = false;
            _pendingChamberId = 0;
            _pendingCommand = "";
            _currentOperationType = "";

            SafeInvoke(() =>
            {
                // 恢复其他按钮
                _btnV2NGAlarm.Text = "测量";
                _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
                _btnV2NGAlarm.Enabled = true;
                _btnComplete.Text = "校准";
                _btnComplete.BackColor = Color.FromArgb(100, 100, 180);
                _btnComplete.Enabled = true;
                _btnConnectCom.Enabled = true;
                _btnConnect.Enabled = true;
                _btnMeasureStart.Enabled = true;
                _btnCycleTest.Enabled = true;
                _btnCycleSingleTest.Enabled = true;
            });

            // 如果是循环测试，需要取消循环
            if (_isCycleTestRunning)
            {
                AppendLog("循环测试已终止！");
                _cycleTestCts?.Cancel();
            }
            else if (_isSingleCycleRunning)
            {
                AppendLog("循环单测已终止！");
                _isSingleCycleRunning = false;
                _singleCycleCts?.Cancel();
                SafeInvoke(() =>
                {
                    _btnCycleSingleTest.Text = "循环单测";
                    _btnCycleSingleTest.BackColor = Color.FromArgb(50, 150, 50);
                    _lblCycleTestStatus.Text = "已停止";
                    _lblCycleTestStatus.ForeColor = Color.Gray;
                    SetCycleTestControlsEnabled(true);
                });
            }
        }
    }

    /// <summary>
    /// 放气流程：打开V3V10阀门3秒后关闭，期间禁用其他按钮
    /// </summary>
    private async Task VentingProcess(string result, string pressure, string failReason)
    {
        // 防重入：如果已经在执行中，直接返回
        if (_isVentingInProgress)
        {
            AppendLog("放气流程已在执行中，跳过重复调用");
            return;
        }

        // 取消之前的放气流程（如果存在）
        _ventingCts?.Cancel();
        _ventingCts = new CancellationTokenSource();
        var token = _ventingCts.Token;

        _isVentingInProgress = true;

        try
        {
            SafeInvoke(() =>
            {
                // 禁用其他按钮
                _btnV2NGAlarm.Enabled = false;
                _btnComplete.Enabled = false;
                _btnConnectCom.Enabled = false;
                _btnConnect.Enabled = false;

                AppendLog("开始放气流程...");
            });

            // 打开V3V10阀门
            await Task.Run(() => _gateway.OpenV3V10Valves(_selectedChamber), token);
            await Task.Delay(3000, token);

            // 关闭所有阀门
            await Task.Run(() => _gateway.CloseValves(_selectedChamber), token);
            await Task.Run(() =>
            {
                AppendLog("放气完成，阀门已关闭");
                var testResult = result.ToUpper() == "OK" ? TestResult.OK : TestResult.Fail;
                _gateway.CompleteOperation(_selectedChamber, testResult);
            }, token);
        }
        catch (OperationCanceledException)
        {
            AppendLog("放气流程已取消");
        }
        catch (InvalidOperationException ex)
        {
            AppendLog($"控件不可用: {ex.Message}");
        }
        catch (Exception ex)
        {
            SafeInvoke(() => AppendLog($"放气流程异常: {ex.Message}"));
        }
        finally
        {
            _isVentingInProgress = false;
            _alarmTriggeredVenting = false; // 重置报警放气标志
            try
            {
                SafeInvoke(() =>
                {
                    // 恢复测量按钮状态
                    _btnV2NGAlarm.Text = "测量";
                    _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
                    ResetMeasureButton();
                    
                    // 检查是否从校准流程进入，并记录
                    bool wasCalibration = _currentOperationType == "Cali";
                    
                    // 恢复校准按钮状态
                    ResetCalibrationButton();
                    
                    // 如果是从校准流程进入的，显示校准完成
                    if (wasCalibration)
                    {
                        AppendLog("校准工作已完成");
                    }
                });
            }
            catch (ObjectDisposedException)
            {
                // 窗体已关闭，忽略
            }
        }
    }

    private Button _btnRefreshCom = null!;

    /// <summary>
    /// 切换循环测试状态：开始/停止循环测试
    /// </summary>
    private async Task ToggleCycleTest()
    {
        if (!_isCycleTestRunning)
        {
            // 开始循环测试
            if (_tcpStream == null)
            {
                AppendLog("请先连接RGA");
                return;
            }

            // 检查其他操作是否正在进行
            if (_waitingForMeasureResponse || _waitingForCalibrationResponse || _isSingleCycleRunning)
            {
                AppendLog("其他操作正在进行中，请先停止");
                return;
            }

            // 更新真空阈值
            if (TryParseVacuumThreshold(_txtVacuumThreshold.Text, out double threshold))
            {
                _gateway.VacuumThreshold = threshold;
            }

            _isCycleTestRunning = true;
            _currentCycleChamber = 1;
            _cycleTestCount = 0; // 重置测试次数
            _cycleTestCts = new CancellationTokenSource();

            // 更新UI状态
            _btnCycleTest.Text = "停止";
            _btnCycleTest.BackColor = Color.Red;
            _lblCycleTestStatus.Text = "腔体1";
            _lblCycleTestStatus.ForeColor = Color.Yellow;

            // 禁用其他操作按钮
            SetCycleTestControlsEnabled(false);
            _btnCycleTest.Enabled = true;

            AppendLog($"循环测试开始，从腔体1开始...");

            // 开始第一个腔体的测试
            await StartChamberTest(_currentCycleChamber, _cycleTestCts.Token);
        }
        else
        {
            // 停止循环测试
            AppendLog("循环测试已停止");
            StopCycleTest();
        }
    }

    /// <summary>
    /// 开始指定腔体的测试
    /// </summary>
    private async Task StartChamberTest(int chamberId, CancellationToken token)
    {
        if (token.IsCancellationRequested || !_isCycleTestRunning)
            return;

        try
        {
            // 更新状态显示
            SafeInvoke(() =>
            {
                _lblCycleTestStatus.Text = $"腔体{chamberId}";
                _cmbChamberSelect.SelectedIndex = chamberId - 1;
            });

            // 打印当前测试次数
            _cycleTestCount++;
            AppendLog($"=== 第 {_cycleTestCount} 次循环测试：开始腔体{chamberId} ===");

            // 触发真空报警（开始测量流程）
            _gateway.TriggerV2NGAlarm(chamberId);

            // 等待测量完成（等待 VentingProcess 被调用）
            // 通过轮询检查腔体状态来等待测量完成
            await WaitForChamberTestComplete(chamberId, token);
        }
        catch (OperationCanceledException)
        {
            AppendLog($"腔体{chamberId}测试已取消");
        }
    }

    /// <summary>
    /// 等待腔体测试完成
    /// </summary>
    private async Task WaitForChamberTestComplete(int chamberId, CancellationToken token)
    {
        while (!token.IsCancellationRequested && _isCycleTestRunning)
        {
            var chamber = _gateway.GetChamber(chamberId);

            // 检查腔体是否空闲（测试已完成或被中断）
            if (chamber.OperationState == ChamberOperationState.Idle)
            {
                // 等待一小段时间确保所有状态都已更新
                await Task.Delay(500, token);

                // 执行放气流程
                await PerformVenting(chamberId, token);

                // 测试完成后，等待10秒再进入下一个腔体
                AppendLog($"腔体{chamberId}测试完成，等待10秒...");
                try
                {
                    await Task.Delay(10000, token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                // 测试完成，准备进入下一个腔体
                await MoveToNextChamber(chamberId, token);
                return;
            }

            await Task.Delay(100, token);
        }
    }

    /// <summary>
    /// 执行放气流程（用于循环测试）
    /// </summary>
    private async Task PerformVenting(int chamberId, CancellationToken token)
    {
        if (token.IsCancellationRequested || !_isCycleTestRunning)
            return;

        // 如果报警已经触发了放气，跳过本次放气
        if (_alarmTriggeredVenting)
        {
            AppendLog($"腔体{chamberId}：放气已由报警处理完成，跳过");
            return;
        }

        try
        {
            AppendLog($"腔体{chamberId}：放气中...");

            // 打开V3V10阀门放气
            _gateway.OpenVentingValves(chamberId);
            await Task.Delay(3000, token); // 等待3秒

            // 关闭阀门
            _gateway.CloseVentingValves(chamberId);
            AppendLog($"腔体{chamberId}：放气完成");
        }
        catch (OperationCanceledException)
        {
            // 忽略取消
        }
    }

    /// <summary>
    /// 进入下一个腔体的测试
    /// </summary>
    private async Task MoveToNextChamber(int currentChamber, CancellationToken token)
    {
        if (token.IsCancellationRequested || !_isCycleTestRunning)
            return;

        // 如果不是最后一个腔体，继续下一个
        if (currentChamber < 16)
        {
            int nextChamber = currentChamber + 1;
            _currentCycleChamber = nextChamber;

            // 短暂等待后开始下一个腔体
            await Task.Delay(1000, token);

            if (!token.IsCancellationRequested && _isCycleTestRunning)
            {
                await StartChamberTest(nextChamber, token);
            }
        }
        else
        {
            // 所有腔体测试完成
            AppendLog("=== 循环测试完成：所有16个腔体测试完毕 ===");
            StopCycleTest();
        }
    }

    /// <summary>
    /// 停止循环测试
    /// </summary>
    private void StopCycleTest()
    {
        _isCycleTestRunning = false;
        _cycleTestCts?.Cancel();
        _cycleTestCts?.Dispose();
        _cycleTestCts = null;

        // 发送Stop命令并等待响应
        AppendLog("正在停止循环测试...");
        _waitingForCycleTestStopResponse = true;
        _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);

        if (_tcpStream != null)
        {
            try
            {
                var stopCmd = System.Text.Encoding.ASCII.GetBytes($"Measure,{_currentCycleChamber},Stop\r\n");
                lock (_tcpWriteLock)
                {
                    _tcpStream.Write(stopCmd);
                }
                AppendLog($">> RGA: Measure,{_currentCycleChamber},Stop");
            }
            catch (Exception ex)
            {
                AppendLog($"TCP发送Stop失败: {ex.Message}");
            }
        }

        _gateway.CloseAllValves();
    }

    /// <summary>
    /// 恢复循环测试UI状态（收到Standby后调用）
    /// </summary>
    private void ResetCycleTestUI()
    {
        SafeInvoke(() =>
        {
            _btnCycleTest.Text = "循环测试";
            _btnCycleTest.BackColor = Color.FromArgb(180, 100, 50);
            _lblCycleTestStatus.Text = "已停止";
            _lblCycleTestStatus.ForeColor = Color.Gray;

            // 恢复其他按钮
            SetCycleTestControlsEnabled(true);

            // 恢复测量按钮
            _btnV2NGAlarm.Text = "测量";
            _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
            _btnV2NGAlarm.Enabled = true;
        });
    }

    /// <summary>
    /// 切换循环单测状态：开始/停止循环单测
    /// </summary>
    private async Task ToggleSingleCycleTest()
    {
        if (!_isSingleCycleRunning)
        {
            // 开始循环单测
            if (_tcpStream == null)
            {
                AppendLog("请先连接RGA");
                return;
            }

            // 检查其他操作是否正在进行
            if (_waitingForMeasureResponse || _waitingForCalibrationResponse || _isCycleTestRunning)
            {
                AppendLog("其他操作正在进行中，请先停止");
                return;
            }

            // 更新真空阈值
            if (TryParseVacuumThreshold(_txtVacuumThreshold.Text, out double threshold))
            {
                _gateway.VacuumThreshold = threshold;
            }

            _isSingleCycleRunning = true;
            _singleCycleCount = 0; // 重置测试次数
            _singleCycleCts = new CancellationTokenSource();

            // 更新UI状态
            _btnCycleSingleTest.Text = "停止";
            _btnCycleSingleTest.BackColor = Color.Red;
            _lblCycleTestStatus.Text = "单测";
            _lblCycleTestStatus.ForeColor = Color.Yellow;

            // 禁用其他操作按钮
            SetCycleTestControlsEnabled(false);
            _btnCycleSingleTest.Enabled = true;

            AppendLog($"循环单测开始，对象: 腔体{_selectedChamber}...");

            // 开始循环单测
            await StartSingleChamberTest(_selectedChamber, _singleCycleCts.Token);
        }
        else
        {
            // 停止循环单测
            AppendLog("循环单测已停止");
            StopSingleCycleTest();
        }
    }

    /// <summary>
    /// 开始单个腔体的循环测试
    /// </summary>
    private async Task StartSingleChamberTest(int chamberId, CancellationToken token)
    {
        if (token.IsCancellationRequested || !_isSingleCycleRunning)
            return;

        try
        {
            // 更新状态显示
            SafeInvoke(() =>
            {
                _lblCycleTestStatus.Text = $"腔体{chamberId}";
                _cmbChamberSelect.SelectedIndex = chamberId - 1;
            });

            // 打印当前测试次数
            _singleCycleCount++;
            AppendLog($"=== 第 {_singleCycleCount} 次循环单测：开始腔体{chamberId} ===");

            // 触发真空报警（开始测量流程）
            _gateway.TriggerV2NGAlarm(chamberId);

            // 等待测量完成
            await WaitForSingleChamberTestComplete(chamberId, token);
        }
        catch (OperationCanceledException)
        {
            AppendLog($"腔体{chamberId}测试已取消");
        }
    }

    /// <summary>
    /// 等待单个腔体测试完成
    /// </summary>
    private async Task WaitForSingleChamberTestComplete(int chamberId, CancellationToken token)
    {
        while (!token.IsCancellationRequested && _isSingleCycleRunning)
        {
            var chamber = _gateway.GetChamber(chamberId);

            // 检查腔体是否空闲（测试已完成或被中断）
            if (chamber.OperationState == ChamberOperationState.Idle)
            {
                // 等待一小段时间确保所有状态都已更新
                await Task.Delay(500, token);

                // 执行放气流程
                await PerformSingleVenting(chamberId, token);

                // 测试完成后，等待5秒再进入下一次
                AppendLog($"腔体{chamberId}测试完成，等待5秒...");
                try
                {
                    await Task.Delay(5000, token);
                }
                catch (OperationCanceledException)
                {
                    // 取消时检查是否应该退出循环
                    if (!_isSingleCycleRunning)
                    {
                        AppendLog($"循环单测已停止，退出等待");
                        return;
                    }
                    throw;
                }

                // 继续下一次测试前再次检查状态
                if (!_isSingleCycleRunning)
                {
                    AppendLog($"循环单测已停止，退出等待");
                    return;
                }
                await StartSingleChamberTest(chamberId, token);
                return;
            }

            await Task.Delay(100, token);
        }
    }

    /// <summary>
    /// 执行放气流程（用于循环单测）
    /// </summary>
    private async Task PerformSingleVenting(int chamberId, CancellationToken token)
    {
        if (token.IsCancellationRequested || !_isSingleCycleRunning)
            return;

        // 如果报警已经触发了放气，跳过本次放气
        if (_alarmTriggeredVenting)
        {
            AppendLog($"腔体{chamberId}：放气已由报警处理完成，跳过");
            return;
        }

        try
        {
            AppendLog($"腔体{chamberId}：放气中...");

            // 打开V3V10阀门放气
            _gateway.OpenVentingValves(chamberId);
            await Task.Delay(3000, token); // 等待3秒

            // 关闭阀门
            _gateway.CloseVentingValves(chamberId);
            AppendLog($"腔体{chamberId}：放气完成");
        }
        catch (OperationCanceledException)
        {
            // 忽略取消
        }
    }

    /// <summary>
    /// 停止循环单测
    /// </summary>
    private void StopSingleCycleTest()
    {
        _isSingleCycleRunning = false;
        _singleCycleCts?.Cancel();
        _singleCycleCts?.Dispose();
        _singleCycleCts = null;

        // 发送Stop命令并等待响应
        AppendLog("正在停止循环单测...");
        _waitingForSingleCycleTestStopResponse = true;
        _stopWaitDeadline = DateTime.Now.AddMilliseconds(StopWaitTimeoutMs);

        if (_tcpStream != null)
        {
            try
            {
                var stopCmd = System.Text.Encoding.ASCII.GetBytes($"Measure,{_selectedChamber},Stop\r\n");
                lock (_tcpWriteLock)
                {
                    _tcpStream.Write(stopCmd);
                }
                AppendLog($">> RGA: Measure,{_selectedChamber},Stop");
            }
            catch (Exception ex)
            {
                AppendLog($"TCP发送Stop失败: {ex.Message}");
            }
        }

        _gateway.CloseAllValves();
    }

    /// <summary>
    /// 恢复循环单测UI状态（收到Standby后调用）
    /// </summary>
    private void ResetSingleCycleTestUI()
    {
        SafeInvoke(() =>
        {
            _btnCycleSingleTest.Text = "循环单测";
            _btnCycleSingleTest.BackColor = Color.FromArgb(50, 150, 50);
            _lblCycleTestStatus.Text = "已停止";
            _lblCycleTestStatus.ForeColor = Color.Gray;

            // 恢复其他按钮
            SetCycleTestControlsEnabled(true);

            // 恢复测量按钮
            _btnV2NGAlarm.Text = "测量";
            _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
            _btnV2NGAlarm.Enabled = true;
        });
    }

    /// <summary>
    /// 手动重置所有操作状态和按钮（用于中止后长时间未收到RGA回告信号的情况）
    /// </summary>
    private void ManualReset()
    {
        AppendLog("执行手动重置...");

        // 取消所有等待状态
        _waitingForMeasureResponse = false;
        _waitingForCalibrationResponse = false;
        _waitingForDeviceStatusResult = false;
        _waitingForCalibrationStatusResult = false;
        _waitingForStopResponse = false;
        _waitingForStopInVenting = false;
        _waitingForCalibrationStopResponse = false;
        _waitingForCalibrationStopInVenting = false;
        _waitingForCycleTestStopResponse = false;
        _waitingForSingleCycleTestStopResponse = false;
        _waitingForAlarmStatusResponse = false;
        _valvesClosedOnTimeout = false;
        _alarmTriggeredVenting = false;
        _isVentingInProgress = false;

        // 取消待执行的动作
        _pendingPostStatusAction = "";

        // 取消循环测试
        if (_isCycleTestRunning)
        {
            AppendLog("取消循环测试...");
            _isCycleTestRunning = false;
            _cycleTestCts?.Cancel();
            _lblCycleTestStatus.Text = "已停止";
            _lblCycleTestStatus.ForeColor = Color.Gray;
        }

        // 取消循环单测
        if (_isSingleCycleRunning)
        {
            AppendLog("取消循环单测...");
            _isSingleCycleRunning = false;
            _singleCycleCts?.Cancel();
            _lblCycleTestStatus.Text = "已停止";
            _lblCycleTestStatus.ForeColor = Color.Gray;
        }

        // 取消腔体操作状态
        _currentOperationType = "";
        _pendingChamberId = 0;
        _pendingCommand = "";

        // 关闭所有阀门
        _gateway.CloseAllValves();

        // 重置腔体状态
        _gateway.CompleteOperation(_selectedChamber, Models.TestResult.Fail, "手动重置");

        // 执行破空流程
        ExecuteManualVenting();

        AppendLog("手动重置完成");
    }

    /// <summary>
    /// 执行手动破空流程（打开V3V10阀门3秒后关闭）
    /// </summary>
    private async void ExecuteManualVenting()
    {
        try
        {
            AppendLog($"手动破空 - 腔体{_selectedChamber}：打开V3V10阀门");
            _gateway.OpenV3V10Valves(_selectedChamber);

            await Task.Delay(3000);

            _gateway.CloseValves(_selectedChamber);
            AppendLog($"手动破空完成 - 腔体{_selectedChamber}：阀门已关闭");
        }
        catch (Exception ex)
        {
            AppendLog($"手动破空异常: {ex.Message}");
        }

        // 重置按钮状态（在破空完成后）
        SafeInvoke(() =>
        {
            // 测量按钮
            _btnV2NGAlarm.Text = "测量";
            _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
            _btnV2NGAlarm.Enabled = true;

            // 校准按钮
            _btnComplete.Text = "校准";
            _btnComplete.BackColor = Color.FromArgb(100, 100, 180);
            _btnComplete.Enabled = true;

            // 查询按钮
            _btnMeasureStart.Enabled = true;

            // 循环测试按钮
            _btnCycleTest.Text = "循环测试";
            _btnCycleTest.BackColor = Color.FromArgb(180, 100, 50);
            _btnCycleTest.Enabled = true;

            // 循环单测按钮
            _btnCycleSingleTest.Text = "循环单测";
            _btnCycleSingleTest.BackColor = Color.FromArgb(50, 150, 50);
            _btnCycleSingleTest.Enabled = true;

            // 状态标签
            _lblCycleTestStatus.Text = "已停止";
            _lblCycleTestStatus.ForeColor = Color.Gray;

            // 恢复其他控件
            SetCycleTestControlsEnabled(true);
            _btnConnectCom.Enabled = true;
            _btnConnect.Enabled = true;
        });
    }

    /// <summary>
    /// 设置循环测试相关控件的启用状态
    /// </summary>
    private void SetCycleTestControlsEnabled(bool enabled)
    {
        _btnV2NGAlarm.Enabled = enabled;
        _btnComplete.Enabled = enabled;
        // 查询RGA按钮始终可用（允许手动查询打断循环测试的自动轮询）
        _btnCycleTest.Enabled = enabled;
        _btnCycleSingleTest.Enabled = enabled;
        _cmbChamberSelect.Enabled = enabled;
        _btnConnectCom.Enabled = enabled;
        _btnConnect.Enabled = enabled;
    }

    private bool TryParseVacuumThreshold(string? text, out double threshold)
    {
        threshold = 2e-1;
        if (string.IsNullOrWhiteSpace(text)) return false;
        return double.TryParse(text.Replace("E", "e"),
            System.Globalization.NumberStyles.Float, null, out threshold);
    }

    /// <summary>
    /// 格式化真空度为科学计数法，指数部分不带前导零（如 6.4E+2 而非 6.4E+002）。
    /// </summary>
    private static string FormatPressure(double p)
    {
        if (double.IsNaN(p) || double.IsInfinity(p) || p <= 0)
            return "0.00E+0";
        return System.Text.RegularExpressions.Regex.Replace(
            p.ToString("e2", System.Globalization.CultureInfo.InvariantCulture),
            @"e([+-])0+(\d+)", "e$1$2");
    }

    private async Task ToggleTcpConnection()
    {
        await ToggleTcpClient();
    }

    private async Task ToggleTcpClient()
    {
        if (!_isClientConnected)
        {
            try
            {
                var ip = _txtServerIp.Text.Trim();
                var port = int.Parse(_txtServerPort.Text.Trim());

                _tcpClient = new TcpClient();
                _clientCts = new CancellationTokenSource();
                await _tcpClient.ConnectAsync(ip, port);
                _tcpStream = _tcpClient.GetStream();
                _isClientConnected = true;

                _btnConnect.Text = "断开";
                _btnConnect.BackColor = Color.FromArgb(200, 80, 80);
                _lblConnectStatus.Text = $"已连接: {ip}:{port}";
                _lblConnectStatus.ForeColor = Color.Lime;
                AppendLog($"TCP客户端已连接到 {ip}:{port}");

                _ = ReadFromRGA(_clientCts.Token);
            }
            catch (Exception ex)
            {
                AppendLog($"连接失败: {ex.Message}");
                _tcpClient?.Close();
                _tcpClient = null;
                _isClientConnected = false;
                _btnConnect.Text = "连接";
                _btnConnect.BackColor = Color.FromArgb(0, 150, 200);
                _lblConnectStatus.Text = "未连接";
                _lblConnectStatus.ForeColor = Color.Red;
            }
        }
        else
        {
            _clientCts?.Cancel();
            _tcpClient?.Close();
            _tcpClient = null;
            _tcpStream = null;
            _isClientConnected = false;

            _btnConnect.Text = "连接";
            _btnConnect.BackColor = Color.FromArgb(0, 150, 200);
            _lblConnectStatus.Text = "未连接";
            _lblConnectStatus.ForeColor = Color.Red;
            AppendLog("TCP客户端已断开");
        }
    }

    private void SendDeviceStatusOnce()
    {
        if (_tcpStream == null || !_isClientConnected) return;
        try
        {
            var cmd = System.Text.Encoding.ASCII.GetBytes("Device,Status\r\n");
            lock (_tcpWriteLock)
            {
                _tcpStream.Write(cmd);
            }
            AppendLog($">> RGA: Device,Status");
        }
        catch (Exception ex)
        {
            AppendLog($"Device,Status 发送失败: {ex.Message}");
        }
    }

    private async Task ReadFromRGA(CancellationToken token)
    {
        var buffer = new byte[1024];
        try
        {
            while (!token.IsCancellationRequested && _tcpStream != null)
            {
                // 检查Stop等待超时
                CheckStopWaitTimeout();

                if (_tcpStream.DataAvailable)
                {
                    var bytesRead = await _tcpStream.ReadAsync(buffer, token);
                    if (bytesRead > 0)
                    {
                        var raw = System.Text.Encoding.ASCII.GetString(buffer, 0, bytesRead);
                        SafeInvoke(() =>
                        {
                            AppendLog($"<< RGA: {raw.Trim()}");
                            ParseDeviceStatus(raw);
                        });
                    }
                }
                await Task.Delay(50, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            SafeInvoke(() => AppendLog($"读取RGA错误: {ex.Message}"));
            SafeInvoke(() =>
            {
                _lblConnectStatus.Text = "未连接";
                _lblConnectStatus.ForeColor = Color.Red;
            });
        }
    }

    private void ParseDeviceStatus(string response)
    {
        try
        {
            var lines = response.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                if (string.IsNullOrEmpty(trimmed)) continue;

                // 检查是否正在等待Stop指令响应
                if (_waitingForStopResponse || _waitingForStopInVenting)
                {
                    if (trimmed.Equals("OK", StringComparison.OrdinalIgnoreCase))
                    {
                        _valvesClosedOnTimeout = false;
                        SafeInvoke(() =>
                        {
                            AppendLog($"<< RGA: OK - Stop指令响应，问询RGA状态...");
                        });
                        _pendingPostStatusAction = "StopMeasure";
                        _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                        SendDeviceStatusQuery();
                        continue;
                    }
                    else if (trimmed.Equals("FAIL", StringComparison.OrdinalIgnoreCase))
                    {
                        _valvesClosedOnTimeout = false;
                        SafeInvoke(() =>
                        {
                            AppendLog($"<< RGA: FAIL - Stop指令失败，关闭阀门并问询状态...");
                        });
                        _gateway.CloseAllValves();
                        _pendingPostStatusAction = "StopMeasureFail";
                        _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                        SendDeviceStatusQuery();
                        continue;
                    }
                }

                // 检查是否正在等待循环测试Stop指令响应
                if (_waitingForCycleTestStopResponse)
                {
                    if (trimmed.Equals("OK", StringComparison.OrdinalIgnoreCase))
                    {
                        _valvesClosedOnTimeout = false;
                        SafeInvoke(() => AppendLog($"<< RGA: OK - 循环测试Stop响应，问询RGA状态..."));
                        _pendingPostStatusAction = "CycleTestStop";
                        _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                        SendDeviceStatusQuery();
                        continue;
                    }
                    else if (trimmed.Equals("FAIL", StringComparison.OrdinalIgnoreCase))
                    {
                        _valvesClosedOnTimeout = false;
                        SafeInvoke(() => AppendLog($"<< RGA: FAIL - 循环测试Stop失败，关闭阀门并问询状态..."));
                        _gateway.CloseAllValves();
                        _pendingPostStatusAction = "CycleTestStopFail";
                        _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                        SendDeviceStatusQuery();
                        continue;
                    }
                }

                // 检查是否正在等待循环单测Stop指令响应
                if (_waitingForSingleCycleTestStopResponse)
                {
                    if (trimmed.Equals("OK", StringComparison.OrdinalIgnoreCase))
                    {
                        _valvesClosedOnTimeout = false;
                        SafeInvoke(() => AppendLog($"<< RGA: OK - 循环单测Stop响应，问询RGA状态..."));
                        _pendingPostStatusAction = "SingleCycleTestStop";
                        _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                        SendDeviceStatusQuery();
                        continue;
                    }
                    else if (trimmed.Equals("FAIL", StringComparison.OrdinalIgnoreCase))
                    {
                        _valvesClosedOnTimeout = false;
                        SafeInvoke(() => AppendLog($"<< RGA: FAIL - 循环单测Stop失败，关闭阀门并问询状态..."));
                        _gateway.CloseAllValves();
                        _pendingPostStatusAction = "SingleCycleTestStopFail";
                        _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                        SendDeviceStatusQuery();
                        continue;
                    }
                }

                // 紧急终止：如果正在测量/校准/循环测试过程中收到 VacuumError 或 V2NG，问询状态后执行破空
                if (_waitingForMeasureResponse || _waitingForCalibrationResponse || _isCycleTestRunning || _isSingleCycleRunning)
                {
                    if (trimmed.Equals("VacuumError", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("V2NG", StringComparison.OrdinalIgnoreCase))
                    {
                        // 取消等待状态
                        _waitingForMeasureResponse = false;
                        _waitingForCalibrationResponse = false;
                        _alarmTriggeredVenting = true;

                        SafeInvoke(() =>
                        {
                            AppendLog($"<< RGA: {trimmed} - 正在终止当前操作，询问RGA状态...");
                            ResetMeasureButton();
                            ResetCalibrationButton();
                        });

                        // 问询RGA设备状态，等待Standby后再执行破空
                        _waitingForAlarmStatusResponse = true;
                        _alarmStatusWaitDeadline = DateTime.Now.AddMilliseconds(AlarmStatusWaitTimeoutMs);
                        try
                        {
                            var statusCmd = System.Text.Encoding.ASCII.GetBytes("Device,Status\r\n");
                            if (_tcpStream != null)
                            {
                                lock (_tcpWriteLock)
                                {
                                    _tcpStream.Write(statusCmd);
                                }
                                AppendLog(">> RGA: Device,Status");
                            }
                        }
                        catch (Exception ex)
                        {
                            AppendLog($"Device,Status发送失败: {ex.Message}");
                            _waitingForAlarmStatusResponse = false;
                            _gateway.CloseAllValves();
                        }
                        continue;
                    }
                }

                // 检查是否是测量指令响应
                if (_waitingForMeasureResponse)
                {
                    if (trimmed.Equals("OK", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() => AppendLog($"<< RGA: OK - 等待MeasEnd..."));
                        continue;
                    }
                    else if (trimmed.Equals("FAIL", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() => AppendLog($"<< RGA: FAIL - 对方忙碌，关闭阀门并问询状态..."));
                        _gateway.CloseAllValves();
                        _pendingPostStatusAction = "MeasureFail";
                        _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                        SendDeviceStatusQuery();
                        continue;
                    }
                    else if (trimmed.StartsWith("MeasEnd", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() => AppendLog($"<< RGA: {trimmed}"));
                        _waitingForMeasureResponse = false;
                        _waitingForDeviceStatusResult = true;
                        SendDeviceStatusOnce();
                        continue;
                    }
                }

                // 检查是否是校准指令响应
                if (_waitingForCalibrationResponse || _waitingForCalibrationStopResponse || _waitingForCalibrationStopInVenting)
                {
                    if (trimmed.Equals("OK", StringComparison.OrdinalIgnoreCase))
                    {
                        _valvesClosedOnTimeout = false;
                        SafeInvoke(() => AppendLog($"<< RGA: OK - 问询RGA状态..."));
                        if (_waitingForCalibrationStopResponse)
                        {
                            _pendingPostStatusAction = "StopCali";
                            _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                            SendDeviceStatusQuery();
                        }
                        else if (_waitingForCalibrationStopInVenting)
                        {
                            _pendingPostStatusAction = "StopCali";
                            _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                            SendDeviceStatusQuery();
                        }
                        else
                        {
                            SafeInvoke(() => AppendLog($"继续等待 CaliEnd..."));
                        }
                        continue;
                    }
                    else if (trimmed.Equals("FAIL", StringComparison.OrdinalIgnoreCase))
                    {
                        _valvesClosedOnTimeout = false;
                        SafeInvoke(() => AppendLog($"<< RGA: FAIL - 校准中止，关闭阀门并问询状态..."));
                        _gateway.CloseAllValves();
                        _pendingPostStatusAction = "StopCaliFail";
                        _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                        SendDeviceStatusQuery();
                        continue;
                    }
                    else if (trimmed.StartsWith("CaliEnd", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() => AppendLog($"<< RGA: {trimmed}"));
                        _waitingForCalibrationResponse = false;
                        _waitingForCalibrationStatusResult = true;
                        _valvesClosedOnTimeout = false;
                        // 校准结束，关闭阀门
                        _gateway.StopMeasure(_selectedChamber);
                        _gateway.CloseAllValves();
                        SendDeviceStatusOnce();
                        continue;
                    }
                }

                // 解析常规状态数据
                var dataParts = trimmed.Split(',');
                // 格式: Status,P3真空度,结果,真空度,失败原因,结束时间
                if (dataParts.Length >= 6)
                {
                    var status = dataParts[0].Trim();
                    var p3Vacuum = dataParts[1].Trim();
                    var result = dataParts[2].Trim();
                    var pressure = dataParts[3].Trim();
                    var failReason = dataParts[4].Trim();
                    var endTime = dataParts[5].Trim();

                    // 报警后等待Standby状态
                    if (_waitingForAlarmStatusResponse && status.Equals("Standby", StringComparison.OrdinalIgnoreCase))
                    {
                        _waitingForAlarmStatusResponse = false;
                        _gateway.CloseAllValves();
                        AppendLog($"RGA已进入Standby，执行破空...");
                        _ = ExecuteAlarmVentingProcedure();
                        continue;
                    }

                    // OK/FAIL后等待状态响应
                    if (!string.IsNullOrEmpty(_pendingPostStatusAction))
                    {
                        var action = _pendingPostStatusAction;
                        _pendingPostStatusAction = "";

                        switch (action)
                        {
                            case "StopMeasure":
                            case "StopCali":
                                // OK后也等RGA进入Standby再执行破空
                                if (!status.Equals("Standby", StringComparison.OrdinalIgnoreCase))
                                {
                                    _pendingPostStatusAction = action;
                                    _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                                    AppendLog($"RGA状态: {status}，等待Standby...");
                                    continue;
                                }
                                _waitingForStopResponse = false;
                                _waitingForStopInVenting = false;
                                _waitingForCalibrationStopResponse = false;
                                _waitingForCalibrationStopInVenting = false;
                                _gateway.CloseAllValves();
                                _ = ExecuteStopProcedure();
                                break;
                            case "StopMeasureFail":
                            case "StopCaliFail":
                            case "MeasureFail":
                                // FAIL后也等RGA进入Standby再执行破空
                                if (!status.Equals("Standby", StringComparison.OrdinalIgnoreCase))
                                {
                                    // 还没到Standby，继续等待
                                    _pendingPostStatusAction = action;
                                    _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                                    AppendLog($"RGA状态: {status}，等待Standby...");
                                    continue;
                                }
                                // RGA已进入Standby，执行破空
                                _waitingForStopResponse = false;
                                _waitingForStopInVenting = false;
                                _waitingForCalibrationStopResponse = false;
                                _waitingForCalibrationStopInVenting = false;
                                _gateway.StopMeasure(_selectedChamber);
                                _gateway.CloseAllValves();
                                SafeInvoke(() =>
                                {
                                    _btnV2NGAlarm.Text = "测量";
                                    _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
                                    _btnComplete.Text = "校准";
                                    _btnComplete.BackColor = Color.FromArgb(100, 100, 180);
                                });
                                if (action == "MeasureFail")
                                {
                                    _ = VentingProcess("FAIL", "0", "对方忙碌");
                                }
                                else
                                {
                                    _ = ExecuteStopProcedure();
                                }
                                break;
                            case "CycleTestStop":
                            case "CycleTestStopFail":
                                if (!status.Equals("Standby", StringComparison.OrdinalIgnoreCase))
                                {
                                    _pendingPostStatusAction = action;
                                    _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                                    AppendLog($"RGA状态: {status}，等待Standby...");
                                    continue;
                                }
                                _waitingForCycleTestStopResponse = false;
                                _gateway.CloseAllValves();
                                _ = VentingProcess("FAIL", "0", "循环测试终止");
                                ResetCycleTestUI();
                                break;
                            case "SingleCycleTestStop":
                            case "SingleCycleTestStopFail":
                                if (!status.Equals("Standby", StringComparison.OrdinalIgnoreCase))
                                {
                                    _pendingPostStatusAction = action;
                                    _statusWaitDeadline = DateTime.Now.AddMilliseconds(StatusWaitTimeoutMs);
                                    AppendLog($"RGA状态: {status}，等待Standby...");
                                    continue;
                                }
                                _waitingForSingleCycleTestStopResponse = false;
                                _gateway.CloseAllValves();
                                _ = VentingProcess("FAIL", "0", "循环单测终止");
                                ResetSingleCycleTestUI();
                                break;
                        }
                        continue;
                    }

                    // 更新UI标签（需要线程安全）
                    SafeInvoke(() =>
                    {
                        _lblDeviceStatus.Text = status;
                        _lblP3Vacuum.Text = p3Vacuum + " mbar";
                        _lblTestResult.Text = result;
                        _lblTestPressure.Text = pressure + " mbar";
                        _lblFailReason.Text = failReason;
                        _lblEndTime.Text = endTime;

                        // 状态颜色（不区分大小写）
                        _lblDeviceStatus.ForeColor = status.Equals("Error", StringComparison.OrdinalIgnoreCase) ? Color.Red :
                            (status.Equals("Measure", StringComparison.OrdinalIgnoreCase) || status.Equals("Calibration", StringComparison.OrdinalIgnoreCase) ? Color.Yellow : Color.Lime);
                        _lblTestResult.ForeColor = result.Equals("OK", StringComparison.OrdinalIgnoreCase) ? Color.Lime :
                            (result.Equals("NG", StringComparison.OrdinalIgnoreCase) || result.Equals("Fail", StringComparison.OrdinalIgnoreCase) ? Color.Red : Color.White);
                    });

                    // 手动查询RGA时，清除标志并只显示状态，不触发后续动作
                    if (_manualStatusQuery)
                    {
                        _manualStatusQuery = false;
                        AppendLog($"<< RGA: 手动查询状态 - {status}");
                        continue;
                    }

                    // 如果有待发送的 Measure/Cali 命令，且设备已进入 Standby，立即补发（不区分大小写）
                    if (status.Equals("Standby", StringComparison.OrdinalIgnoreCase) && _pendingCommand.Length > 0 && _pendingChamberId > 0)
                    {
                        var pendingCmd = _pendingCommand;
                        var pendingChamber = _pendingChamberId;
                        _pendingCommand = "";
                        _pendingChamberId = 0;
                        SafeInvoke(() => AppendLog($"设备已进入 Standby，关闭V1和V3阀门..."));
                        _gateway.CloseValves(pendingChamber); // 关闭所有阀门
                        SafeInvoke(() => AppendLog($"发送 {pendingCmd},{pendingChamber},Start"));
                        try
                        {
                            var cmdBytes = System.Text.Encoding.ASCII.GetBytes($"{pendingCmd},{pendingChamber},Start\r\n");
                            lock (_tcpWriteLock)
                            {
                                _tcpStream.Write(cmdBytes);
                            }
                            SafeInvoke(() =>
                            {
                                AppendLog($">> RGA: {pendingCmd},{pendingChamber},Start");
                                if (pendingCmd == "Measure")
                                {
                                    _currentOperationType = "Measure";
                                    _waitingForMeasureResponse = true;
                                    _btnV2NGAlarm.Text = "中止";
                                    _btnV2NGAlarm.BackColor = Color.Red;
                                    _btnV2NGAlarm.Enabled = true;
                                }
                                else if (pendingCmd == "Cali")
                                {
                                    _currentOperationType = "Cali";
                                    _waitingForCalibrationResponse = true;
                                    _btnComplete.Text = "校准中";
                                    _btnComplete.BackColor = Color.Orange;
                                    _btnComplete.Enabled = false;
                                }
                            });
                        }
                        catch (Exception ex)
                        {
                            SafeInvoke(() => AppendLog($"TCP发送失败: {ex.Message}"));
                        }
                    }

                    // MeasEnd后等待Device,Status结果
                    if (_waitingForDeviceStatusResult && dataParts.Length >= 6)
                    {
                        _waitingForDeviceStatusResult = false;
                        var finalResult = dataParts[2].Trim();
                        var finalPressure = dataParts[3].Trim();
                        var finalFailReason = dataParts[4].Trim();
                        SafeInvoke(() => AppendLog($"测量结果: {finalResult}, 真空度: {finalPressure}, 原因: {finalFailReason}"));

                        // 循环测试时：调用 CompleteOperation 让腔体变为 Idle，由 PerformVenting 处理放气
                        if (_isCycleTestRunning)
                        {
                            var testResult = finalResult.Equals("OK", StringComparison.OrdinalIgnoreCase) ? TestResult.OK : TestResult.Fail;
                            _gateway.CompleteOperation(_pendingChamberId > 0 ? _pendingChamberId : _selectedChamber, testResult, finalFailReason);
                        }
                        else if (_isSingleCycleRunning)
                        {
                            var testResult = finalResult.Equals("OK", StringComparison.OrdinalIgnoreCase) ? TestResult.OK : TestResult.Fail;
                            _gateway.CompleteOperation(_pendingChamberId > 0 ? _pendingChamberId : _selectedChamber, testResult, finalFailReason);
                        }
                        else
                        {
                            _ = VentingProcess(finalResult, finalPressure, finalFailReason);
                        }
                        continue;
                    }

                    // CaliEnd后等待Device,Status结果
                    if (_waitingForCalibrationStatusResult && dataParts.Length >= 6)
                    {
                        _waitingForCalibrationStatusResult = false;
                        var finalResult = dataParts[2].Trim();
                        var finalPressure = dataParts[3].Trim();
                        var finalFailReason = dataParts[4].Trim();
                        SafeInvoke(() => AppendLog($"校准结果: {finalResult}, 真空度: {finalPressure}, 原因: {finalFailReason}"));

                        // 循环测试时：调用 CompleteOperation 让腔体变为 Idle
                        if (_isCycleTestRunning)
                        {
                            var testResult = finalResult.Equals("OK", StringComparison.OrdinalIgnoreCase) ? TestResult.OK : TestResult.Fail;
                            _gateway.CompleteOperation(_pendingChamberId > 0 ? _pendingChamberId : _selectedChamber, testResult, finalFailReason);
                        }
                        else if (_isSingleCycleRunning)
                        {
                            var testResult = finalResult.Equals("OK", StringComparison.OrdinalIgnoreCase) ? TestResult.OK : TestResult.Fail;
                            _gateway.CompleteOperation(_pendingChamberId > 0 ? _pendingChamberId : _selectedChamber, testResult, finalFailReason);
                        }
                        else
                        {
                            _ = VentingProcess(finalResult, finalPressure, finalFailReason);
                        }
                        continue;
                    }

                    string logInfo = $"设备状态: {status} | P3真空: {p3Vacuum} mbar | 结果: {result} | 真空度: {pressure} mbar | 失败原因: {failReason} | 时间: {endTime}";
                    AppendLog(logInfo);
                }
            }
        }
        catch (Exception ex)
        {
            AppendLog($"解析错误: {ex.Message}");
        }
    }

    private void ToggleCom()
    {
        if (_gateway.IsHardwareConnected)
        {
            _gateway.Hardware.Disconnect();
            _btnConnectCom.Text = "连接";
            _btnConnectCom.BackColor = Color.FromArgb(80, 160, 80);
        }
        else
        {
            var portName = _cmbComPort.Text;
            if (string.IsNullOrEmpty(portName))
            {
                AppendLog("请选择串口");
                return;
            }

            var baudRate = int.Parse(_cmbBaudRate.Text);
            if (_gateway.Hardware.Connect(portName, baudRate))
            {
                _btnConnectCom.Text = "断开";
                _btnConnectCom.BackColor = Color.FromArgb(200, 80, 80);
            }
        }
    }

    private void UpdateComStatus(bool connected)
    {
        if (connected)
        {
            _lblComStatus.Text = "已连接";
            _lblComStatus.ForeColor = Color.Lime;
            _btnConnectCom.Text = "断开";
            _btnConnectCom.BackColor = Color.FromArgb(200, 80, 80);
            // 启用阀门手动控制按钮
            SetValveButtonsEnabled(true);
            // 启动全局监控轮询（每秒发送轮询指令并输出P1状态）
            _gateway.StartMonitorPoll();
        }
        else
        {
            _lblComStatus.Text = "未连接";
            _lblComStatus.ForeColor = Color.Gray;
            _btnConnectCom.Text = "连接";
            _btnConnectCom.BackColor = Color.FromArgb(80, 160, 80);
            // 禁用阀门手动控制按钮
            SetValveButtonsEnabled(false);
            // 停止全局监控轮询
            _gateway.StopMonitorPoll();
        }
    }

    private void SetValveButtonsEnabled(bool enabled)
    {
        _btnHardwareV1.Enabled = enabled;
        _btnHardwareV3.Enabled = enabled;
        _btnHardwareV10.Enabled = enabled;
        _btnV2NGAlarm.Enabled = enabled;
        _btnComplete.Enabled = enabled;
    }

    private void UpdateComPorts()
    {
        var availablePorts = _gateway.Hardware.GetAvailablePorts()
            .Where(p => p.StartsWith("COM") && int.TryParse(p.Substring(3), out var num) && num >= 1 && num <= 20)
            .ToHashSet();

        var currentSelection = _cmbComPort.Text;
        if (availablePorts.Contains(currentSelection))
        {
            AppendLog($"检测到控制板串口: {currentSelection}");
        }
        else
        {
            AppendLog("未检测到控制板串口，请手动选择");
        }
    }

    private void UpdateHardwareStatus(HardwareStatus status)
    {
        // P1 状态（不打印日志）
        double p1Volt = status.P1Voltage;
        double p1Pressure = p1Volt > 0 ? Math.Pow(10.0, (p1Volt - 6.143) / 1.286) : 0;

        bool inValveProtect = (DateTime.Now - _lastValveToggleTime).TotalMilliseconds < ValveToggleProtectMs;

        // V1电磁阀 - data[2] bit0 (0x01)
        bool v1On = (status.Relay1_8 & 0x01) != 0;
        if (!inValveProtect)
        {
            _lblHardwareV1.Text = v1On ? "开" : "关";
            _lblHardwareV1.ForeColor = v1On ? Color.Lime : Color.Gray;
            _btnHardwareV1.BackColor = v1On ? Color.LightGreen : Color.FromArgb(80, 80, 80);
        }

        // V3电磁阀 - data[2] bit2 (0x04)
        bool v3On = (status.Relay1_8 & 0x04) != 0;
        if (!inValveProtect)
        {
            _lblHardwareV3.Text = v3On ? "开" : "关";
            _lblHardwareV3.ForeColor = v3On ? Color.Lime : Color.Gray;
            _btnHardwareV3.BackColor = v3On ? Color.LightGreen : Color.FromArgb(80, 80, 80);
        }

        // V10电磁阀 - data[1] bit1 (0x02)
        bool v10On = (status.Relay9_14 & 0x02) != 0;
        if (!inValveProtect)
        {
            _lblHardwareV10.Text = v10On ? "开" : "关";
            _lblHardwareV10.ForeColor = v10On ? Color.Lime : Color.Gray;
            _btnHardwareV10.BackColor = v10On ? Color.LightGreen : Color.FromArgb(80, 80, 80);
        }

        // 腔体面板真空度显示（根据选择的腔体显示真空值）
        double chamberVacuum = _gateway.GetCurrentVacuumValue(_selectedVacuumIndex);
        if (chamberVacuum > 0 && _lblChamberVacuumValues != null)
        {
            int selectedIdx = _selectedChamber - 1;
            for (int i = 0; i < 16; i++)
            {
                _lblChamberVacuumValues[i].Text = (i == selectedIdx) ? FormatPressure(chamberVacuum) : "--";
            }
        }
    }

    private void UpdateTerminalStatus(DeviceTerminalStatus status)
    {
        // 设备终端状态已整合到 ParseDeviceStatus 中统一处理
    }

    private void UpdateChamberState(int chamberId, string state)
    {
        if (chamberId >= 1 && chamberId <= 16)
        {
            var lbl = _lblChamberStates[chamberId - 1];
            // 只更新颜色，不更新文字（真空读数由UpdateHardwareStatus更新）
            if (state == "VacuumError" || state == "V2NG")
            {
                lbl.ForeColor = Color.Red;

                // 真空报警或防呆报警，取消等待状态
                AppendLog($"腔体{chamberId}: {state} - 正在取消当前工作！");
                _waitingForMeasureResponse = false;
                _waitingForCalibrationResponse = false;
                _waitingForStopResponse = false;
                _waitingForStopInVenting = false;
                _waitingForCalibrationStopResponse = false;
                _gateway.CloseAllValves();

                // 如果是循环测试，取消循环
                if (_isCycleTestRunning)
                {
                    AppendLog("循环测试已终止！");
                    _cycleTestCts?.Cancel();
                }
                else if (_isSingleCycleRunning)
                {
                    AppendLog("循环单测已终止！");
                    _isSingleCycleRunning = false; // 必须设置标志
                    _singleCycleCts?.Cancel();
                    // 重置循环单测按钮
                    _btnCycleSingleTest.Text = "循环单测";
                    _btnCycleSingleTest.BackColor = Color.FromArgb(50, 150, 50);
                    _lblCycleTestStatus.Text = "已停止";
                    _lblCycleTestStatus.ForeColor = Color.Gray;
                    // 恢复其他按钮
                    SetCycleTestControlsEnabled(true);
                }
            }
            else if (state == "Measuring" || state == "Calibrating")
                lbl.ForeColor = Color.Yellow;
            else if (state == "OK" || state == "Stopped")
                lbl.ForeColor = Color.Lime;
            else
                lbl.ForeColor = Color.Lime;
        }
    }

    private void AppendLog(string message)
    {
        if (!IsHandleCreated) return;
        // 使用 SafeInvoke 确保线程安全
        SafeInvoke(() => _txtLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}\r\n"));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 取消循环测试
        if (_isCycleTestRunning)
        {
            _cycleTestCts?.Cancel();
        }
        // 取消循环单测
        if (_isSingleCycleRunning)
        {
            _singleCycleCts?.Cancel();
        }
        // 取消所有异步操作
        _ventingCts?.Cancel();
        _clientCts?.Cancel();
        _tcpClient?.Close();
        _gateway.Dispose();
        base.OnFormClosing(e);
    }
}
