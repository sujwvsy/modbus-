using System.IO;
using System.Windows;
using ModbusTool.Infrastructure.Automation;
using ModbusTool.Infrastructure.Control;
using ModbusTool.Infrastructure.Communication;
using ModbusTool.Infrastructure.Configuration;
using ModbusTool.Infrastructure.Logging;
using ModbusTool.Infrastructure.Modbus;
using ModbusTool.Infrastructure.Polling;
using ModbusTool.Infrastructure.Monitoring;
using ModbusTool.ViewModels;

namespace ModbusTool.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        IModbusDeviceClient client = new ModbusTcpDeviceClient();
        var coordinator = new DeviceCommunicationCoordinator();
        var recoveryProbe = new DeviceRecoveryProbe(new ModbusTcpDeviceClient(), coordinator, TimeProvider.System);
        var controlService = new DeviceControlService(client, TimeProvider.System, coordinator: coordinator);
        var automationService = new AutomationService(controlService);
        var logDirectory = GetLogDirectory();
        var logger = new AppLogger(logDirectory, TimeProvider.System);
        var settingsStore = new AppSettingsStore(Path.Combine(AppContext.BaseDirectory, "modbus-tool.settings.json"));
        AppSettings? initialSettings = null;
        if (!settingsStore.TryLoad(out var savedSettings, out var loadError) && loadError is not null)
        {
            try
            {
                logger.WriteAsync($"配置加载失败，已使用默认配置：{loadError}", CancellationToken.None).GetAwaiter().GetResult();
            }
            catch
            {
            }
        }
        else
        {
            initialSettings = savedSettings;
        }

        var viewModel = new MainViewModel(
            new DevicePoller(client, TimeProvider.System, coordinator),
            controlService,
            automationService,
            logger,
            settingsStore: settingsStore,
            initialSettings: initialSettings,
            recoveryProbe: recoveryProbe);
        DataContext = viewModel;

        Closed += (_, _) => viewModel.Dispose();
    }

    private static string GetLogDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(System.IO.Path.Combine(current.FullName, "ModbusTool.sln")) &&
                Directory.Exists(System.IO.Path.Combine(current.FullName, "src")))
            {
                return System.IO.Path.Combine(current.FullName, "logs");
            }

            current = current.Parent;
        }

        return System.IO.Path.Combine(AppContext.BaseDirectory, "logs");
    }
}
