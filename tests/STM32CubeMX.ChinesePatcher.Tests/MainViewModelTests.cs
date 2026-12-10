using System.Diagnostics;
using STM32CubeMX.ChinesePatcher.Core.Abstractions;
using STM32CubeMX.ChinesePatcher.Core.Models;
using STM32CubeMX.ChinesePatcher.Core.Services;
using STM32CubeMX.ChinesePatcher.Services;
using STM32CubeMX.ChinesePatcher.Tests.Support;
using STM32CubeMX.ChinesePatcher.ViewModels;

namespace STM32CubeMX.ChinesePatcher.Tests;

[TestClass]
public sealed class MainViewModelTests
{
    [TestMethod]
    public async Task InitializeAndRefresh_KeepManualInstallationSeparateFromRunningAutomaticInstallation()
    {
        using var automatic = new TempCubeMxFixture();
        using var manual = new TempCubeMxFixture(pathSuffix: " 中文");
        manual.EnableStandalonePatch();
        var preferencePath = Path.Combine(automatic.RootPath, "settings", "selected-installation.txt");
        var environment = new FakeEnvironmentSource { Handler = _ => automatic.RootPath };
        var processes = new FakeProcessSource(new ProcessQueryResult(
            true, [new ProcessSnapshot("STM32CubeMX", automatic.Installation().ExecutablePath)]));

        var firstWindow = CreateViewModel(processes, environment: environment,
            preference: new InstallationPreference(preferencePath));
        await firstWindow.InitializeAsync();
        Assert.AreEqual(automatic.RootPath, firstWindow.PathDisplay);
        Assert.AreEqual("运行中", firstWindow.RunningValue);
        Assert.AreEqual("未汉化", firstWindow.LocalizationValue);

        await firstWindow.SelectManualPathAsync(manual.RootPath);
        var reopened = CreateViewModel(processes, environment: environment,
            preference: new InstallationPreference(preferencePath));
        await reopened.InitializeAsync();
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        reopened.RefreshCommand.CanExecuteChanged += (_, _) =>
        {
            if (reopened.RefreshCommand.CanExecute(null))
            {
                refreshed.TrySetResult();
            }
        };
        reopened.RefreshCommand.Execute(null);
        await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.AreEqual(manual.RootPath, reopened.PathDisplay);
        Assert.AreEqual("未运行", reopened.RunningValue);
        Assert.AreEqual("已汉化 · 可迁移", reopened.LocalizationValue);
        Assert.IsTrue(reopened.ApplyCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task InitializeAsync_MissingRememberedDirectoryFallsBackToAutoDetection()
    {
        using var automatic = new TempCubeMxFixture();
        var preference = new InstallationPreference(Path.Combine(automatic.RootPath, "selected-installation.txt"));
        preference.Save(Path.Combine(automatic.RootPath, "removed-installation"));
        var viewModel = CreateViewModel(StoppedProcessSource(), preference: preference,
            environment: new FakeEnvironmentSource { Handler = _ => automatic.RootPath });

        await viewModel.InitializeAsync();

        Assert.AreEqual(automatic.RootPath, viewModel.PathDisplay);
        Assert.AreEqual("自动 · 环境变量", viewModel.DetectionSourceText);
    }

    [TestMethod]
    public async Task RefreshSelectedStatusAsync_RefreshesLocalizationEvenWhenProcessStateIsUnchanged()
    {
        using var install = new TempCubeMxFixture();
        var viewModel = CreateViewModel(StoppedProcessSource());
        await viewModel.SelectManualPathAsync(install.RootPath);

        install.EnableStandalonePatch();
        await viewModel.RefreshSelectedStatusAsync();

        Assert.AreEqual("已汉化 · 可迁移", viewModel.LocalizationValue);
        Assert.AreEqual("迁移汉化", viewModel.ApplyButtonText);
        Assert.IsTrue(viewModel.ApplyCommand.CanExecute(null));
        Assert.IsFalse(viewModel.LaunchCommand.CanExecute(null));
        Assert.IsFalse(viewModel.RollbackCommand.CanExecute(null));

        File.WriteAllText(install.IniPath, "-Dfile.encoding=UTF8\n");
        await viewModel.RefreshSelectedStatusAsync();

        Assert.AreEqual("未汉化", viewModel.LocalizationValue);
        Assert.AreEqual(install.RootPath, viewModel.PathDisplay);
    }

    [TestMethod]
    public async Task ApplyAndRollback_KeepTheInstallationSelectedBeforeOperation()
    {
        using var install = new TempCubeMxFixture();
        using var other = new TempCubeMxFixture();
        var path = install.RootPath;
        var viewModel = CreateViewModel(StoppedProcessSource(), environment: new FakeEnvironmentSource
        {
            Handler = _ => path
        });
        await viewModel.InitializeAsync();
        var source = viewModel.DetectionSourceText;
        path = other.RootPath;

        await ExecutePatchAsync(viewModel, viewModel.ApplyCommand);

        Assert.AreEqual(install.RootPath, viewModel.PathDisplay);
        Assert.AreEqual(source, viewModel.DetectionSourceText);
        Assert.AreEqual("已汉化", viewModel.LocalizationValue);
        Assert.IsTrue(viewModel.LaunchCommand.CanExecute(null));

        await ExecutePatchAsync(viewModel, viewModel.RollbackCommand);

        Assert.AreEqual(install.RootPath, viewModel.PathDisplay);
        Assert.AreEqual("未汉化", viewModel.LocalizationValue);
        Assert.IsFalse(File.Exists(PatcherPaths.AgentPath(other.RootPath)));
    }

    private static async Task ExecutePatchAsync(MainViewModel viewModel, AsyncRelayCommand command)
    {
        Assert.IsTrue(command.CanExecute(null));
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
        {
            if (args.PropertyName == nameof(MainViewModel.IsProgressVisible) && !viewModel.IsProgressVisible)
            {
                completed.TrySetResult();
            }
        }

        viewModel.PropertyChanged += OnChanged;
        try
        {
            command.Execute(null);
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            viewModel.PropertyChanged -= OnChanged;
        }
    }
    [TestMethod]
    public async Task RefreshRunningStateAsync_ReenablesApplyAfterCubeMxStops()
    {
        using var install = new TempCubeMxFixture();
        install.WriteExpectedPayload(new FakePayloadProvider());
        File.AppendAllText(
            install.IniPath,
            PatcherPaths.AgentLine(install.RootPath) + Environment.NewLine);
        var processSource = new MutableProcessSource
        {
            Handler = () => new ProcessQueryResult(
                true,
                [new ProcessSnapshot("STM32CubeMX", install.Installation().ExecutablePath)])
        };
        var viewModel = CreateViewModel(processSource);
        await viewModel.SelectManualPathAsync(install.RootPath);

        Assert.IsFalse(viewModel.ApplyCommand.CanExecute(null));
        Assert.IsFalse(viewModel.RollbackCommand.CanExecute(null));
        Assert.IsTrue(viewModel.NeedsRunningStateRefresh);

        processSource.Handler = () => new ProcessQueryResult(true, []);
        await viewModel.RefreshRunningStateAsync();

        Assert.IsTrue(viewModel.ApplyCommand.CanExecute(null));
        Assert.IsTrue(viewModel.RollbackCommand.CanExecute(null));
        Assert.IsFalse(viewModel.NeedsRunningStateRefresh);
        Assert.AreEqual("未运行", viewModel.RunningValue);
        Assert.IsTrue(viewModel.Logs.Any(entry => entry.Message.Contains("可以继续操作", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task InitialUnknownState_DoesNotStartContinuousMonitoring()
    {
        using var install = new TempCubeMxFixture();
        var processSource = new MutableProcessSource
        {
            Handler = () => new ProcessQueryResult(false, [], "access denied")
        };
        var viewModel = CreateViewModel(processSource);

        await viewModel.SelectManualPathAsync(install.RootPath);

        Assert.IsFalse(viewModel.ApplyCommand.CanExecute(null));
        Assert.IsFalse(viewModel.NeedsRunningStateRefresh);
        Assert.AreEqual("未知", viewModel.RunningValue);
    }

    [TestMethod]
    public async Task RefreshRunningStateAsync_DoesNotQueryBeforeInstallationIsDetected()
    {
        var processSource = new MutableProcessSource
        {
            Handler = () => throw new InvalidOperationException("不应读取进程")
        };
        var viewModel = CreateViewModel(processSource);

        await viewModel.RefreshRunningStateAsync();

        Assert.AreEqual(0, processSource.ReadCount);
        Assert.IsFalse(viewModel.ApplyCommand.CanExecute(null));
    }

    [TestMethod]
    public async Task RefreshRunningStateAsync_ContinuesMonitoringAfterTransientQueryFailure()
    {
        using var install = new TempCubeMxFixture();
        var processSource = new MutableProcessSource
        {
            Handler = () => new ProcessQueryResult(
                true,
                [new ProcessSnapshot("STM32CubeMX", install.Installation().ExecutablePath)])
        };
        var viewModel = CreateViewModel(processSource);
        await viewModel.SelectManualPathAsync(install.RootPath);

        processSource.Handler = () => new ProcessQueryResult(false, [], "access denied");
        await viewModel.RefreshRunningStateAsync();

        Assert.IsFalse(viewModel.ApplyCommand.CanExecute(null));
        Assert.IsTrue(viewModel.NeedsRunningStateRefresh);
        Assert.AreEqual("未知", viewModel.RunningValue);
        StringAssert.Contains(viewModel.StatusMessage, "无法确认 STM32CubeMX");

        processSource.Handler = () => new ProcessQueryResult(true, []);
        await viewModel.RefreshRunningStateAsync();

        Assert.IsTrue(viewModel.ApplyCommand.CanExecute(null));
        Assert.IsFalse(viewModel.NeedsRunningStateRefresh);
    }

    [TestMethod]
    public async Task CompatibleWithoutPatch_CanApplyButCannotLaunch()
    {
        using var install = new TempCubeMxFixture();
        var viewModel = CreateViewModel(StoppedProcessSource(),
            _ => Assert.Fail("不能启动未启用汉化的安装。"));
        await viewModel.SelectManualPathAsync(install.RootPath);

        Assert.AreEqual("JRE 21.0.10 · 兼容性检查通过", viewModel.VersionDetail);
        Assert.AreEqual("未汉化", viewModel.LocalizationValue);
        Assert.AreEqual("应用汉化", viewModel.ApplyButtonText);
        Assert.IsTrue(viewModel.ApplyCommand.CanExecute(null));
        Assert.IsFalse(viewModel.LaunchCommand.CanExecute(null));
        await viewModel.LaunchAsync();
    }

    [TestMethod]
    public async Task LaunchAsync_UsesNativeExecutableAndLeavesPatchFilesUnchanged()
    {
        using var install = new TempCubeMxFixture(pathSuffix: " 路径带空格");
        EnablePatch(install);
        var files = new[]
        {
            install.IniPath, PatcherPaths.AgentPath(install.RootPath), PatcherPaths.DictionaryPath(install.RootPath)
        };
        var originalBytes = files.Select(File.ReadAllBytes).ToArray();
        var processSource = StoppedProcessSource();
        var launchCount = 0;
        var viewModel = CreateViewModel(processSource, info =>
        {
            launchCount++;
            Assert.AreEqual(install.Installation().ExecutablePath, info.FileName);
            Assert.AreEqual(install.RootPath, info.WorkingDirectory);
            Assert.IsFalse(info.UseShellExecute);
            Assert.IsEmpty(info.Arguments);
            Assert.IsEmpty(info.ArgumentList);
            processSource.Handler = () => new ProcessQueryResult(
                true, [new ProcessSnapshot("STM32CubeMX", info.FileName)]);
        });
        await viewModel.SelectManualPathAsync(install.RootPath);

        Assert.IsTrue(viewModel.LaunchCommand.CanExecute(null));
        await viewModel.LaunchAsync();
        Assert.AreEqual(1, launchCount);
        Assert.AreEqual("运行中", viewModel.RunningValue);
        Assert.IsFalse(viewModel.LaunchCommand.CanExecute(null));
        Assert.IsFalse(viewModel.ApplyCommand.CanExecute(null));
        Assert.IsFalse(viewModel.RollbackCommand.CanExecute(null));
        Assert.IsTrue(viewModel.NeedsRunningStateRefresh);
        for (var index = 0; index < files.Length; index++)
        {
            CollectionAssert.AreEqual(originalBytes[index], File.ReadAllBytes(files[index]));
        }

        processSource.Handler = () => new ProcessQueryResult(true, []);
        await viewModel.RefreshRunningStateAsync();
        Assert.IsTrue(viewModel.LaunchCommand.CanExecute(null));
        Assert.IsTrue(viewModel.RollbackCommand.CanExecute(null));
    }

    [TestMethod]
    [DataRow("6.18.0-RC9", "21.0.10")]
    [DataRow("6.18.0-RC3", "17.0.10")]
    public async Task IncompatibleWithManagedPatch_CanRollbackButCannotLaunch(string version, string javaVersion)
    {
        using var install = new TempCubeMxFixture();
        EnablePatch(install);
        var viewModel = CreateViewModel(StoppedProcessSource(), versions: new FakeVersionSource
        {
            ProductVersion = version,
            JavaVersion = javaVersion
        });
        await viewModel.SelectManualPathAsync(install.RootPath);

        StringAssert.Contains(viewModel.VersionDetail, "未验证");
        Assert.IsFalse(viewModel.ApplyCommand.CanExecute(null));
        Assert.IsFalse(viewModel.LaunchCommand.CanExecute(null));
        Assert.IsTrue(viewModel.RollbackCommand.CanExecute(null));
    }

    [TestMethod]
    [DataRow("运行中")]
    [DataRow("未知")]
    [DataRow("配置异常")]
    [DataRow("需要更新")]
    [DataRow("文件冲突")]
    public async Task LaunchAsync_RechecksStateBeforeStarting(string blockedState)
    {
        using var install = new TempCubeMxFixture();
        EnablePatch(install);
        var processSource = StoppedProcessSource();
        var launchCount = 0;
        var viewModel = CreateViewModel(processSource, _ => launchCount++);
        await viewModel.SelectManualPathAsync(install.RootPath);
        Assert.IsTrue(viewModel.LaunchCommand.CanExecute(null));

        switch (blockedState)
        {
            case "运行中":
                processSource.Handler = () => new ProcessQueryResult(
                    true, [new ProcessSnapshot("STM32CubeMX", install.Installation().ExecutablePath)]);
                break;
            case "未知":
                processSource.Handler = () => new ProcessQueryResult(false, [], "access denied");
                break;
            case "配置异常":
                File.Delete(PatcherPaths.AgentPath(install.RootPath));
                break;
            case "需要更新":
                File.WriteAllText(PatcherPaths.AgentPath(install.RootPath), "old patch");
                break;
            case "文件冲突":
                File.WriteAllText(install.IniPath, "-Dfile.encoding=UTF8\n");
                File.WriteAllText(PatcherPaths.AgentPath(install.RootPath), "unmanaged file");
                break;
        }

        await viewModel.LaunchAsync();

        Assert.AreEqual(0, launchCount);
        Assert.IsFalse(viewModel.LaunchCommand.CanExecute(null));
        Assert.IsTrue(blockedState == viewModel.RunningValue || blockedState == viewModel.LocalizationValue);
    }

    [TestMethod]
    public async Task LaunchAsync_ProcessStartFailureOffersNativeEntryAndDoesNotRollback()
    {
        using var install = new TempCubeMxFixture();
        EnablePatch(install);
        var ini = File.ReadAllBytes(install.IniPath);
        var viewModel = CreateViewModel(StoppedProcessSource(),
            _ => throw new InvalidOperationException("启动程序不可用"));
        await viewModel.SelectManualPathAsync(install.RootPath);

        await viewModel.LaunchAsync();

        Assert.IsFalse(viewModel.IsBusy);
        StringAssert.Contains(viewModel.StatusMessage, "CubeMX 原有启动方式");
        CollectionAssert.AreEqual(ini, File.ReadAllBytes(install.IniPath));
        await viewModel.RefreshRunningStateAsync();
        Assert.IsTrue(viewModel.LaunchCommand.CanExecute(null));
    }

    private static void EnablePatch(TempCubeMxFixture install)
    {
        install.WriteExpectedPayload(new FakePayloadProvider());
        File.AppendAllText(install.IniPath, PatcherPaths.AgentLine(install.RootPath) + Environment.NewLine);
    }

    private static MutableProcessSource StoppedProcessSource() => new()
    {
        Handler = () => new ProcessQueryResult(true, [])
    };

    private static MainViewModel CreateViewModel(
        IProcessSource processSource,
        Action<ProcessStartInfo>? startProcess = null,
        FakeVersionSource? versions = null,
        FakeEnvironmentSource? environment = null,
        InstallationPreference? preference = null)
    {
        var payloadProvider = new FakePayloadProvider();
        var processStateService = new ProcessStateService(processSource);
        var stateInspector = new PatchStateInspector(payloadProvider);
        var patchService = new PatchService(
            payloadProvider,
            processStateService,
            stateInspector,
            new FixedClock(new DateTimeOffset(2026, 8, 10, 0, 0, 0, TimeSpan.Zero)));
        return new MainViewModel(
            new InstallationDetector(
                environment ?? new FakeEnvironmentSource(),
                new FakeRegistrySource(),
                versions ?? new FakeVersionSource { ProductVersion = "6.18.0-RC3" },
                []),
            processStateService,
            stateInspector,
            new OperationCoordinator(patchService),
            startProcess,
            preference);
    }

    private sealed class MutableProcessSource : IProcessSource
    {
        public required Func<ProcessQueryResult> Handler { get; set; }

        public int ReadCount { get; private set; }

        public ProcessQueryResult ReadProcesses()
        {
            ReadCount++;
            return Handler();
        }
    }
}
