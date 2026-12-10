using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using STM32CubeMX.ChinesePatcher.Core.Models;
using STM32CubeMX.ChinesePatcher.Core.Services;
using STM32CubeMX.ChinesePatcher.Services;

namespace STM32CubeMX.ChinesePatcher.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly InstallationDetector _installationDetector;
    private readonly ProcessStateService _processStateService;
    private readonly PatchStateInspector _stateInspector;
    private readonly OperationCoordinator _operationCoordinator;
    private readonly Action<ProcessStartInfo> _startProcess;
    private readonly InstallationPreference? _installationPreference;
    private CubeMxInstallation? _installation;
    private long _refreshSequence;
    private string _pathDisplay = "正在自动检测...";
    private string _detectionSourceText = "自动检测";
    private string _cubeVersion = "--";
    private string _versionDetail = "等待检测";
    private string _runningValue = "--";
    private string _runningDetail = "等待检测";
    private string _runningAccent = "#6B7280";
    private string _runningSurface = "#F3F4F6";
    private string _runningIcon = "\uE783";
    private string _localizationValue = "--";
    private string _localizationDetail = "等待检测";
    private string _localizationAccent = "#6B7280";
    private string _localizationSurface = "#F3F4F6";
    private string _localizationIcon = "\uE783";
    private string _statusMessage = "正在读取本机 STM32CubeMX 状态";
    private string _statusAccent = "#1677A6";
    private bool _isBusy;
    private bool _isProgressVisible;
    private bool _isWaitingForCubeMxExit;
    private int _progressValue;
    private string _progressText = string.Empty;
    private RunningState _runningState = RunningState.Unknown;
    private PatchInspection _inspection = new(
        LocalizationState.NotInstalled,
        "尚未检测。",
        false,
        false);

    public MainViewModel(
        InstallationDetector installationDetector,
        ProcessStateService processStateService,
        PatchStateInspector stateInspector,
        OperationCoordinator operationCoordinator,
        Action<ProcessStartInfo>? startProcess = null,
        InstallationPreference? installationPreference = null)
    {
        _installationDetector = installationDetector;
        _processStateService = processStateService;
        _stateInspector = stateInspector;
        _operationCoordinator = operationCoordinator;
        _startProcess = startProcess ?? StartProcess;
        _installationPreference = installationPreference;

        RefreshCommand = new AsyncRelayCommand(RefreshDirectoryAsync, () => !IsBusy);
        ApplyCommand = new AsyncRelayCommand(
            () => PerformAsync(PatchOperation.Apply),
            CanApply);
        LaunchCommand = new AsyncRelayCommand(LaunchAsync, CanLaunch);
        RollbackCommand = new AsyncRelayCommand(
            () => PerformAsync(PatchOperation.Rollback),
            CanRollback);
    }

    public AsyncRelayCommand RefreshCommand { get; }

    public AsyncRelayCommand ApplyCommand { get; }

    public AsyncRelayCommand LaunchCommand { get; }

    public AsyncRelayCommand RollbackCommand { get; }

    public ObservableCollection<LogEntryViewModel> Logs { get; } = [];

    public string AppVersion =>
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0";

    public string PathDisplay
    {
        get => _pathDisplay;
        private set => SetProperty(ref _pathDisplay, value);
    }

    public string DetectionSourceText
    {
        get => _detectionSourceText;
        private set => SetProperty(ref _detectionSourceText, value);
    }

    public string CubeVersion
    {
        get => _cubeVersion;
        private set => SetProperty(ref _cubeVersion, value);
    }

    public string VersionDetail
    {
        get => _versionDetail;
        private set => SetProperty(ref _versionDetail, value);
    }

    public string RunningValue
    {
        get => _runningValue;
        private set => SetProperty(ref _runningValue, value);
    }

    public string RunningDetail
    {
        get => _runningDetail;
        private set => SetProperty(ref _runningDetail, value);
    }

    public string RunningAccent
    {
        get => _runningAccent;
        private set => SetProperty(ref _runningAccent, value);
    }

    public string RunningSurface
    {
        get => _runningSurface;
        private set => SetProperty(ref _runningSurface, value);
    }

    public string RunningIcon
    {
        get => _runningIcon;
        private set => SetProperty(ref _runningIcon, value);
    }

    public string LocalizationValue
    {
        get => _localizationValue;
        private set => SetProperty(ref _localizationValue, value);
    }

    public string LocalizationDetail
    {
        get => _localizationDetail;
        private set => SetProperty(ref _localizationDetail, value);
    }

    public string LocalizationAccent
    {
        get => _localizationAccent;
        private set => SetProperty(ref _localizationAccent, value);
    }

    public string LocalizationSurface
    {
        get => _localizationSurface;
        private set => SetProperty(ref _localizationSurface, value);
    }

    public string LocalizationIcon
    {
        get => _localizationIcon;
        private set => SetProperty(ref _localizationIcon, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string StatusAccent
    {
        get => _statusAccent;
        private set => SetProperty(ref _statusAccent, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanBrowse));
                RaiseCommandStates();
            }
        }
    }

    public bool CanBrowse => !IsBusy;

    public bool NeedsRunningStateRefresh =>
        !IsBusy
        && _installation is not null
        && _isWaitingForCubeMxExit;

    public bool IsProgressVisible
    {
        get => _isProgressVisible;
        private set => SetProperty(ref _isProgressVisible, value);
    }

    public int ProgressValue
    {
        get => _progressValue;
        private set => SetProperty(ref _progressValue, value);
    }

    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    public string ApplyButtonText => _inspection.State switch
    {
        LocalizationState.Installed => "重新汉化",
        LocalizationState.NeedsUpdate => "更新汉化",
        LocalizationState.LegacyInstalled => "迁移汉化",
        _ => "应用汉化"
    };

    public Task InitializeAsync() => RefreshStatusAsync(
        _installationPreference?.Read(), fallBackToAutomatic: true);

    public Task SelectManualPathAsync(string path) => RefreshStatusAsync(path, rememberSelection: true);

    public Task RefreshSelectedStatusAsync() => RefreshRunningStateAsync(refreshLocalization: true);

    public async Task RefreshRunningStateAsync(bool refreshLocalization = false)
    {
        var installation = _installation;
        if (IsBusy || installation is null)
        {
            return;
        }

        var refreshSequence = Volatile.Read(ref _refreshSequence);
        var previousState = _runningState;
        IsBusy = true;
        try
        {
            var (runningState, inspection) = await Task.Run(() =>
            {
                var running = _processStateService.GetState(installation);
                var checkLocalization = refreshLocalization
                    || (previousState != RunningState.Stopped && running == RunningState.Stopped);
                return (running, checkLocalization ? _stateInspector.Inspect(installation) : null);
            });
            if (refreshSequence != Volatile.Read(ref _refreshSequence)
                || !ReferenceEquals(installation, _installation))
            {
                return;
            }

            _runningState = runningState;
            _isWaitingForCubeMxExit = runningState switch
            {
                RunningState.Running => true,
                RunningState.Stopped => false,
                _ => _isWaitingForCubeMxExit
            };
            if (runningState != previousState || (inspection is not null && inspection != _inspection))
            {
                _inspection = inspection ?? _inspection;
                UpdateDisplay();
                if (previousState == RunningState.Running && runningState == RunningState.Stopped)
                {
                    AddLog("INFO", "已检测到 STM32CubeMX 关闭，可以继续操作。");
                }
            }
        }
        catch (Exception exception)
        {
            AppLog.Write("ERROR", exception.Message);
            if (refreshSequence == Volatile.Read(ref _refreshSequence)
                && ReferenceEquals(installation, _installation))
            {
                _runningState = RunningState.Unknown;
                UpdateDisplay();
                AddLog("ERROR", $"刷新运行状态失败：{exception.Message}");
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LaunchAsync()
    {
        if (!CanLaunch())
        {
            return;
        }

        var installation = _installation!;
        var launchRequested = false;
        IsBusy = true;
        StatusMessage = "正在检查汉化启动条件";
        StatusAccent = "#1677A6";

        try
        {
            var detection = await Task.Run(() => _installationDetector.DetectManualPath(installation.RootPath));
            if (detection.Installation is not { } detected)
            {
                SetNotDetected("所选安装目录已不可用，请重新检测后再启动。");
                AddLog("WARN", StatusMessage);
                return;
            }

            var current = detected with { Source = installation.Source };
            var status = await Task.Run(() => (
                Inspection: _stateInspector.Inspect(current),
                Running: _processStateService.GetState(current)));
            _installation = current;
            _inspection = status.Inspection;
            _runningState = status.Running;
            _isWaitingForCubeMxExit = _runningState == RunningState.Running;
            UpdateDisplay();
            if (!IsLaunchReady())
            {
                AddLog("WARN", $"已取消启动：{StatusMessage}");
                return;
            }

            StatusMessage = "正在启动 STM32CubeMX…";
            StatusAccent = "#1677A6";
            _startProcess(new ProcessStartInfo(current.ExecutablePath)
            {
                WorkingDirectory = current.RootPath,
                UseShellExecute = false
            });
            launchRequested = true;
            AddLog("INFO", "已调用 STM32CubeMX 原启动程序，未修改启动配置。");

            _runningState = await Task.Run(() => _processStateService.GetState(current));
            if (_runningState == RunningState.Stopped)
            {
                // Allow time for the native launcher to hand off to the bundled JRE.
                await Task.Delay(TimeSpan.FromSeconds(2));
                _runningState = await Task.Run(() => _processStateService.GetState(current));
            }

            _isWaitingForCubeMxExit = _runningState != RunningState.Stopped;
            UpdateDisplay();
            if (_runningState == RunningState.Stopped)
            {
                StatusMessage = "未检测到 CubeMX 已启动，也可直接运行安装目录中的 STM32CubeMX.exe。";
                StatusAccent = "#A96000";
                AddLog("WARN", StatusMessage);
            }
        }
        catch (Exception exception)
        {
            AppLog.Write("ERROR", exception.Message);
            _runningState = RunningState.Unknown;
            _isWaitingForCubeMxExit = launchRequested;
            UpdateDisplay();
            StatusMessage = launchRequested
                ? "已调用 CubeMX 原启动程序，但无法确认是否已启动。"
                : $"启动失败：{exception.Message}。也可使用 CubeMX 原有启动方式。";
            StatusAccent = "#B42318";
            AddLog("ERROR", $"{StatusMessage}（{exception.Message}）");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static void StartProcess(ProcessStartInfo startInfo)
    {
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("系统未返回 CubeMX 进程");
    }

    private Task RefreshDirectoryAsync() => _installation is { } selected
        ? RefreshStatusAsync(selected.RootPath, selected.Source)
        : RefreshStatusAsync();

    private async Task RefreshStatusAsync(
        string? rootPath = null,
        DetectionSource source = DetectionSource.Manual,
        bool rememberSelection = false,
        bool fallBackToAutomatic = false)
    {
        var sequence = Interlocked.Increment(ref _refreshSequence);
        IsBusy = true;
        StatusMessage = rootPath is null ? "正在自动检测安装信息" : "正在验证所选目录";
        StatusAccent = "#1677A6";

        try
        {
            var result = await Task.Run(() =>
            {
                if (rootPath is null)
                {
                    return _installationDetector.Detect();
                }

                var selected = _installationDetector.DetectManualPath(rootPath);
                if (selected.Installation is { } found)
                {
                    return selected with { Installation = found with { Source = source } };
                }

                return fallBackToAutomatic ? _installationDetector.Detect() : selected;
            });
            if (sequence != _refreshSequence)
            {
                return;
            }

            if (!result.Found)
            {
                SetNotDetected(result.Warnings.LastOrDefault() ?? "未检测到 STM32CubeMX 安装目录。");
                AddLog("WARN", "未检测到有效安装目录，可点击浏览手动选择。");
                return;
            }

            var installation = result.Installation!;
            var status = await Task.Run(() => (
                Running: _processStateService.GetState(installation),
                Inspection: _stateInspector.Inspect(installation)));
            if (sequence != _refreshSequence)
            {
                return;
            }

            _installation = installation;
            _runningState = status.Running;
            _isWaitingForCubeMxExit = status.Running == RunningState.Running;
            _inspection = status.Inspection;
            if (rememberSelection)
            {
                _installationPreference?.Save(installation.RootPath);
            }
            UpdateDisplay();
            AddLog("INFO", $"已检测到 STM32CubeMX {installation.Version}。");
        }
        catch (Exception exception)
        {
            AppLog.Write("ERROR", exception.Message);
            SetNotDetected($"检测失败：{exception.Message}");
            AddLog("ERROR", $"检测失败：{exception.Message}");
        }
        finally
        {
            if (sequence == _refreshSequence)
            {
                IsBusy = false;
            }
        }
    }

    private async Task PerformAsync(PatchOperation operation)
    {
        var installation = _installation;
        if (installation is null)
        {
            StatusMessage = "请先选择有效的 STM32CubeMX 安装目录";
            StatusAccent = "#B42318";
            return;
        }

        IsBusy = true;
        IsProgressVisible = true;
        ProgressValue = 0;
        ProgressText = operation == PatchOperation.Apply ? "准备汉化" : "准备回退";
        var progress = new Progress<OperationProgress>(value =>
        {
            ProgressValue = value.Percentage;
            ProgressText = value.Message;
        });

        try
        {
            var result = await _operationCoordinator.ExecuteAsync(
                operation,
                installation,
                progress);
            StatusMessage = result.Message;
            StatusAccent = result.Succeeded ? "#1C7C54" : "#B42318";
            AddLog(result.Succeeded ? "OK" : "ERROR", $"{result.Message} 目录：{installation.RootPath}");
            foreach (var detail in result.Details)
            {
                AddLog("INFO", detail);
            }
        }
        catch (Exception exception)
        {
            AppLog.Write("ERROR", exception.Message);
            StatusMessage = exception.Message;
            StatusAccent = "#B42318";
            AddLog("ERROR", exception.Message);
        }
        finally
        {
            ProgressValue = 100;
            await RefreshStatusAsync(installation.RootPath, installation.Source);
            IsProgressVisible = false;
        }
    }

    private void UpdateDisplay()
    {
        var installation = _installation!;
        var compatibilityError = CubeMxCompatibility.GetApplyBlockReason(installation);
        PathDisplay = installation.RootPath;
        DetectionSourceText = SourceToText(installation.Source);
        CubeVersion = installation.Version;
        VersionDetail = compatibilityError is null
            ? $"JRE {installation.JavaVersion} · 兼容性检查通过"
            : $"JRE {installation.JavaVersion} · 未验证";

        (RunningValue, RunningDetail, RunningAccent, RunningSurface) = _runningState switch
        {
            RunningState.Running => ("运行中", "所选目录的 CubeMX 正在运行", "#B42318", "#FFF1F0"),
            RunningState.Stopped => ("未运行", "所选目录未检测到 CubeMX 进程", "#1C7C54", "#ECF8F1"),
            _ => ("未知", "无法读取完整进程信息", "#A96000", "#FFF7E6")
        };
        RunningIcon = _runningState switch
        {
            RunningState.Stopped => "\uE73E",
            RunningState.Running => "\uE769",
            _ => "\uE783"
        };

        (LocalizationValue, LocalizationAccent, LocalizationSurface) = _inspection.State switch
        {
            LocalizationState.Installed => ("已汉化", "#1C7C54", "#ECF8F1"),
            LocalizationState.NotInstalled => ("未汉化", "#52606D", "#F2F5F7"),
            LocalizationState.NeedsUpdate => ("需要更新", "#A96000", "#FFF7E6"),
            LocalizationState.LegacyInstalled => ("已汉化 · 可迁移", "#A96000", "#FFF7E6"),
            LocalizationState.Damaged => ("配置异常", "#B42318", "#FFF1F0"),
            LocalizationState.Conflict => ("文件冲突", "#B42318", "#FFF1F0"),
            _ => ("未知", "#52606D", "#F2F5F7")
        };
        LocalizationDetail = _inspection.Message;
        LocalizationIcon = _inspection.State switch
        {
            LocalizationState.Installed => "\uE73E",
            LocalizationState.NotInstalled => "\uE711",
            LocalizationState.NeedsUpdate or LocalizationState.LegacyInstalled => "\uE895",
            _ => "\uE783"
        };

        if (_runningState == RunningState.Running)
        {
            StatusMessage = "所选目录的 STM32CubeMX 正在运行，请关闭后再操作";
            StatusAccent = "#B42318";
        }
        else if (_runningState == RunningState.Unknown)
        {
            StatusMessage = "无法确认 STM32CubeMX 的运行状态，请确认软件已关闭后重新检测";
            StatusAccent = "#A96000";
        }
        else if (_inspection.State == LocalizationState.Conflict)
        {
            StatusMessage = _inspection.Message;
            StatusAccent = "#B42318";
        }
        else if (compatibilityError is not null)
        {
            StatusMessage = compatibilityError;
            StatusAccent = "#B42318";
        }
        else
        {
            StatusMessage = _inspection.Message;
            StatusAccent = _inspection.State == LocalizationState.Installed ? "#1C7C54" : "#1677A6";
        }

        OnPropertyChanged(nameof(ApplyButtonText));
        RaiseCommandStates();
    }

    private void SetNotDetected(string reason)
    {
        _installation = null;
        _runningState = RunningState.Unknown;
        _isWaitingForCubeMxExit = false;
        _inspection = new PatchInspection(LocalizationState.NotInstalled, "尚未检测。", false, false);
        PathDisplay = "未检测到安装目录";
        DetectionSourceText = "请手动选择";
        CubeVersion = "未检测到";
        VersionDetail = "--";
        RunningValue = "未知";
        RunningDetail = "等待有效安装目录";
        RunningAccent = "#6B7280";
        RunningSurface = "#F3F4F6";
        RunningIcon = "\uE783";
        LocalizationValue = "未知";
        LocalizationDetail = "等待有效安装目录";
        LocalizationAccent = "#6B7280";
        LocalizationSurface = "#F3F4F6";
        LocalizationIcon = "\uE783";
        StatusMessage = reason;
        StatusAccent = "#A96000";
        OnPropertyChanged(nameof(ApplyButtonText));
        RaiseCommandStates();
    }

    private bool CanApply() =>
        !IsBusy
        && _installation is not null
        && _runningState == RunningState.Stopped
        && _inspection.State != LocalizationState.Conflict
        && CubeMxCompatibility.GetApplyBlockReason(_installation) is null;

    private bool CanRollback() =>
        !IsBusy
        && _installation is not null
        && _runningState == RunningState.Stopped
        && _inspection.HasManagedIniLine;

    private bool CanLaunch() => !IsBusy && IsLaunchReady();

    private bool IsLaunchReady() =>
        _installation is not null
        && _runningState == RunningState.Stopped
        && _inspection.State == LocalizationState.Installed
        && _inspection.HasManagedIniLine
        && CubeMxCompatibility.GetApplyBlockReason(_installation) is null;

    private void RaiseCommandStates()
    {
        RefreshCommand.RaiseCanExecuteChanged();
        ApplyCommand.RaiseCanExecuteChanged();
        LaunchCommand.RaiseCanExecuteChanged();
        RollbackCommand.RaiseCanExecuteChanged();
    }

    private void AddLog(string level, string message)
    {
        Logs.Insert(0, new LogEntryViewModel(DateTime.Now, level, message));
        while (Logs.Count > 100)
        {
            Logs.RemoveAt(Logs.Count - 1);
        }
    }

    private static string SourceToText(DetectionSource source) => source switch
    {
        DetectionSource.EnvironmentVariable => "自动 · 环境变量",
        DetectionSource.Registry => "自动 · 注册表",
        DetectionSource.KnownLocation => "自动 · 常见目录",
        DetectionSource.Manual => "手动选择",
        _ => "未知来源"
    };
}

public sealed record LogEntryViewModel(DateTime Time, string Level, string Message)
{
    public string TimeText => Time.ToString("HH:mm:ss");

    public string LevelColor => Level switch
    {
        "OK" => "#1C7C54",
        "WARN" => "#A96000",
        "ERROR" => "#B42318",
        _ => "#1677A6"
    };
}
