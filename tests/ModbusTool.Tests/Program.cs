using ModbusTool.Domain.Control;
using ModbusTool.Domain.Devices;
using ModbusTool.Domain.Protocol;
using ModbusTool.Infrastructure.Automation;
using ModbusTool.Infrastructure.Control;
using ModbusTool.Infrastructure.Communication;
using ModbusTool.Infrastructure.Configuration;
using ModbusTool.Infrastructure.Logging;
using ModbusTool.Infrastructure.Monitoring;
using ModbusTool.Infrastructure.Modbus;
using ModbusTool.Infrastructure.Polling;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Reflection;

var tests = new List<(string Name, Func<Task> Run)>
{
    ("协议常量符合 IPDS-M1 手册", TestRegisterConstants),
    ("通信状态包含通信故障", TestCommunicationFaultStateIsDefined),
    ("40907执行结果具备中文解释", TestControlResultDescriptionsAreDefined),
    ("电压电流按寄存器十进制值除以100", TestMeasurementConversion),
    ("40906 状态值映射分闸合闸", TestStateConversion),
    ("合闸保护禁止离线/未知/已合闸设备", TestCloseGuard),
    ("分闸保护禁止离线设备", TestOpenGuard),
    ("整轮轮询读取电压电流和40906状态", TestPollerReadsMeasurementsAndBreakerState),
    ("轮询将40001和40002合并为一次连续读取", TestPollerReadsMeasurementsInOneBlock),
    ("控制占用设备时轮询不能取得同一设备通信权", TestControlLeaseBlocksPollingLease),
    ("控制命令下发后立即查询40906", TestControlQueriesStateAfterCommand),
    ("控制命令下发后等待100毫秒再查询40906", TestControlWaitsBeforeFirstStateConfirmation),
    ("命令后40906读取失败返回离线结果而非抛出异常", TestCommandStateConfirmationFailureReturnsOfflineSnapshot),
    ("控制通信异常在成功轮询后恢复在线", TestControlCommunicationErrorRecoversAfterPolling),
    ("控制命令后读取40907并携带执行结果", TestControlReads40907AfterCommand),
    ("读取40907失败不影响40906状态刷新", TestControlResultReadFailureDoesNotBlockStateRefresh),
    ("重要日志只记录在线转离线并保留最近20条", TestImportantLogsKeepOnlyRecentTwentyItems),
    ("设备卡片用状态灯标记合闸分闸", TestDeviceCardStatusIndicators),
    ("自动化执行合闸等待分闸等待并统计一次", TestAutomationCycle),
    ("自动化停止后不增加统计次数", TestAutomationCancellation),
    ("automation counts a cycle after close then open before the next wait", TestAutomationCountsBeforeFinalWait),
    ("automation reports confirmed close snapshots before waiting", TestAutomationReportsCloseSnapshotsBeforeWaiting),
    ("automation records close success and open summary in operations csv", TestAutomationRecordsCloseSuccessAndOpenSummary),
    ("automation records offline close skip only in operations csv", TestAutomationRecordsOfflineCloseSkipOnlyInOperations),
    ("automation toggle runs cycles continuously until stopped", TestAutomationToggleRunsContinuouslyUntilStopped),
    ("close reads fresh 40906 and skips already closed device", TestCloseReadsFreshStateAndSkipsAlreadyClosedDevice),
    ("close read failure blocks and reports protection", TestCloseReadFailureBlocksAndReportsProtection),
    ("automation toggle remains clickable while running", TestAutomationToggleCommandCanStopWhileRunning),
    ("reset command sends open command to all configured devices", TestResetCommandSendsOpenToAllDevices),
    ("close protection appears in important logs", TestCloseProtectionAppearsInImportantLogs),
    ("measurement polling runs automatically", TestMeasurementPollingRunsAutomatically),
    ("read command starts measurement polling", TestReadStartsMeasurementPollingAsync),
    ("measurement polling refreshes breaker state indicators", TestMeasurementPollingRefreshesBreakerStateIndicators),
    ("transient polling failures do not immediately mark device offline", TestTransientPollingFailuresDoNotImmediatelyMarkOffline),
    ("protocol polling failure is not treated as offline", TestProtocolPollingFailureIsNotTreatedAsOffline),
    ("real Modbus TCP client reads holding register with protocol address offset", TestModbusTcpClientReadsHoldingRegister),
    ("real Modbus TCP client writes single register with protocol address offset", TestModbusTcpClientWritesSingleRegister),
    ("close command sends all devices concurrently", TestCloseCommandSendsAllDevicesConcurrently),
    ("open command sends all devices without configured interval", TestOpenCommandSendsAllDevicesWithoutInterval),
    ("read command refreshes breaker state", TestReadCommandRefreshesBreakerState),
    ("configured device count one only controls first device", TestConfiguredDeviceCountOneOnlyControlsFirstDevice),
    ("start ip input controls generated device addresses", TestStartIpInputControlsGeneratedDeviceAddresses),
    ("automation countdown updates while waiting", TestAutomationCountdownUpdatesWhileWaiting),
    ("manual control commands are disabled while automation is running", TestManualControlCommandsAreDisabledWhileAutomationIsRunning),
    ("40906 uses bit0 for breaker state and bit1 for trip alarm", TestBreakerStateBits),
    ("trip alarm appears in important logs and excel", TestTripAlarmAppearsInImportantLogsAndExcel),
    ("close retries the failed device immediately before moving on", TestCloseRetriesFailedDeviceImmediately),
    ("open retries failed devices after the first parallel batch", TestOpenRetriesFailedDevicesAfterBatch),
    ("control result does not overwrite newer offline polling state", TestControlResultDoesNotOverwriteNewerOfflinePollingState),
    ("合闸记录每台设备的真实完成日志", TestCloseLogsEachDeviceCompletion),
    ("恢复探测在设备恢复通信后立即回报在线状态", TestRecoveryProbeReportsRecoveredDevice),
    ("command query retries until expected breaker state", TestCommandQueryRetriesUntilExpectedBreakerState),
    ("second state confirmation reports attempt two and stops reading", TestCommandQueryReportsSecondConfirmationAttempt),
    ("third state confirmation reports attempt three and stops reading", TestCommandQueryReportsThirdConfirmationAttempt),
    ("second confirmation success log includes its read attempt", TestSecondConfirmationSuccessLogIncludesAttempt),
    ("third confirmation success log includes its read attempt", TestThirdConfirmationSuccessLogIncludesAttempt),
    ("important excel appends existing rows and rotates by date", TestImportantExcelAppendsExistingRowsAndRotatesByDate),
    ("logging failures do not propagate to callers", TestLoggingFailuresDoNotPropagate),
    ("app settings persist valid values and reject corrupt files", TestAppSettingsPersistence),
    ("simulator fault rate applies to every request", TestSimulatorFaultRateAppliesToEveryRequest),
    ("simulator stress metrics classify polling and control outcomes", TestSimulatorStressMetricsClassifyOutcomes),
    ("simulator distinguishes blackout trigger from blackout effect", TestSimulatorDistinguishesBlackoutTriggerFromEffect),
    ("recovery probe logs start once and recovery details", TestRecoveryProbeLogsStartOnceAndRecoveryDetails),
    ("applying configuration logs the verified address range once", TestApplyingConfigurationLogsVerifiedRangeOnce),
    ("recovery start log follows communication error log", TestRecoveryStartLogFollowsCommunicationErrorLog),
};

var failures = 0;
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL {test.Name}: {ex.Message}");
    }
}

if (failures > 0)
{
    Console.WriteLine($"{failures} test(s) failed.");
    Environment.Exit(1);
}

Console.WriteLine("All tests passed.");

static Task TestSimulatorFaultRateAppliesToEveryRequest()
{
    while (DateTimeOffset.UtcNow.ToUnixTimeSeconds() % 5 == 0)
    {
        Thread.Sleep(50);
    }

    var simulatorAssembly = Assembly.Load("ModbusTool.Simulator");
    var profileType = simulatorAssembly.GetType("FaultProfile")!;
    var profile = Activator.CreateInstance(profileType, 100)!;
    var next = profileType.GetMethod("Next")!;
    var faults = Enumerable.Range(0, 20)
        .Select(_ => next.Invoke(profile, new object[] { (byte)0x03, "127.0.0.1" })!)
        .Select(GetSimulatorFaultKindName);

    AssertTrue(faults.Any(kind => !string.Equals(kind, "None", StringComparison.Ordinal)));
    return Task.CompletedTask;
}

static Task TestSimulatorDistinguishesBlackoutTriggerFromEffect()
{
    var simulatorAssembly = Assembly.Load("ModbusTool.Simulator");
    var profileType = simulatorAssembly.GetType("FaultProfile")!;
    var profile = Activator.CreateInstance(profileType, 100, new Func<int, int>(_ => 2))!;
    var next = profileType.GetMethod("Next")!;

    var trigger = next.Invoke(profile, new object[] { (byte)0x03, "127.0.0.1" })!;
    var affected = next.Invoke(profile, new object[] { (byte)0x03, "127.0.0.1" })!;

    AssertEqual("NetworkBlackout", GetSimulatorFaultKindName(trigger));
    AssertTrue((bool)trigger.GetType().GetProperty("IsInjected")!.GetValue(trigger)!);
    AssertFalse((bool)trigger.GetType().GetProperty("IsBlackoutAffected")!.GetValue(trigger)!);
    AssertEqual("NetworkBlackout", GetSimulatorFaultKindName(affected));
    AssertFalse((bool)affected.GetType().GetProperty("IsInjected")!.GetValue(affected)!);
    AssertTrue((bool)affected.GetType().GetProperty("IsBlackoutAffected")!.GetValue(affected)!);
    return Task.CompletedTask;
}

static string GetSimulatorFaultKindName(object decision)
{
    return decision.GetType().GetProperty("Kind")!.GetValue(decision)!.ToString()!;
}

static Task TestSimulatorStressMetricsClassifyOutcomes()
{
    var simulatorAssembly = Assembly.Load("ModbusTool.Simulator");
    var metricsType = simulatorAssembly.GetType("StressMetrics");
    AssertTrue(metricsType is not null);

    var metrics = Activator.CreateInstance(metricsType!)!;
    var recordPoll = metricsType!.GetMethod("RecordPoll")!;
    var recordControl = metricsType.GetMethod("RecordControl")!;

    recordPoll.Invoke(metrics, new object[]
    {
        new[]
        {
            Snapshot("127.0.0.1", DeviceState.Open, DeviceOnlineState.Online),
            Snapshot("127.0.0.2", DeviceState.Unknown, DeviceOnlineState.CommunicationError),
            Snapshot("127.0.0.3", DeviceState.Unknown, DeviceOnlineState.Offline) with { IsPollingSkipped = true }
        }
    });

    var inputs = new[]
    {
        Snapshot("127.0.0.1", DeviceState.Open, DeviceOnlineState.Offline),
        Snapshot("127.0.0.2", DeviceState.Open, DeviceOnlineState.Online),
        Snapshot("127.0.0.3", DeviceState.Open, DeviceOnlineState.Online)
    };
    var results = new[]
    {
        inputs[0],
        inputs[1] with { State = DeviceState.Closed },
        inputs[2] with { ControlProtectionMessage = "合闸指令发送失败" }
    };
    recordControl.Invoke(metrics, new object[] { inputs, results, DeviceState.Closed });

    AssertEqual(1, (int)metricsType.GetProperty("PollSuccesses")!.GetValue(metrics)!);
    AssertEqual(1, (int)metricsType.GetProperty("PollFailures")!.GetValue(metrics)!);
    AssertEqual(1, (int)metricsType.GetProperty("PollLeaseSkips")!.GetValue(metrics)!);
    AssertEqual(1, (int)metricsType.GetProperty("ControlProtectionSkips")!.GetValue(metrics)!);
    AssertEqual(1, (int)metricsType.GetProperty("ControlSuccesses")!.GetValue(metrics)!);
    AssertEqual(1, (int)metricsType.GetProperty("ControlCommandSendFailures")!.GetValue(metrics)!);
    AssertEqual(0, (int)metricsType.GetProperty("ControlConfirmationFailures")!.GetValue(metrics)!);
    return Task.CompletedTask;
}

static async Task TestAppSettingsPersistence()
{
    var directory = Path.Combine(Path.GetTempPath(), $"modbus-settings-{Guid.NewGuid():N}");
    var path = Path.Combine(directory, "modbus-tool.settings.json");
    var expected = new AppSettings
    {
        StartIpAddress = "192.168.1.134",
        DeviceCount = 10,
        Port = 1502,
        AutomationPeriod = TimeSpan.FromSeconds(180)
    };
    var store = new AppSettingsStore(path);

    await store.SaveAsync(expected, CancellationToken.None);

    AssertTrue(store.TryLoad(out var actual, out _));
    AssertEqual(expected, actual);

    await File.WriteAllTextAsync(path, "{invalid json");
    AssertFalse(store.TryLoad(out _, out _));
}

static async Task TestLoggingFailuresDoNotPropagate()
{
    var blockedPath = Path.Combine(Path.GetTempPath(), $"modbus-log-blocked-{Guid.NewGuid():N}");
    await File.WriteAllTextAsync(blockedPath, "not a directory");
    var logger = new AppLogger(Path.Combine(blockedPath, "operations.csv"));

    await logger.WriteAsync("ordinary", CancellationToken.None);
    await logger.WriteExceptionAsync("test", new InvalidOperationException("expected"), CancellationToken.None);
    await logger.WriteImportantAsync(DateTimeOffset.Now, 1, "192.168.100.1", "important", "important", CancellationToken.None);
}

static Task TestRegisterConstants()
{
    AssertEqual((ushort)40001, IpdsM1Registers.CurrentRegister);
    AssertEqual((ushort)40002, IpdsM1Registers.VoltageRegister);
    AssertEqual((ushort)40901, IpdsM1Registers.CloseRegister);
    AssertEqual((ushort)40902, IpdsM1Registers.OpenRegister);
    AssertEqual((ushort)40906, IpdsM1Registers.BreakerStateRegister);
    AssertEqual((ushort)40907, IpdsM1Registers.ControlResultRegister);
    AssertEqual((ushort)0x5AA5, IpdsM1Registers.CloseCommandValue);
    AssertEqual((ushort)0xAA55, IpdsM1Registers.OpenCommandValue);
    return Task.CompletedTask;
}

static Task TestCommunicationFaultStateIsDefined()
{
    AssertTrue(Enum.GetNames<DeviceOnlineState>().Contains("CommunicationFault", StringComparer.Ordinal));
    return Task.CompletedTask;
}

static Task TestControlResultDescriptionsAreDefined()
{
    AssertEqual("正常执行", IpdsM1ValueConverter.DescribeControlResult(0));
    AssertTrue(IpdsM1ValueConverter.DescribeControlResult(1).Contains("执行器忙"));
    AssertTrue(IpdsM1ValueConverter.DescribeControlResult(2).Contains("命令被忽略"));
    AssertTrue(IpdsM1ValueConverter.DescribeControlResult(3).Contains("信号故障"));
    return Task.CompletedTask;
}

static Task TestMeasurementConversion()
{
    AssertEqual(12.56m, IpdsM1ValueConverter.ToCurrentAmps(1256));
    AssertEqual(220.35m, IpdsM1ValueConverter.ToVoltageVolts(22035));
    return Task.CompletedTask;
}

static Task TestStateConversion()
{
    AssertEqual(DeviceState.Open, IpdsM1ValueConverter.ToDeviceState(2));
    AssertEqual(DeviceState.Closed, IpdsM1ValueConverter.ToDeviceState(3));
    AssertEqual(DeviceState.Open, IpdsM1ValueConverter.ToDeviceState(0));
    AssertEqual(DeviceState.Closed, IpdsM1ValueConverter.ToDeviceState(1));
    return Task.CompletedTask;
}

static Task TestCloseGuard()
{
    AssertFalse(ControlGuard.CanClose(Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Offline)).Allowed);
    AssertFalse(ControlGuard.CanClose(Snapshot("192.168.100.1", DeviceState.Unknown, DeviceOnlineState.Online)).Allowed);
    AssertFalse(ControlGuard.CanClose(Snapshot("192.168.100.1", DeviceState.Closed, DeviceOnlineState.Online)).Allowed);
    AssertTrue(ControlGuard.CanClose(Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online)).Allowed);
    return Task.CompletedTask;
}

static Task TestOpenGuard()
{
    AssertFalse(ControlGuard.CanOpen(Snapshot("192.168.100.1", DeviceState.Closed, DeviceOnlineState.Offline)).Allowed);
    AssertTrue(ControlGuard.CanOpen(Snapshot("192.168.100.1", DeviceState.Unknown, DeviceOnlineState.Online)).Allowed);
    return Task.CompletedTask;
}

static async Task TestPollerReadsMeasurementsAndBreakerState()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 1234);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22035);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    var poller = new DevicePoller(fake, TimeProvider.System);

    var snapshots = await poller.PollOnceAsync(new[] { "192.168.100.1" }, 502, CancellationToken.None);

    var snapshot = Single(snapshots);
    AssertEqual(12.34m, snapshot.Current);
    AssertEqual(220.35m, snapshot.Voltage);
    AssertEqual(DeviceState.Closed, snapshot.State);
    AssertEqual(1, fake.CountBlockReads(IpdsM1Registers.CurrentRegister, 2));
    AssertTrue(fake.Reads.Any(x => x.Register == IpdsM1Registers.BreakerStateRegister));
}

static async Task TestPollerReadsMeasurementsInOneBlock()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 1234);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22035);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    var poller = new DevicePoller(fake, TimeProvider.System);

    await poller.PollOnceAsync(new[] { "192.168.100.1" }, 502, CancellationToken.None);

    AssertEqual(1, fake.CountBlockReads(IpdsM1Registers.CurrentRegister, 2));
    AssertEqual(0, fake.CountReads(IpdsM1Registers.CurrentRegister));
    AssertEqual(0, fake.CountReads(IpdsM1Registers.VoltageRegister));
    AssertEqual(1, fake.CountReads(IpdsM1Registers.BreakerStateRegister));
}

static async Task TestControlLeaseBlocksPollingLease()
{
    var coordinator = new DeviceCommunicationCoordinator();
    await using var controlLease = await coordinator.AcquireControlAsync("192.168.100.1", CancellationToken.None);

    AssertFalse(coordinator.TryAcquirePolling("192.168.100.1", out var pollingLease));
    AssertEqual(null, pollingLease);
}

static async Task TestControlQueriesStateAfterCommand()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var service = new DeviceControlService(fake, TimeProvider.System);

    var result = await service.CloseAllAsync(new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) }, 502, CancellationToken.None);

    AssertTrue(fake.Writes.Any(x => x.Register == IpdsM1Registers.CloseRegister && x.Value == IpdsM1Registers.CloseCommandValue));
    AssertTrue(fake.Reads.Any(x => x.Register == IpdsM1Registers.BreakerStateRegister));
    AssertEqual(DeviceState.Closed, Single(result).State);
}

static async Task TestControlWaitsBeforeFirstStateConfirmation()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var requestedDelays = new List<TimeSpan>();
    var service = new DeviceControlService(
        fake,
        TimeProvider.System,
        stateConfirmInterval: TimeSpan.FromMilliseconds(300),
        confirmationDelayAsync: (delay, _) =>
        {
            requestedDelays.Add(delay);
            return Task.CompletedTask;
        });

    await service.CloseAllAsync(
        new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) },
        502,
        CancellationToken.None);

    AssertEqual(TimeSpan.FromMilliseconds(100), requestedDelays[0]);
}

static async Task TestCommandStateConfirmationFailureReturnsOfflineSnapshot()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var service = new DeviceControlService(
        fake,
        TimeProvider.System,
        confirmationDelayAsync: (_, _) => Task.CompletedTask);

    fake.AfterWrite = (_, _, register, _) =>
    {
        if (register == IpdsM1Registers.CloseRegister)
        {
            fake.FailingReads.Add(("192.168.100.1", IpdsM1Registers.BreakerStateRegister));
        }
    };
    var result = await service.CloseAllAsync(
        new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) },
        502,
        CancellationToken.None);

    AssertEqual(DeviceOnlineState.CommunicationError, Single(result).OnlineState);
    AssertTrue(Single(result).ControlProtectionMessage?.Contains("40906") == true);
}

static async Task TestControlCommunicationErrorRecoversAfterPolling()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    fake.FailingReads.Add(("192.168.100.1", IpdsM1Registers.BreakerStateRegister));
    var service = new DeviceControlService(fake, TimeProvider.System, confirmationDelayAsync: (_, _) => Task.CompletedTask);

    var failed = await service.CloseAllAsync(
        new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) },
        502,
        CancellationToken.None);
    AssertEqual(DeviceOnlineState.CommunicationError, Single(failed).OnlineState);

    fake.FailingReads.Clear();
    var recovered = await service.ReadBreakerStatesAsync(failed, 502, CancellationToken.None);
    AssertEqual(DeviceOnlineState.Online, Single(recovered).OnlineState);

    var retried = await service.CloseAllAsync(recovered, 502, CancellationToken.None);
    AssertEqual(DeviceState.Closed, Single(retried).State);
    AssertTrue(Single(retried).ControlProtectionMessage is null);
}

static async Task TestCloseReadsFreshStateAndSkipsAlreadyClosedDevice()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    var service = new DeviceControlService(fake, TimeProvider.System);

    var result = await service.CloseAllAsync(new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) }, 502, CancellationToken.None);

    AssertTrue(fake.Reads.Any(x => x.Register == IpdsM1Registers.BreakerStateRegister));
    AssertFalse(fake.Writes.Any(x => x.Register == IpdsM1Registers.CloseRegister));
    AssertEqual(DeviceState.Closed, Single(result).State);
    AssertTrue(Single(result).ControlProtectionMessage?.Contains("已合闸") == true);
}

static async Task TestCloseReadFailureBlocksAndReportsProtection()
{
    var fake = new FakeModbusDeviceClient();
    fake.FailingReads.Add(("192.168.100.1", IpdsM1Registers.BreakerStateRegister));
    var service = new DeviceControlService(fake, TimeProvider.System);

    var result = await service.CloseAllAsync(new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) }, 502, CancellationToken.None);

    AssertFalse(fake.Writes.Any(x => x.Register == IpdsM1Registers.CloseRegister));
    AssertEqual(DeviceOnlineState.CommunicationError, Single(result).OnlineState);
    AssertTrue(Single(result).ControlProtectionMessage?.Contains("禁止合闸") == true);
}

static async Task TestControlReads40907AfterCommand()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.ControlResultRegister, 3);
    var service = new DeviceControlService(fake, TimeProvider.System);

    var result = await service.CloseAllAsync(new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) }, 502, CancellationToken.None);

    AssertTrue(fake.Reads.Any(x => x.Register == IpdsM1Registers.ControlResultRegister));
    AssertEqual((ushort?)3, Single(result).LastControlResultCode);
}

static async Task TestControlResultReadFailureDoesNotBlockStateRefresh()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    fake.FailingReads.Add(("192.168.100.1", IpdsM1Registers.ControlResultRegister));
    var service = new DeviceControlService(fake, TimeProvider.System);

    var result = await service.CloseAllAsync(new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) }, 502, CancellationToken.None);

    var snapshot = Single(result);
    AssertEqual(DeviceState.Closed, snapshot.State);
    AssertEqual(null, snapshot.LastControlResultCode);
    AssertTrue(snapshot.ControlResultReadError?.Contains("40907") == true);
}

static async Task TestImportantLogsKeepOnlyRecentTwentyItems()
{
    var fake = new FakeModbusDeviceClient();
    var tempLogPath = Path.Combine(Path.GetTempPath(), $"modbus-important-{Guid.NewGuid():N}.csv");
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(tempLogPath));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 100);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22000);
    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(200);

    for (var i = 0; i < 21; i++)
    {
        fake.OfflineIps.Add("192.168.100.1");
        viewModel.PollOnceCommand.Execute(null);
        await Task.Delay(200);
        viewModel.PollOnceCommand.Execute(null);
        await Task.Delay(200);
        viewModel.PollOnceCommand.Execute(null);
        await Task.Delay(200);
        fake.OfflineIps.Clear();
        viewModel.PollOnceCommand.Execute(null);
        await Task.Delay(200);
    }

    AssertEqual(20, viewModel.ImportantLogs.Count);
    AssertTrue(viewModel.ImportantLogs.Any(x => x.Message.Contains("通信异常")));
    AssertTrue(File.ReadAllText(TodaysOperationsPath(tempLogPath)).Contains("通信异常"));
}

static Task TestDeviceCardStatusIndicators()
{
    var card = new ModbusTool.ViewModels.DeviceCardViewModel();

    card.Update(Snapshot("192.168.100.1", DeviceState.Closed, DeviceOnlineState.Online));
    AssertTrue(card.IsClosedIndicatorActive);
    AssertFalse(card.IsOpenIndicatorActive);

    card.Update(Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online));
    AssertFalse(card.IsClosedIndicatorActive);
    AssertTrue(card.IsOpenIndicatorActive);

    card.Update(Snapshot("192.168.100.1", DeviceState.Unknown, DeviceOnlineState.Online));
    AssertFalse(card.IsClosedIndicatorActive);
    AssertFalse(card.IsOpenIndicatorActive);

    card.Update(Snapshot("192.168.100.1", DeviceState.Closed, DeviceOnlineState.Offline));
    AssertFalse(card.IsClosedIndicatorActive);
    AssertFalse(card.IsOpenIndicatorActive);

    return Task.CompletedTask;
}

static async Task TestAutomationCycle()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var control = new DeviceControlService(fake, TimeProvider.System);
    var automation = new AutomationService(control);

    await automation.RunOneCycleAsync(new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) }, 502, TimeSpan.Zero, CancellationToken.None);

    AssertEqual(1, automation.CompletedOpenCloseCount);
    AssertEqual(1, automation.SuccessfulOpenCloseCount);
    AssertEqual(2, fake.Writes.Count);
    AssertEqual(IpdsM1Registers.CloseRegister, fake.Writes[0].Register);
    AssertEqual(IpdsM1Registers.OpenRegister, fake.Writes[1].Register);
}

static async Task TestAutomationCancellation()
{
    var fake = new FakeModbusDeviceClient();
    var control = new DeviceControlService(fake, TimeProvider.System);
    var automation = new AutomationService(control);
    using var cts = new CancellationTokenSource();
    await cts.CancelAsync();

    await AssertThrowsAsync<OperationCanceledException>(() =>
        automation.RunOneCycleAsync(new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) }, 502, TimeSpan.Zero, cts.Token));
    AssertEqual(0, automation.CompletedOpenCloseCount);
}

static async Task TestAutomationCountsBeforeFinalWait()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var control = new DeviceControlService(fake, TimeProvider.System);
    var automation = new AutomationService(control);
    using var cts = new CancellationTokenSource();

    var task = automation.RunOneCycleAsync(
        new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) },
        502,
        TimeSpan.FromMilliseconds(500),
        cts.Token);

    await WaitUntilAsync(() => automation.CompletedOpenCloseCount == 1, TimeSpan.FromSeconds(2));
    AssertEqual(1, automation.CompletedOpenCloseCount);

    await cts.CancelAsync();
    await AssertThrowsAsync<OperationCanceledException>(() => task);
}

static async Task TestAutomationReportsCloseSnapshotsBeforeWaiting()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var automation = new AutomationService(new DeviceControlService(fake, TimeProvider.System));
    IReadOnlyList<DeviceSnapshot>? reported = null;

    await automation.RunOneCycleAsync(
        new[] { Snapshot("192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) },
        502,
        TimeSpan.Zero,
        CancellationToken.None,
        onCloseCompletedAsync: (snapshots, _) =>
        {
            reported = snapshots;
            return Task.CompletedTask;
        });

    AssertEqual(DeviceState.Closed, Single(reported!).State);
}

static async Task TestAutomationRecordsCloseSuccessAndOpenSummary()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 100);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22000);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var tempLogPath = Path.Combine(Path.GetTempPath(), $"modbus-auto-log-{Guid.NewGuid():N}.csv");
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(tempLogPath));

    viewModel.DeviceCountText = "1";
    viewModel.AutomationPeriodSecondsText = "0";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await WaitUntilAsync(() => viewModel.Devices[0].OnlineState == DeviceOnlineState.Online, TimeSpan.FromSeconds(2));

    viewModel.ToggleAutomationCommand.Execute(null);
    await WaitUntilAsync(() => File.Exists(TodaysOperationsPath(tempLogPath)) && File.ReadAllText(TodaysOperationsPath(tempLogPath)).Contains("自动化分闸成功"), TimeSpan.FromSeconds(2));
    viewModel.ToggleAutomationCommand.Execute(null);

    var log = File.ReadAllText(TodaysOperationsPath(tempLogPath));
    AssertTrue(log.Contains("自动化合闸成功"));
    AssertTrue(log.Contains("自动化分闸成功"));
}

static async Task TestAutomationRecordsOfflineCloseSkipOnlyInOperations()
{
    var fake = new FakeModbusDeviceClient();
    var tempLogPath = Path.Combine(Path.GetTempPath(), $"modbus-auto-offline-{Guid.NewGuid():N}.csv");
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(tempLogPath));

    viewModel.DeviceCountText = "1";
    viewModel.AutomationPeriodSecondsText = "30";
    viewModel.ApplySettingsCommand.Execute(null);

    viewModel.ToggleAutomationCommand.Execute(null);
    await WaitUntilAsync(() => File.Exists(TodaysOperationsPath(tempLogPath)) && File.ReadAllText(TodaysOperationsPath(tempLogPath)).Contains("自动化合闸跳过"), TimeSpan.FromSeconds(2));
    viewModel.ToggleAutomationCommand.Execute(null);
    await Task.Delay(100);

    AssertTrue(File.ReadAllText(TodaysOperationsPath(tempLogPath)).Contains("自动化合闸跳过"));
    AssertEqual(0, viewModel.ImportantLogs.Count);
}

static async Task TestAutomationToggleRunsContinuouslyUntilStopped()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-auto-loop-{Guid.NewGuid():N}.csv")));

    viewModel.DeviceCountText = "1";
    viewModel.AutomationPeriodSecondsText = "0";
    viewModel.ApplySettingsCommand.Execute(null);

    viewModel.ToggleAutomationCommand.Execute(null);
    await WaitUntilAsync(() => viewModel.CompletedOpenCloseCount >= 2, TimeSpan.FromSeconds(2));
    viewModel.ToggleAutomationCommand.Execute(null);
    await Task.Delay(200);

    AssertFalse(viewModel.IsAutomationRunning);
}

static async Task TestAutomationToggleCommandCanStopWhileRunning()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-auto-{Guid.NewGuid():N}.csv")));

    viewModel.DeviceCountText = "1";
    viewModel.AutomationPeriodSecondsText = "30";
    viewModel.ApplySettingsCommand.Execute(null);

    viewModel.ToggleAutomationCommand.Execute(null);
    await Task.Delay(200);

    AssertTrue(viewModel.IsAutomationRunning);
    AssertTrue(viewModel.ToggleAutomationCommand.CanExecute(null));

    viewModel.ToggleAutomationCommand.Execute(null);
    await Task.Delay(200);

    AssertFalse(viewModel.IsAutomationRunning);
}

static async Task TestCloseProtectionAppearsInImportantLogs()
{
    var fake = new FakeModbusDeviceClient();
    fake.FailingReads.Add(("192.168.100.1", IpdsM1Registers.BreakerStateRegister));
    var tempLogPath = Path.Combine(Path.GetTempPath(), $"modbus-close-protect-{Guid.NewGuid():N}.csv");
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(tempLogPath));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.CloseCommand.Execute(null);
    await Task.Delay(200);

    AssertEqual(1, viewModel.ImportantLogs.Count);
    AssertTrue(viewModel.ImportantLogs[0].Message.Contains("禁止合闸"));
    AssertTrue(File.ReadAllText(TodaysOperationsPath(tempLogPath)).Contains("禁止合闸"));
}

static async Task TestResetCommandSendsOpenToAllDevices()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.BreakerStateRegister, 3);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-reset-{Guid.NewGuid():N}.csv")));

    viewModel.DeviceCountText = "2";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.ResetCommand.Execute(null);
    await Task.Delay(300);

    var openWrites = fake.Writes.Where(x => x.Register == IpdsM1Registers.OpenRegister).ToArray();
    AssertEqual(2, openWrites.Length);
    AssertTrue(openWrites.Any(x => x.Ip == "192.168.100.1"));
    AssertTrue(openWrites.Any(x => x.Ip == "192.168.100.2"));
}

static async Task TestMeasurementPollingRunsAutomatically()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 1234);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22035);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-poll-{Guid.NewGuid():N}.csv")),
        TimeSpan.FromMilliseconds(50));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.StartMeasurementPolling();
    await WaitUntilAsync(() => fake.CountBlockReads(IpdsM1Registers.CurrentRegister, 2) >= 2, TimeSpan.FromSeconds(2));
    viewModel.Dispose();

    AssertEqual("12.34 A", viewModel.Devices[0].CurrentText);
    AssertEqual("220.35 V", viewModel.Devices[0].VoltageText);
    AssertEqual(DeviceOnlineState.Online, viewModel.Devices[0].OnlineState);
}

static async Task TestReadStartsMeasurementPollingAsync()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 1234);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22035);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-read-starts-polling-{Guid.NewGuid():N}.csv")),
        TimeSpan.FromMilliseconds(50));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);

    await WaitUntilAsync(
        () => fake.CountBlockReads(IpdsM1Registers.CurrentRegister, 2) >= 2,
        TimeSpan.FromSeconds(2));
    viewModel.Dispose();

    AssertEqual("12.34 A", viewModel.Devices[0].CurrentText);
    AssertEqual(DeviceOnlineState.Online, viewModel.Devices[0].OnlineState);
}

static async Task TestMeasurementPollingRefreshesBreakerStateIndicators()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 1234);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22035);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-poll-{Guid.NewGuid():N}.csv")),
        TimeSpan.FromMilliseconds(50));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.StartMeasurementPolling();
    await WaitUntilAsync(() => fake.CountReads(IpdsM1Registers.BreakerStateRegister) >= 1, TimeSpan.FromSeconds(2));
    viewModel.Dispose();

    AssertTrue(viewModel.Devices[0].IsClosedIndicatorActive);
    AssertFalse(viewModel.Devices[0].IsOpenIndicatorActive);
}

static async Task TestTransientPollingFailuresDoNotImmediatelyMarkOffline()
{
    var fake = new FakeModbusDeviceClient();
    var tempLogPath = Path.Combine(Path.GetTempPath(), $"modbus-transient-{Guid.NewGuid():N}.csv");
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 1234);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22035);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(tempLogPath));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(200);
    AssertEqual(DeviceOnlineState.Online, viewModel.Devices[0].OnlineState);

    fake.OfflineIps.Add("192.168.100.1");
    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(200);
    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(200);
    AssertEqual(DeviceOnlineState.CommunicationError, viewModel.Devices[0].OnlineState);
    AssertEqual(1, viewModel.ImportantLogs.Count);

    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(200);
    AssertEqual(DeviceOnlineState.CommunicationError, viewModel.Devices[0].OnlineState);
    AssertEqual(1, viewModel.ImportantLogs.Count);
    AssertTrue(File.ReadAllText(TodaysOperationsPath(tempLogPath)).Contains("通信异常"));
}

static async Task TestProtocolPollingFailureIsNotTreatedAsOffline()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 1234);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22035);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-protocol-{Guid.NewGuid():N}.csv")));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(200);
    fake.ProtocolErrorIps.Add("192.168.100.1");

    for (var attempt = 0; attempt < 3; attempt++)
    {
        viewModel.PollOnceCommand.Execute(null);
        await Task.Delay(200);
    }

    AssertEqual(DeviceOnlineState.CommunicationError, viewModel.Devices[0].OnlineState);
    AssertEqual(0, viewModel.ImportantLogs.Count);
}

static async Task TestModbusTcpClientReadsHoldingRegister()
{
    var server = TcpListener.Create(0);
    server.Start();
    var port = ((IPEndPoint)server.LocalEndpoint).Port;
    var serverTask = Task.Run(async () =>
    {
        using var tcp = await server.AcceptTcpClientAsync();
        await using var stream = tcp.GetStream();
        var request = new byte[12];
        await stream.ReadExactlyAsync(request);
        AssertEqual((byte)0x03, request[7]);
        AssertEqual((ushort)0, ReadUInt16(request, 8));
        AssertEqual((ushort)1, ReadUInt16(request, 10));

        var response = new byte[]
        {
            request[0], request[1], 0x00, 0x00, 0x00, 0x05, request[6],
            0x03, 0x02, 0x04, 0xD2
        };
        await stream.WriteAsync(response);
    });

    try
    {
        var client = new ModbusTcpDeviceClient(TimeSpan.FromSeconds(1), unitId: 1);
        var value = await client.ReadHoldingRegisterAsync(IPAddress.Loopback.ToString(), port, IpdsM1Registers.CurrentRegister, CancellationToken.None);

        AssertEqual((ushort)1234, value);
        await serverTask;
    }
    finally
    {
        server.Stop();
    }
}

static async Task TestModbusTcpClientWritesSingleRegister()
{
    var server = TcpListener.Create(0);
    server.Start();
    var port = ((IPEndPoint)server.LocalEndpoint).Port;
    var serverTask = Task.Run(async () =>
    {
        using var tcp = await server.AcceptTcpClientAsync();
        await using var stream = tcp.GetStream();
        var request = new byte[12];
        await stream.ReadExactlyAsync(request);
        AssertEqual((byte)0x06, request[7]);
        AssertEqual((ushort)900, ReadUInt16(request, 8));
        AssertEqual(IpdsM1Registers.CloseCommandValue, ReadUInt16(request, 10));

        await stream.WriteAsync(request);
    });

    try
    {
        var client = new ModbusTcpDeviceClient(TimeSpan.FromSeconds(1), unitId: 1);
        await client.WriteSingleRegisterAsync(IPAddress.Loopback.ToString(), port, IpdsM1Registers.CloseRegister, IpdsM1Registers.CloseCommandValue, CancellationToken.None);
        await serverTask;
    }
    finally
    {
        server.Stop();
    }
}

static async Task TestCloseCommandSendsAllDevicesConcurrently()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 0);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22000);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.BreakerStateRegister, 2);
    var secondConfirmationReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var releaseConfirmations = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var confirmationCalls = 0;
    var service = new DeviceControlService(
        fake,
        TimeProvider.System,
        confirmationDelayAsync: async (_, _) =>
        {
            if (Interlocked.Increment(ref confirmationCalls) == 2)
            {
                secondConfirmationReached.SetResult();
            }

            await releaseConfirmations.Task;
        });

    var closeTask = service.CloseAllAsync(
        new[]
        {
            SnapshotWithId(1, "192.168.100.1", DeviceState.Open, DeviceOnlineState.Online),
            SnapshotWithId(2, "192.168.100.2", DeviceState.Open, DeviceOnlineState.Online)
        },
        502,
        CancellationToken.None);

    var completed = await Task.WhenAny(secondConfirmationReached.Task, Task.Delay(250));
    releaseConfirmations.SetResult();
    await closeTask;

    var closeWrites = fake.Writes.Where(x => x.Register == IpdsM1Registers.CloseRegister).ToArray();
    AssertEqual(2, closeWrites.Length);
    AssertTrue(completed == secondConfirmationReached.Task);
}

static async Task TestOpenCommandSendsAllDevicesWithoutInterval()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.BreakerStateRegister, 3);
    var service = new DeviceControlService(fake, TimeProvider.System);
    var started = DateTimeOffset.UtcNow;

    await service.OpenAllAsync(
        new[]
        {
            SnapshotWithId(1, "192.168.100.1", DeviceState.Closed, DeviceOnlineState.Online),
            SnapshotWithId(2, "192.168.100.2", DeviceState.Closed, DeviceOnlineState.Online)
        },
        502,
        CancellationToken.None);

    var openWrites = fake.Writes.Where(x => x.Register == IpdsM1Registers.OpenRegister).ToArray();
    AssertEqual(2, openWrites.Length);
    AssertTrue(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(1));
}

static async Task TestReadCommandRefreshesBreakerState()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 0);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22000);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 3);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-read-state-{Guid.NewGuid():N}.csv")));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(300);

    AssertTrue(viewModel.Devices[0].IsClosedIndicatorActive);
    AssertTrue(fake.CountReads(IpdsM1Registers.BreakerStateRegister) >= 1);
    viewModel.Dispose();
}

static async Task TestConfiguredDeviceCountOneOnlyControlsFirstDevice()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.BreakerStateRegister, 2);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-one-device-{Guid.NewGuid():N}.csv")));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(300);
    viewModel.CloseCommand.Execute(null);
    await Task.Delay(300);

    var closeWrites = fake.Writes.Where(x => x.Register == IpdsM1Registers.CloseRegister).ToArray();
    AssertEqual(1, closeWrites.Length);
    AssertEqual("192.168.100.1", closeWrites[0].Ip);
    AssertFalse(fake.Writes.Any(x => x.Ip == "192.168.100.2"));
}

static Task TestStartIpInputControlsGeneratedDeviceAddresses()
{
    var fake = new FakeModbusDeviceClient();
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-prefix-{Guid.NewGuid():N}.csv")));

    viewModel.IpPrefixText = "192.168.1.134";
    viewModel.DeviceCountText = "10";
    viewModel.ApplySettingsCommand.Execute(null);

    AssertEqual(10, viewModel.Devices.Count);
    AssertEqual("192.168.1.134", viewModel.Devices[0].IpAddress);
    AssertEqual("192.168.1.143", viewModel.Devices[9].IpAddress);
    return Task.CompletedTask;
}

static async Task TestAutomationCountdownUpdatesWhileWaiting()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-countdown-{Guid.NewGuid():N}.csv")));

    viewModel.DeviceCountText = "1";
    viewModel.AutomationPeriodSecondsText = "2";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.ToggleAutomationCommand.Execute(null);

    await WaitUntilAsync(() => viewModel.AutomationCountdownText.Contains("2"), TimeSpan.FromSeconds(2));
    AssertTrue(viewModel.AutomationCountdownText.Contains("s"));

    viewModel.ToggleAutomationCommand.Execute(null);
    await Task.Delay(200);
}

static async Task TestManualControlCommandsAreDisabledWhileAutomationIsRunning()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 2);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-lock-{Guid.NewGuid():N}.csv")));

    viewModel.DeviceCountText = "1";
    viewModel.AutomationPeriodSecondsText = "30";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.ToggleAutomationCommand.Execute(null);
    await Task.Delay(200);

    AssertTrue(viewModel.IsAutomationRunning);
    AssertFalse(viewModel.CloseCommand.CanExecute(null));
    AssertFalse(viewModel.OpenCommand.CanExecute(null));
    AssertFalse(viewModel.ResetCommand.CanExecute(null));
    AssertFalse(viewModel.ApplySettingsCommand.CanExecute(null));
    AssertFalse(viewModel.ClearCountCommand.CanExecute(null));
    AssertTrue(viewModel.ToggleAutomationCommand.CanExecute(null));

    viewModel.ToggleAutomationCommand.Execute(null);
    await Task.Delay(200);
}

static Task TestBreakerStateBits()
{
    AssertEqual(DeviceState.Open, IpdsM1ValueConverter.ToDeviceState(0b10));
    AssertFalse(IpdsM1ValueConverter.HasTripAlarm(0b10));

    AssertEqual(DeviceState.Closed, IpdsM1ValueConverter.ToDeviceState(0b11));
    AssertFalse(IpdsM1ValueConverter.HasTripAlarm(0b11));

    AssertEqual(DeviceState.Open, IpdsM1ValueConverter.ToDeviceState(0b00));
    AssertTrue(IpdsM1ValueConverter.HasTripAlarm(0b00));

    AssertEqual(DeviceState.Closed, IpdsM1ValueConverter.ToDeviceState(0b01));
    AssertTrue(IpdsM1ValueConverter.HasTripAlarm(0b01));
    return Task.CompletedTask;
}

static async Task TestTripAlarmAppearsInImportantLogsAndExcel()
{
    var fake = new FakeModbusDeviceClient();
    var tempLogPath = Path.Combine(Path.GetTempPath(), $"modbus-trip-{Guid.NewGuid():N}.csv");
    var excelPath = TodaysImportantExcelPath(tempLogPath);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 1234);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22035);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b01);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(tempLogPath));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(300);

    AssertEqual(1, viewModel.ImportantLogs.Count);
    AssertTrue(viewModel.ImportantLogs[0].Message.Contains("脱扣器报警"));
    AssertTrue(File.Exists(excelPath));
}

static async Task TestCloseRetriesFailedDeviceImmediately()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.FailingWriteAttempts[("192.168.100.1", IpdsM1Registers.CloseRegister)] = 2;
    var service = new DeviceControlService(fake, TimeProvider.System);

    await service.CloseAllAsync(
        new[]
        {
            SnapshotWithId(1, "192.168.100.1", DeviceState.Open, DeviceOnlineState.Online),
            SnapshotWithId(2, "192.168.100.2", DeviceState.Open, DeviceOnlineState.Online)
        },
        502,
        CancellationToken.None);

    var closeWrites = fake.Writes.Where(x => x.Register == IpdsM1Registers.CloseRegister).ToArray();
    AssertEqual("192.168.100.1", closeWrites[0].Ip);
    AssertEqual("192.168.100.1", closeWrites[1].Ip);
    AssertEqual("192.168.100.1", closeWrites[2].Ip);
    AssertEqual("192.168.100.2", closeWrites[3].Ip);
}

static async Task TestOpenRetriesFailedDevicesAfterBatch()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b11);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.BreakerStateRegister, 0b11);
    fake.FailingWriteAttempts[("192.168.100.1", IpdsM1Registers.OpenRegister)] = 1;
    var service = new DeviceControlService(fake, TimeProvider.System);

    await service.OpenAllAsync(
        new[]
        {
            SnapshotWithId(1, "192.168.100.1", DeviceState.Closed, DeviceOnlineState.Online),
            SnapshotWithId(2, "192.168.100.2", DeviceState.Closed, DeviceOnlineState.Online)
        },
        502,
        CancellationToken.None);

    var openWrites = fake.Writes.Where(x => x.Register == IpdsM1Registers.OpenRegister).ToArray();
    AssertEqual(3, openWrites.Length);
    AssertEqual("192.168.100.1", openWrites[0].Ip);
    AssertEqual("192.168.100.2", openWrites[1].Ip);
    AssertEqual("192.168.100.1", openWrites[2].Ip);
}

static async Task TestControlResultDoesNotOverwriteNewerOfflinePollingState()
{
    var fake = new FakeModbusDeviceClient();
    var tempLogPath = Path.Combine(Path.GetTempPath(), $"modbus-stale-control-{Guid.NewGuid():N}.csv");
    fake.SetRegister("192.168.100.1", IpdsM1Registers.CurrentRegister, 100);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.VoltageRegister, 22000);
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.CurrentRegister, 100);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.VoltageRegister, 22000);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.BreakerStateRegister, 0b10);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new ModbusTool.Infrastructure.Logging.AppLogger(tempLogPath));

    viewModel.DeviceCountText = "2";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await WaitUntilAsync(() => viewModel.Devices[0].OnlineState == DeviceOnlineState.Online, TimeSpan.FromSeconds(2));

    viewModel.CloseCommand.Execute(null);
    await WaitUntilAsync(() => fake.Writes.Any(x => x.Ip == "192.168.100.1" && x.Register == IpdsM1Registers.CloseRegister), TimeSpan.FromSeconds(2));

    fake.OfflineIps.Add("192.168.100.1");
    viewModel.PollOnceCommand.Execute(null);
    await WaitUntilAsync(() => viewModel.Devices[0].OnlineState == DeviceOnlineState.CommunicationError, TimeSpan.FromSeconds(2));

    await WaitUntilAsync(() => !viewModel.CloseCommand.CanExecute(null), TimeSpan.FromMilliseconds(100));
    await WaitUntilAsync(() => viewModel.CloseCommand.CanExecute(null), TimeSpan.FromSeconds(3));

    AssertEqual(DeviceOnlineState.CommunicationError, viewModel.Devices[0].OnlineState);
    AssertEqual(1, viewModel.ImportantLogs.Count(x => x.DeviceId == 1 && x.Message.Contains("通信异常", StringComparison.Ordinal)));
}

static async Task TestCommandQueryRetriesUntilExpectedBreakerState()
{
    var fake = new FakeModbusDeviceClient();
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b11);
    var service = new DeviceControlService(fake, TimeProvider.System, TimeSpan.FromMilliseconds(1));

    var result = await service.CloseAllAsync(
        new[] { SnapshotWithId(1, "192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) },
        502,
        CancellationToken.None);

    AssertEqual(DeviceState.Closed, Single(result).State);
    AssertTrue(fake.CountReads(IpdsM1Registers.BreakerStateRegister) >= 3);
}

static async Task TestCommandQueryReportsSecondConfirmationAttempt()
{
    var fake = new FakeModbusDeviceClient();
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b11);
    var service = new DeviceControlService(fake, TimeProvider.System, TimeSpan.Zero);

    var result = await service.CloseAllAsync(
        new[] { SnapshotWithId(1, "192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) },
        502,
        CancellationToken.None);

    AssertEqual(2, Single(result).StateConfirmationAttempt);
    AssertEqual(3, fake.CountReads(IpdsM1Registers.BreakerStateRegister));
}

static async Task TestCommandQueryReportsThirdConfirmationAttempt()
{
    var fake = new FakeModbusDeviceClient();
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.QueueRead("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b11);
    var service = new DeviceControlService(fake, TimeProvider.System, TimeSpan.Zero);

    var result = await service.CloseAllAsync(
        new[] { SnapshotWithId(1, "192.168.100.1", DeviceState.Open, DeviceOnlineState.Online) },
        502,
        CancellationToken.None);

    AssertEqual(3, Single(result).StateConfirmationAttempt);
    AssertEqual(4, fake.CountReads(IpdsM1Registers.BreakerStateRegister));
}

static async Task TestSecondConfirmationSuccessLogIncludesAttempt()
{
    var fake = new FakeModbusDeviceClient();
    const string ipAddress = "192.168.100.1";
    fake.SetRegister(ipAddress, IpdsM1Registers.CurrentRegister, 100);
    fake.SetRegister(ipAddress, IpdsM1Registers.VoltageRegister, 22000);
    fake.SetRegister(ipAddress, IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.SetRegister(ipAddress, IpdsM1Registers.ControlResultRegister, 0);
    fake.AfterWrite = (ip, _, register, _) =>
    {
        if (ip == ipAddress && register == IpdsM1Registers.CloseRegister)
        {
            fake.QueueRead(ipAddress, IpdsM1Registers.BreakerStateRegister, 0b10);
            fake.QueueRead(ipAddress, IpdsM1Registers.BreakerStateRegister, 0b11);
        }
    };
    var logDirectory = Path.Combine(Path.GetTempPath(), $"modbus-second-confirm-{Guid.NewGuid():N}");
    var logPath = Path.Combine(logDirectory, "ignored.csv");
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System, TimeSpan.Zero),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System, TimeSpan.Zero)),
        new AppLogger(logPath));
    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await WaitUntilAsync(() => viewModel.Devices[0].OnlineState == DeviceOnlineState.Online, TimeSpan.FromSeconds(2));

    viewModel.CloseCommand.Execute(null);

    await WaitUntilAsync(
        () => File.Exists(TodaysOperationsPath(logPath)) && File.ReadAllText(TodaysOperationsPath(logPath)).Contains("第2次回读确认成功", StringComparison.Ordinal),
        TimeSpan.FromSeconds(3));
    viewModel.Dispose();
}

static async Task TestThirdConfirmationSuccessLogIncludesAttempt()
{
    var fake = new FakeModbusDeviceClient();
    const string ipAddress = "192.168.100.1";
    fake.SetRegister(ipAddress, IpdsM1Registers.CurrentRegister, 100);
    fake.SetRegister(ipAddress, IpdsM1Registers.VoltageRegister, 22000);
    fake.SetRegister(ipAddress, IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.SetRegister(ipAddress, IpdsM1Registers.ControlResultRegister, 0);
    fake.AfterWrite = (ip, _, register, _) =>
    {
        if (ip == ipAddress && register == IpdsM1Registers.CloseRegister)
        {
            fake.QueueRead(ipAddress, IpdsM1Registers.BreakerStateRegister, 0b10);
            fake.QueueRead(ipAddress, IpdsM1Registers.BreakerStateRegister, 0b10);
            fake.QueueRead(ipAddress, IpdsM1Registers.BreakerStateRegister, 0b11);
        }
    };
    var logDirectory = Path.Combine(Path.GetTempPath(), $"modbus-third-confirm-{Guid.NewGuid():N}");
    var logPath = Path.Combine(logDirectory, "ignored.csv");
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System, TimeSpan.Zero),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System, TimeSpan.Zero)),
        new AppLogger(logPath));
    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await WaitUntilAsync(() => viewModel.Devices[0].OnlineState == DeviceOnlineState.Online, TimeSpan.FromSeconds(2));

    viewModel.CloseCommand.Execute(null);

    await WaitUntilAsync(
        () => File.Exists(TodaysOperationsPath(logPath)) && File.ReadAllText(TodaysOperationsPath(logPath)).Contains("第3次回读确认成功", StringComparison.Ordinal),
        TimeSpan.FromSeconds(3));
    viewModel.Dispose();
}

static async Task TestCloseLogsEachDeviceCompletion()
{
    var fake = new FakeModbusDeviceClient();
    fake.SetRegister("192.168.100.1", IpdsM1Registers.BreakerStateRegister, 0b10);
    fake.SetRegister("192.168.100.2", IpdsM1Registers.BreakerStateRegister, 0b10);
    var logDirectory = Path.Combine(Path.GetTempPath(), $"modbus-close-log-{Guid.NewGuid():N}");
    var logPath = Path.Combine(logDirectory, "ignored.csv");
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System),
        new DeviceControlService(fake, TimeProvider.System),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System)),
        new AppLogger(logPath));
    viewModel.DeviceCountText = "2";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await WaitUntilAsync(() => viewModel.Devices.All(device => device.OnlineState == DeviceOnlineState.Online), TimeSpan.FromSeconds(2));

    viewModel.CloseCommand.Execute(null);
    await WaitUntilAsync(
        () => File.Exists(TodaysOperationsPath(logPath)) && File.ReadAllText(TodaysOperationsPath(logPath)).Contains("设备02｜合闸完成", StringComparison.Ordinal),
        TimeSpan.FromSeconds(3));

    var log = File.ReadAllText(TodaysOperationsPath(logPath));
    AssertTrue(log.Contains("设备01｜合闸完成", StringComparison.Ordinal));
    AssertTrue(log.Contains("设备02｜合闸完成", StringComparison.Ordinal));
    AssertTrue(log.Contains("40906=合闸", StringComparison.Ordinal));
    AssertTrue(log.Contains("40907=0（正常执行）", StringComparison.Ordinal));
    AssertTrue(log.Contains("结果=确认成功", StringComparison.Ordinal));
    AssertTrue(log.StartsWith(DateTimeOffset.Now.ToString("yyyy-MM-dd HH"), StringComparison.Ordinal));
}

static async Task TestRecoveryProbeReportsRecoveredDevice()
{
    var fake = new FakeModbusDeviceClient();
    const string ipAddress = "192.168.100.1";
    fake.OfflineIps.Add(ipAddress);
    fake.SetRegister(ipAddress, IpdsM1Registers.BreakerStateRegister, 0b11);
    var probe = new DeviceRecoveryProbe(fake, new DeviceCommunicationCoordinator(), TimeProvider.System, TimeSpan.FromMilliseconds(10));
    DeviceSnapshot? recovered = null;

    var probeTask = probe.ProbeUntilRecoveredAsync(1, ipAddress, 502, snapshot =>
    {
        recovered = snapshot;
        return Task.CompletedTask;
    }, CancellationToken.None);

    await Task.Delay(50);
    fake.OfflineIps.Remove(ipAddress);
    await WaitUntilAsync(() => recovered is not null, TimeSpan.FromSeconds(2));
    await probeTask;

    AssertEqual(DeviceOnlineState.Online, recovered!.OnlineState);
    AssertEqual(DeviceState.Closed, recovered.State);
    AssertTrue(fake.CountReads(IpdsM1Registers.BreakerStateRegister) >= 1);
}

static async Task TestRecoveryProbeLogsStartOnceAndRecoveryDetails()
{
    var fake = new FakeModbusDeviceClient();
    const string ipAddress = "192.168.100.1";
    var coordinator = new DeviceCommunicationCoordinator();
    fake.OfflineIps.Add(ipAddress);
    fake.SetRegister(ipAddress, IpdsM1Registers.BreakerStateRegister, 0b11);
    fake.SetRegister(ipAddress, IpdsM1Registers.ControlResultRegister, 0);
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System, coordinator),
        new DeviceControlService(fake, TimeProvider.System, coordinator: coordinator),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System, coordinator: coordinator)),
        new AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-recovery-log-{Guid.NewGuid():N}.csv")),
        recoveryProbe: new DeviceRecoveryProbe(fake, coordinator, TimeProvider.System, TimeSpan.FromMilliseconds(10)));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await WaitUntilAsync(() => viewModel.ImportantLogs.Count(entry => entry.Message.Contains("后台探测启动", StringComparison.Ordinal)) == 1, TimeSpan.FromSeconds(2));
    viewModel.PollOnceCommand.Execute(null);
    await Task.Delay(50);
    AssertEqual(1, viewModel.ImportantLogs.Count(entry => entry.Message.Contains("后台探测启动", StringComparison.Ordinal)));

    fake.OfflineIps.Remove(ipAddress);
    await WaitUntilAsync(
        () => viewModel.ImportantLogs.Any(entry => entry.Message.Contains("恢复在线｜来源=后台探测", StringComparison.Ordinal)),
        TimeSpan.FromSeconds(2));

    var recovery = viewModel.ImportantLogs.Single(entry => entry.Message.Contains("恢复在线｜来源=后台探测", StringComparison.Ordinal)).Message;
    AssertTrue(recovery.Contains("异常开始时间=", StringComparison.Ordinal));
    AssertTrue(recovery.Contains("探测次数=", StringComparison.Ordinal));
    AssertTrue(recovery.Contains("40906=合闸", StringComparison.Ordinal));
    AssertTrue(recovery.Contains("40907=0（正常执行）", StringComparison.Ordinal));
    AssertTrue(fake.CountReads(IpdsM1Registers.ControlResultRegister) >= 1);
    viewModel.Dispose();
}

static async Task TestApplyingConfigurationLogsVerifiedRangeOnce()
{
    var logPath = Path.Combine(Path.GetTempPath(), $"modbus-config-check-{Guid.NewGuid():N}.csv");
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(new FakeModbusDeviceClient(), TimeProvider.System),
        new DeviceControlService(new FakeModbusDeviceClient(), TimeProvider.System),
        new AutomationService(new DeviceControlService(new FakeModbusDeviceClient(), TimeProvider.System)),
        new AppLogger(logPath));

    viewModel.IpPrefixText = "192.168.100.100";
    viewModel.DeviceCountText = "14";
    viewModel.PortText = "502";
    viewModel.ApplySettingsCommand.Execute(null);

    await WaitUntilAsync(
        () => File.Exists(TodaysOperationsPath(logPath)) && File.ReadAllText(TodaysOperationsPath(logPath)).Contains("配置核对通过｜起始IP=192.168.100.100｜结束IP=192.168.100.113｜设备数量=14｜端口=502", StringComparison.Ordinal),
        TimeSpan.FromSeconds(2));
    AssertEqual(14, viewModel.Devices.Count);
    AssertEqual("192.168.100.100", viewModel.Devices[0].IpAddress);
    AssertEqual("192.168.100.113", viewModel.Devices[13].IpAddress);
}

static async Task TestRecoveryStartLogFollowsCommunicationErrorLog()
{
    var fake = new FakeModbusDeviceClient();
    const string ipAddress = "192.168.100.1";
    fake.OfflineIps.Add(ipAddress);
    var coordinator = new DeviceCommunicationCoordinator();
    var viewModel = new ModbusTool.ViewModels.MainViewModel(
        new DevicePoller(fake, TimeProvider.System, coordinator),
        new DeviceControlService(fake, TimeProvider.System, coordinator: coordinator),
        new AutomationService(new DeviceControlService(fake, TimeProvider.System, coordinator: coordinator)),
        new AppLogger(Path.Combine(Path.GetTempPath(), $"modbus-recovery-order-{Guid.NewGuid():N}.csv")),
        recoveryProbe: new DeviceRecoveryProbe(fake, coordinator, TimeProvider.System, TimeSpan.FromMilliseconds(10)));

    viewModel.DeviceCountText = "1";
    viewModel.ApplySettingsCommand.Execute(null);
    viewModel.PollOnceCommand.Execute(null);
    await WaitUntilAsync(() => viewModel.ImportantLogs.Count >= 2, TimeSpan.FromSeconds(2));

    var errorIndex = viewModel.ImportantLogs.ToList().FindIndex(entry => entry.Message.Contains("通信异常开始", StringComparison.Ordinal));
    var probeIndex = viewModel.ImportantLogs.ToList().FindIndex(entry => entry.Message.Contains("后台探测启动", StringComparison.Ordinal));
    AssertTrue(errorIndex >= 0);
    AssertTrue(probeIndex > errorIndex);
    viewModel.Dispose();
}

static async Task TestImportantExcelAppendsExistingRowsAndRotatesByDate()
{
    var logDirectory = Path.Combine(Path.GetTempPath(), $"modbus-log-rotate-{Guid.NewGuid():N}");
    var time = new FakeTimeProvider(DateTimeOffset.Parse("2026-07-09T23:59:50+08:00"));
    var logger = new ModbusTool.Infrastructure.Logging.AppLogger(logDirectory, time);

    await logger.WriteImportantAsync(time.GetLocalNow(), 1, "192.168.100.1", "第一条", "第一条", CancellationToken.None);

    var sameDayLogger = new ModbusTool.Infrastructure.Logging.AppLogger(logDirectory, time);
    await sameDayLogger.WriteImportantAsync(time.GetLocalNow(), 2, "192.168.100.2", "第二条", "第二条", CancellationToken.None);

    var firstDayPath = Path.Combine(logDirectory, "important-logs-2026-07-09.xlsx");
    AssertTrue(File.Exists(firstDayPath));
    AssertTrue(ReadTextFromXlsx(firstDayPath).Contains("第一条", StringComparison.Ordinal));
    AssertTrue(ReadTextFromXlsx(firstDayPath).Contains("第二条", StringComparison.Ordinal));

    time.SetUtcNow(DateTimeOffset.Parse("2026-07-10T00:00:10+08:00").ToUniversalTime());
    await sameDayLogger.WriteImportantAsync(time.GetLocalNow(), 3, "192.168.100.3", "第三条", "第三条", CancellationToken.None);

    var secondDayPath = Path.Combine(logDirectory, "important-logs-2026-07-10.xlsx");
    AssertTrue(File.Exists(secondDayPath));
    AssertTrue(ReadTextFromXlsx(firstDayPath).Contains("第一条", StringComparison.Ordinal));
    AssertFalse(ReadTextFromXlsx(firstDayPath).Contains("第三条", StringComparison.Ordinal));
    AssertTrue(ReadTextFromXlsx(secondDayPath).Contains("第三条", StringComparison.Ordinal));
}

static DeviceSnapshot Snapshot(string ip, DeviceState state, DeviceOnlineState online)
{
    return new DeviceSnapshot(1, ip, 220m, 10m, state, online, DateTimeOffset.Parse("2026-07-08T19:00:00+08:00"));
}

static DeviceSnapshot SnapshotWithId(int deviceId, string ip, DeviceState state, DeviceOnlineState online)
{
    return new DeviceSnapshot(deviceId, ip, 220m, 10m, state, online, DateTimeOffset.Parse("2026-07-08T19:00:00+08:00"));
}

static ushort ReadUInt16(byte[] buffer, int offset)
{
    return (ushort)((buffer[offset] << 8) | buffer[offset + 1]);
}

static T Single<T>(IReadOnlyList<T> items)
{
    if (items.Count != 1)
    {
        throw new InvalidOperationException($"Expected exactly one item, got {items.Count}.");
    }

    return items[0];
}

static void AssertEqual<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }
}

static void AssertTrue(bool value)
{
    if (!value)
    {
        throw new InvalidOperationException("Expected true.");
    }
}

static void AssertFalse(bool value)
{
    if (value)
    {
        throw new InvalidOperationException("Expected false.");
    }
}

static async Task AssertThrowsAsync<TException>(Func<Task> action)
    where TException : Exception
{
    try
    {
        await action();
    }
    catch (TException)
    {
        return;
    }

    throw new InvalidOperationException($"Expected exception {typeof(TException).Name}.");
}

static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
{
    var stopAt = DateTimeOffset.UtcNow + timeout;
    while (DateTimeOffset.UtcNow < stopAt)
    {
        if (condition())
        {
            return;
        }

        await Task.Delay(20);
    }

    throw new TimeoutException("Condition was not reached before timeout.");
}

static string ReadTextFromXlsx(string path)
{
    using var archive = ZipFile.OpenRead(path);
    var worksheet = archive.GetEntry("xl/worksheets/sheet1.xml") ?? throw new InvalidOperationException("Missing worksheet.");
    using var stream = worksheet.Open();
    using var reader = new StreamReader(stream);
    return reader.ReadToEnd();
}

static string TodaysOperationsPath(string legacyPath)
{
    return Path.Combine(
        Path.GetDirectoryName(legacyPath) ?? "",
        $"operations-{DateTimeOffset.Now:yyyy-MM-dd}.csv");
}

static string TodaysImportantExcelPath(string legacyPath)
{
    return Path.Combine(
        Path.GetDirectoryName(legacyPath) ?? "",
        $"important-logs-{DateTimeOffset.Now:yyyy-MM-dd}.xlsx");
}

internal sealed class FakeTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public FakeTimeProvider(DateTimeOffset now)
    {
        _utcNow = now.ToUniversalTime();
    }

    public override DateTimeOffset GetUtcNow()
    {
        return _utcNow;
    }

    public void SetUtcNow(DateTimeOffset utcNow)
    {
        _utcNow = utcNow.ToUniversalTime();
    }
}

internal sealed class FakeModbusDeviceClient : IModbusDeviceClient
{
    private readonly Dictionary<(string Ip, ushort Register), ushort> _registers = new();
    private readonly Dictionary<(string Ip, ushort Register), Queue<ushort>> _queuedReads = new();
    private readonly object _gate = new();

    public List<(string Ip, int Port, ushort Register)> Reads { get; } = new();

    public List<(string Ip, int Port, ushort Register, ushort Count)> BlockReads { get; } = new();

    public List<(string Ip, int Port, ushort Register, ushort Value)> Writes { get; } = new();

    public HashSet<string> OfflineIps { get; } = new();

    public HashSet<string> ProtocolErrorIps { get; } = new();

    public HashSet<(string Ip, ushort Register)> FailingReads { get; } = new();

    public Dictionary<(string Ip, ushort Register), int> FailingWriteAttempts { get; } = new();

    public Action<string, int, ushort, ushort>? AfterWrite { get; set; }

    public void SetRegister(string ipAddress, ushort register, ushort value)
    {
        lock (_gate)
        {
            _registers[(ipAddress, register)] = value;
        }
    }

    public void QueueRead(string ipAddress, ushort register, ushort value)
    {
        lock (_gate)
        {
            var key = (ipAddress, register);
            if (!_queuedReads.TryGetValue(key, out var values))
            {
                values = new Queue<ushort>();
                _queuedReads[key] = values;
            }

            values.Enqueue(value);
        }
    }

    public int CountReads(ushort register)
    {
        lock (_gate)
        {
            return Reads.Count(x => x.Register == register);
        }
    }

    public int CountBlockReads(ushort register, ushort count)
    {
        lock (_gate)
        {
            return BlockReads.Count(x => x.Register == register && x.Count == count);
        }
    }

    public Task<DeviceMeasurementReadResult> ReadMeasurementsAndStateAsync(
        string ipAddress,
        int port,
        CancellationToken cancellationToken)
    {
        if (OfflineIps.Contains(ipAddress))
        {
            throw new TimeoutException($"设备离线：{ipAddress}");
        }

        if (ProtocolErrorIps.Contains(ipAddress))
        {
            throw new InvalidDataException($"Modbus 响应无效：{ipAddress}");
        }

        lock (_gate)
        {
            BlockReads.Add((ipAddress, port, IpdsM1Registers.CurrentRegister, 2));
            Reads.Add((ipAddress, port, IpdsM1Registers.BreakerStateRegister));
            return Task.FromResult(new DeviceMeasurementReadResult(
                _registers.TryGetValue((ipAddress, IpdsM1Registers.CurrentRegister), out var current) ? current : (ushort)0,
                _registers.TryGetValue((ipAddress, IpdsM1Registers.VoltageRegister), out var voltage) ? voltage : (ushort)0,
                _registers.TryGetValue((ipAddress, IpdsM1Registers.BreakerStateRegister), out var state) ? state : (ushort)0));
        }
    }

    public Task<ushort> ReadHoldingRegisterAsync(string ipAddress, int port, ushort register, CancellationToken cancellationToken)
    {
        if (OfflineIps.Contains(ipAddress))
        {
            throw new TimeoutException($"设备离线：{ipAddress}");
        }

        if (FailingReads.Contains((ipAddress, register)))
        {
            throw new InvalidOperationException($"读取寄存器失败：{register}");
        }

        lock (_gate)
        {
            Reads.Add((ipAddress, port, register));
            if (_queuedReads.TryGetValue((ipAddress, register), out var values) && values.Count > 0)
            {
                return Task.FromResult(values.Dequeue());
            }

            return Task.FromResult(_registers.TryGetValue((ipAddress, register), out var value) ? value : (ushort)0);
        }
    }

    public Task WriteSingleRegisterAsync(string ipAddress, int port, ushort register, ushort value, CancellationToken cancellationToken)
    {
        if (OfflineIps.Contains(ipAddress))
        {
            throw new TimeoutException($"设备离线：{ipAddress}");
        }

        lock (_gate)
        {
            Writes.Add((ipAddress, port, register, value));
            AfterWrite?.Invoke(ipAddress, port, register, value);
            if (FailingWriteAttempts.TryGetValue((ipAddress, register), out var remaining) && remaining > 0)
            {
                FailingWriteAttempts[(ipAddress, register)] = remaining - 1;
                throw new InvalidOperationException($"Write register failed: {register}");
            }

            if (register == IpdsM1Registers.CloseRegister && value == IpdsM1Registers.CloseCommandValue)
            {
                _registers[(ipAddress, IpdsM1Registers.BreakerStateRegister)] = 0b11;
            }
            else if (register == IpdsM1Registers.OpenRegister && value == IpdsM1Registers.OpenCommandValue)
            {
                _registers[(ipAddress, IpdsM1Registers.BreakerStateRegister)] = 0b10;
            }
        }

        return Task.CompletedTask;
    }
}
