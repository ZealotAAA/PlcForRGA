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
    private Button _btnVacuumAlarm = null!;
    private Button _btnV2NGAlarm = null!;
    private Button _btnComplete = null!;
    private Button _btnMeasureStart = null!;

    // 控件 - 状态显示
    private TextBox _txtLog = null!;

    // 指标 - 上行状态
    private Label _lblDeviceStatus = null!;
    private Label _lblP3Vacuum = null!;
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
    private bool _waitingForCalibrationStopResponse = false; // 等待校准Stop指令响应

    public MainForm()
    {
        InitializeComponent();
        InitializeEvents();
        UpdateComPorts();
        this.Load += (s, e) =>
        {
            _gateway.SetSynchronizationContext(SynchronizationContext.Current);
            AutoConnectCom();
        };
    }

    private async Task AutoConnectCom()
    {
        await Task.Delay(500); // 等待UI完全加载
        try
        {
            const string portName = "COM3";
            const int baudRate = 115200;
            _gateway.Hardware.Connect(portName, baudRate);
            AppendLog($"自动连接 {portName} @ {baudRate}bps");
        }
        catch (Exception ex)
        {
            AppendLog($"自动连接COM失败: {ex.Message}");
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
        _cmbComPort.Items.AddRange(new[] { "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7" });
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
        var chamberLabel = new Label { Text = "腔体", Top = 100, Left = 15, Width = 50 };
        _cmbChamberSelect = new ComboBox
        {
            Top = 97,
            Left = 65,
            Width = 100,
            DropDownStyle = ComboBoxStyle.DropDownList,
            Font = new Font("Microsoft YaHei UI", 10F)
        };
        for (int i = 1; i <= 16; i++) _cmbChamberSelect.Items.Add($"腔体 {i}");
        _cmbChamberSelect.SelectedIndex = 0;

        _btnVacuumAlarm = new Button
        {
            Text = "抽真空",
            Top = 95,
            Left = 190,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(200, 50, 50),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        _btnV2NGAlarm = new Button
        {
            Text = "测量",
            Top = 95,
            Left = 310,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(0, 150, 200),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        _btnComplete = new Button
        {
            Text = "校准",
            Top = 95,
            Left = 430,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(100, 100, 180),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        _btnMeasureStart = new Button
        {
            Text = "测量开始",
            Top = 95,
            Left = 540,
            Width = 100,
            Height = 32,
            BackColor = Color.FromArgb(0, 150, 200),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };

        // 真空阈值
        var vacuumLabel = new Label { Text = "真空阈值", Top = 140, Left = 15, Width = 85 };
        _txtVacuumThreshold = new TextBox
        {
            Text = "2E-1",
            Top = 137,
            Left = 105,
            Width = 120,
            Font = new Font("Microsoft YaHei UI", 10F)
        };
        var vacuumUnit = new Label { Text = "mbar", Top = 140, Left = 230, Width = 70 };
        panel.Controls.AddRange(new Control[] {
            title, comLabel, _cmbComPort, baudLabel, _cmbBaudRate,
            _btnConnectCom, _lblComStatus,
            chamberLabel, _cmbChamberSelect, _btnVacuumAlarm, _btnV2NGAlarm, _btnComplete, _btnMeasureStart,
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

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));  // 标题行
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));  // 间距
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
        var lblP3Title = new Label { Text = "P3真空值", Font = new Font("Microsoft YaHei UI", 10F), ForeColor = Color.FromArgb(150, 150, 150), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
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

        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 8));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));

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

        var title = new Label
        {
            Text = "腔体状态",
            Dock = DockStyle.Top,
            Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold),
            ForeColor = Color.FromArgb(180, 180, 0),
            Padding = new Padding(0, 5, 0, 15)
        };

        _pnlChambers = new Panel { Dock = DockStyle.Fill, AutoScroll = true };

        InitializeChamberPanels();

        panel.Controls.Add(_pnlChambers);
        panel.Controls.Add(title);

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

        // 抽真空按钮 - 打开V1V3阀门
        _btnVacuumAlarm.Click += (s, e) =>
        {
            // 更新真空阈值
            if (TryParseVacuumThreshold(_txtVacuumThreshold.Text, out double threshold))
            {
                _gateway.VacuumThreshold = threshold;
            }

            // V1=0x01(第1路), V3=0x04(第3路), 同时打开
            _gateway.OpenValves(_selectedChamber);
            AppendLog($"抽真空 - 腔体{_selectedChamber} 打开V1V3阀门 (阈值: {_gateway.VacuumThreshold:E1} mbar)");
        };

        _btnV2NGAlarm.Click += async (s, e) =>
        {
            // 如果正在等待Stop响应，点击则取消等待并执行中止流程
            if (_waitingForStopResponse)
            {
                AppendLog("取消等待Stop响应，执行中止流程...");
                _waitingForStopResponse = false;
                await ExecuteStopProcedure();
                return;
            }

            // 如果正在测量（等待响应）且未等待Stop响应，点击则发送Stop指令
            if (_waitingForMeasureResponse)
            {
                // 发送 Measure,腔体号,Stop 指令
                try
                {
                    var stopCmd = System.Text.Encoding.ASCII.GetBytes($"Measure,{_selectedChamber},Stop\r\n");
                    if (_tcpStream != null)
                    {
                        lock (_tcpWriteLock)
                        {
                            _tcpStream.Write(stopCmd);
                        }
                        AppendLog($">> RGA: Measure,{_selectedChamber},Stop");
                        _waitingForStopResponse = true; // 标记等待Stop响应
                    }
                }
                catch (Exception ex)
                {
                    AppendLog($"TCP发送Stop失败: {ex.Message}");
                    // 发送失败时直接执行中止流程
                    await ExecuteStopProcedure();
                }
                return;
            }

            // 如果腔体正在操作中（等待真空达到阈值阶段），点击则停止
            var chamber = _gateway.GetChamber(_selectedChamber);
            if (chamber.OperationState == ChamberOperationState.Measuring ||
                chamber.OperationState == ChamberOperationState.Calibrating)
            {
                // 停止测量
                _gateway.StopMeasure(_selectedChamber);

                // 通知 RGA 停止测量
                _waitingForMeasureResponse = false;
                _waitingForCalibrationResponse = false;
                try
                {
                    var stopCmd = System.Text.Encoding.ASCII.GetBytes($"Measure,{_selectedChamber},Stop\r\n");
                    if (_tcpStream != null)
                    {
                        lock (_tcpWriteLock)
                        {
                            _tcpStream.Write(stopCmd);
                        }
                        AppendLog($">> RGA: Measure,{_selectedChamber},Stop");
                    }
                }
                catch (Exception ex)
                {
                    AppendLog($"TCP发送Stop失败: {ex.Message}");
                }

                // 按钮变回测量状态
                _btnV2NGAlarm.Text = "测量";
                _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);

                // 关闭V1V3阀门后，等待0.5s，然后打开V3V10 2s，最后关闭V3V10
                await Task.Delay(500);
                _gateway.OpenVentingValves(_selectedChamber);
                AppendLog($"放气 - 腔体{_selectedChamber} 打开V3V10阀门");
                await Task.Delay(2000);
                _gateway.CloseVentingValves(_selectedChamber);
                AppendLog($"放气完成 - 腔体{_selectedChamber} 关闭V3V10阀门");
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

            AppendLog($"测量开始 - 腔体{_selectedChamber} 目标真空度: < {_gateway.VacuumThreshold:E1} mbar");
        };

        _btnComplete.Click += async (s, e) =>
        {
            var chamber = _gateway.GetChamber(_selectedChamber);

            // 如果正在等待校准中止响应，点击则取消等待并执行中止流程
            if (_waitingForCalibrationStopResponse)
            {
                AppendLog("取消等待校准中止响应，执行中止流程...");
                _waitingForCalibrationStopResponse = false;
                await ExecuteCalibrationStopProcedure();
                return;
            }

            // 如果正在校准（等待CaliEnd响应），点击则发送Stop指令
            if (_waitingForCalibrationResponse)
            {
                try
                {
                    var stopCmd = System.Text.Encoding.ASCII.GetBytes($"Cali,{_selectedChamber},Stop\r\n");
                    if (_tcpStream != null)
                    {
                        lock (_tcpWriteLock)
                        {
                            _tcpStream.Write(stopCmd);
                        }
                        AppendLog($">> RGA: Cali,{_selectedChamber},Stop");
                        _waitingForCalibrationStopResponse = true;
                        _btnComplete.Text = "等待";
                        _btnComplete.BackColor = Color.Orange;
                    }
                }
                catch (Exception ex)
                {
                    AppendLog($"TCP发送Stop失败: {ex.Message}");
                    await ExecuteCalibrationStopProcedure();
                }
                return;
            }

            // 如果腔体正在校准抽真空阶段，点击则停止
            if (chamber.OperationState == ChamberOperationState.Calibrating)
            {
                // 停止校准
                _gateway.StopMeasure(_selectedChamber);

                // 按钮恢复
                _btnComplete.Text = "校准";
                _btnComplete.BackColor = Color.FromArgb(100, 100, 180);

                // 关闭阀门
                _gateway.CloseAllValves();
                AppendLog($"校准已停止");
                return;
            }

            // 开始校准
            if (TryParseVacuumThreshold(_txtVacuumThreshold.Text, out double threshold))
            {
                _gateway.VacuumThreshold = threshold;
            }

            // 打开阀门并启动真空轮询
            _gateway.OpenValves(_selectedChamber);
            _gateway.StartVacuumPollingForCalibration(_selectedChamber);

            // 按钮变为校准中
            _btnComplete.Text = "中止";
            _btnComplete.BackColor = Color.Red;

            AppendLog($"校准开始 - 腔体{_selectedChamber} 目标真空度: < {_gateway.VacuumThreshold:E1} mbar");
        };

        // 测量开始按钮：直接发送 Measure,1,Start
        _btnMeasureStart.Click += (s, e) =>
        {
            if (_tcpStream == null)
            {
                AppendLog("请先连接RGA");
                return;
            }
            try
            {
                var cmd = System.Text.Encoding.ASCII.GetBytes($"Measure,1,Start\r\n");
                lock (_tcpWriteLock)
                {
                    _tcpStream.Write(cmd);
                }
                AppendLog($">> RGA: Measure,1,Start");
            }
            catch (Exception ex)
            {
                AppendLog($"TCP发送失败: {ex.Message}");
            }
        };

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
        // 检查设备状态是否处于 Standby
        if (!_lblDeviceStatus.Text.Equals("Standby", StringComparison.OrdinalIgnoreCase))
        {
            // 记录待发送命令，等待设备进入 Standby 后再发
            // 避免重复设置_pendingCommand，导致重复发送 Device,Status
            if (_pendingCommand.Length == 0 || _pendingChamberId == 0)
            {
                _pendingChamberId = chamberId;
                _pendingCommand = "Measure";
                AppendLog($"设备状态为 {_lblDeviceStatus.Text}，真空已就绪，查询设备状态...");
                SendDeviceStatusOnce();
            }
            return;
        }

        try
        {
            var cmd = System.Text.Encoding.ASCII.GetBytes($"Measure,{chamberId},Start\r\n");
            if (_tcpStream != null)
            {
                lock (_tcpWriteLock)
                {
                    _tcpStream.Write(cmd);
                }
                AppendLog($">> RGA: Measure,{chamberId},Start");

                // 按钮变为"中止"状态，等待响应（用户可点击中止）
                _currentOperationType = "Measure";
                _waitingForMeasureResponse = true;
                _btnV2NGAlarm.Text = "中止";
                _btnV2NGAlarm.BackColor = Color.Red;
                _btnV2NGAlarm.Enabled = true;
            }
        }
        catch (Exception ex)
        {
            AppendLog($"TCP发送失败: {ex.Message}");
        }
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

        // 检查设备状态是否处于 Standby
        if (!_lblDeviceStatus.Text.Equals("Standby", StringComparison.OrdinalIgnoreCase))
        {
            // 记录待发送命令，等待设备进入 Standby 后再发
            // 避免重复设置_pendingCommand，导致重复发送 Device,Status
            if (_pendingCommand.Length == 0 || _pendingChamberId == 0)
            {
                _pendingChamberId = chamberId;
                _pendingCommand = "Cali";
                AppendLog($"设备状态为 {_lblDeviceStatus.Text}，真空已就绪，查询设备状态...");
                SendDeviceStatusOnce();
            }
            return;
        }

        try
        {
            var cmd = System.Text.Encoding.ASCII.GetBytes($"Cali,{chamberId},Start\r\n");
            if (_tcpStream != null)
            {
                lock (_tcpWriteLock)
                {
                    _tcpStream.Write(cmd);
                }
                AppendLog($">> RGA: Cali,{chamberId},Start [腔体{_selectedChamber}]\n");

                // 按钮变为"中止"状态，等待CaliEnd响应
                _currentOperationType = "Cali";
                _waitingForCalibrationResponse = true;
                _btnComplete.Text = "中止";
                _btnComplete.BackColor = Color.Red;
                _btnComplete.Enabled = true;
            }
            else
            {
                AppendLog($"TCP未连接，无法发送 Cali,{chamberId},Start");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"TCP发送失败: {ex.Message}");
        }
    }

    private void ResetMeasureButton()
    {
        _waitingForMeasureResponse = false;
        _waitingForStopResponse = false;
        _currentOperationType = "";
        _pendingChamberId = 0;
        _pendingCommand = "";
        _btnV2NGAlarm.Text = "测量";
        _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
        _btnV2NGAlarm.Enabled = true;
        // 恢复其他按钮
        _btnVacuumAlarm.Enabled = true;
        _btnComplete.Enabled = true;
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
        _currentOperationType = "";
        _pendingChamberId = 0;
        _pendingCommand = "";
        _btnComplete.Text = "校准";
        _btnComplete.BackColor = Color.FromArgb(100, 100, 180);
        _btnComplete.Enabled = true;
        // 恢复其他按钮
        _btnVacuumAlarm.Enabled = true;
        _btnV2NGAlarm.Enabled = true;
        _btnConnectCom.Enabled = true;
        _btnConnect.Enabled = true;
    }

    /// <summary>
    /// 执行中止/破空流程：停止测量、关闭阀门、执行破空动作
    /// </summary>
    private async Task ExecuteStopProcedure()
    {
        _waitingForStopResponse = false;
        _waitingForMeasureResponse = false;
        _waitingForCalibrationResponse = false;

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
                _btnVacuumAlarm.Enabled = false;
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
            try
            {
                SafeInvoke(() =>
                {
                    // 恢复按钮状态
                    _btnV2NGAlarm.Text = "测量";
                    _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
                    ResetMeasureButton();
                });
            }
            catch (ObjectDisposedException)
            {
                // 窗体已关闭，忽略
            }
        }
    }

    private Button _btnRefreshCom = null!;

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
                if (_waitingForStopResponse)
                {
                    if (trimmed.Equals("OK", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() =>
                        {
                            AppendLog($"<< RGA: OK - Stop指令响应，执行破空...");
                        });
                        _waitingForStopResponse = false;
                        _ = ExecuteStopProcedure();
                        continue;
                    }
                    else if (trimmed.Equals("FAIL", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() =>
                        {
                            AppendLog($"<< RGA: FAIL - Stop指令失败，关闭所有电磁阀");
                            _btnV2NGAlarm.Text = "测量";
                            _btnV2NGAlarm.BackColor = Color.FromArgb(0, 150, 200);
                        });
                        _waitingForStopResponse = false;
                        _gateway.StopMeasure(_selectedChamber);
                        _gateway.CloseAllValves();
                        continue;
                    }
                }

                // 紧急终止：如果正在测量/校准过程中收到 VacuumError 或 V2NG，立刻终止
                if (_waitingForMeasureResponse || _waitingForCalibrationResponse)
                {
                    if (trimmed.Equals("VacuumError", StringComparison.OrdinalIgnoreCase) || trimmed.Equals("V2NG", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() =>
                        {
                            AppendLog($"<< RGA: {trimmed} - 正在终止当前操作！");
                            ResetMeasureButton();
                            ResetCalibrationButton();
                            _gateway.CloseAllValves();
                        });
                        _ = VentingProcess("NG", "0", trimmed);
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
                        SafeInvoke(() =>
                        {
                            AppendLog($"<< RGA: FAIL - 对方忙碌，终止测量！");
                            ResetMeasureButton();
                            _gateway.CloseAllValves();
                        });
                        _ = VentingProcess("FAIL", "0", "对方忙碌");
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
                if (_waitingForCalibrationResponse || _waitingForCalibrationStopResponse)
                {
                    if (trimmed.Equals("OK", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() => AppendLog($"<< RGA: OK"));
                        if (_waitingForCalibrationStopResponse)
                        {
                            _waitingForCalibrationStopResponse = false;
                            _ = ExecuteCalibrationStopProcedure();
                        }
                        else
                        {
                            SafeInvoke(() => AppendLog($"继续等待 CaliEnd..."));
                        }
                        continue;
                    }
                    else if (trimmed.Equals("FAIL", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() =>
                        {
                            AppendLog($"<< RGA: FAIL - 校准中止，关闭所有电磁阀");
                            _btnComplete.Text = "校准";
                            _btnComplete.BackColor = Color.FromArgb(100, 100, 180);
                        });
                        _waitingForCalibrationResponse = false;
                        _waitingForCalibrationStopResponse = false;
                        _gateway.StopMeasure(_selectedChamber);
                        _gateway.CloseAllValves();
                        SafeInvoke(() => ResetCalibrationButton());
                        continue;
                    }
                    else if (trimmed.StartsWith("CaliEnd", StringComparison.OrdinalIgnoreCase))
                    {
                        SafeInvoke(() => AppendLog($"<< RGA: {trimmed}"));
                        _waitingForCalibrationResponse = false;
                        _waitingForDeviceStatusResult = true;
                        SendDeviceStatusOnce();
                        continue;
                    }
                }

                // 解析常规状态数据
                var dataParts = trimmed.Split(',');
                if (dataParts.Length >= 6)
                {
                    var status = dataParts[0].Trim();
                    var p3Vacuum = dataParts[1].Trim();
                    var result = dataParts[2].Trim();
                    var pressure = dataParts[3].Trim();
                    var failReason = dataParts[4].Trim();
                    var endTime = dataParts[5].Trim();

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

                    // MeasEnd后等待Device,Status结果，执行放气流程
                    if (_waitingForDeviceStatusResult && dataParts.Length >= 6)
                    {
                        _waitingForDeviceStatusResult = false;
                        var finalResult = dataParts[2].Trim();
                        var finalPressure = dataParts[3].Trim();
                        var finalFailReason = dataParts[4].Trim();
                        SafeInvoke(() => AppendLog($"测量结果: {finalResult}, 真空度: {finalPressure}, 原因: {finalFailReason}"));
                        _ = VentingProcess(finalResult, finalPressure, finalFailReason);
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
        _btnVacuumAlarm.Enabled = enabled;
        _btnV2NGAlarm.Enabled = enabled;
        _btnComplete.Enabled = enabled;
    }

    private void UpdateComPorts()
    {
        var availablePorts = _gateway.Hardware.GetAvailablePorts()
            .Where(p => p.StartsWith("COM") && int.TryParse(p.Substring(3), out var num) && num >= 1 && num <= 7)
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

        // 腔体面板真空度显示（仅腔体1显示P1值）
        double chamberVacuum = _gateway.GetCurrentVacuumValue();
        if (chamberVacuum > 0 && _lblChamberVacuumValues != null)
        {
            _lblChamberVacuumValues[0].Text = FormatPressure(chamberVacuum);
            for (int i = 1; i < 16; i++)
            {
                _lblChamberVacuumValues[i].Text = "--";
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
                lbl.ForeColor = Color.Red;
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
        // 取消所有异步操作
        _ventingCts?.Cancel();
        _clientCts?.Cancel();
        _tcpClient?.Close();
        _gateway.Dispose();
        base.OnFormClosing(e);
    }
}
