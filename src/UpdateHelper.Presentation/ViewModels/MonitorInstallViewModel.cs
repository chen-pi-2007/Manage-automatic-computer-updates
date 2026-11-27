using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UpdateHelper.Core.Agent;
using UpdateHelper.Core.Monitor;
using UpdateHelper.Presentation.Settings;

namespace UpdateHelper.Presentation.ViewModels;

/// <summary>足迹列表里的一行（界面直接显示的中文）。</summary>
public sealed record FootprintRow(string Kind, string Path, string Confidence, string Change);

/// <summary>
/// "安装记录"页：选一个安装包 → 在监控下运行 → 装完列出这次的足迹（只读）。
/// 选文件由组合根注入（界面里是文件对话框，测试里是假函数），所以这里不依赖 WPF，可以单测。
/// 只在监控模块已开启时可用；同一时间只跑一个。
/// </summary>
public sealed partial class MonitorInstallViewModel : ObservableObject
{
    private readonly IAppBackend _backend;
    private readonly SettingsService _settings;
    private readonly Func<string?> _pickInstaller;

    public MonitorInstallViewModel(IAppBackend backend, SettingsService settings, Func<string?> pickInstaller)
    {
        _backend = backend;
        _settings = settings;
        _pickInstaller = pickInstaller;
        // 开关变了，按钮是否可用随之变
        _settings.PropertyChanged += (_, _) =>
        {
            StartCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(ModuleOff));
        };
    }

    /// <summary>"监控安装…"按钮的悬停说明。</summary>
    public string Note => "运行一个安装程序，记录它新增和改动的文件、注册表与计划任务。只记录，不删除。";

    /// <summary>监控模块没开：界面提示去设置里打开。</summary>
    public bool ModuleOff => !_settings.Current.MonitorModuleEnabled;

    /// <summary>进行中的进度、失败原因等一行提示。</summary>
    [ObservableProperty] private string? _message;

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand))] private bool _isRunning;

    // 本次监控的"结束"信号；只在运行中非空
    private CancellationTokenSource? _stop;

    /// <summary>结果标题，如"setup.exe · 2026-11-16 16:28"；没有结果时为 null。</summary>
    [ObservableProperty] private string? _resultTitle;

    /// <summary>结果汇总，如"共 6 项，其中 1 项由系统服务写入，不一定属于这个软件"。</summary>
    [ObservableProperty] private string? _summary;

    /// <summary>不完整/旧版记录的提醒；完整时为 null。</summary>
    [ObservableProperty] private string? _completenessText;

    public ObservableCollection<FootprintRow> Entries { get; } = [];

    private bool CanStart() => _settings.Current.MonitorModuleEnabled && !IsRunning;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        string? path;
        try
        {
            path = _pickInstaller();
        }
        catch (Exception ex)
        {
            Message = $"没能打开文件选择框：{ex.Message}";
            return;
        }
        if (string.IsNullOrWhiteSpace(path)) return;   // 取消了选择

        var stop = new CancellationTokenSource();
        _stop = stop;
        IsRunning = true;
        Message = $"正在监控 {Path.GetFileName(path)}，安装程序退出后自动结束";
        var found = 0;
        var progress = new Progress<DiscoveryItem>(_ =>
        {
            var n = Interlocked.Increment(ref found);
            // 进度回调是异步投递的，可能在结束之后才到：那时别再把"正在监控"写回去
            if (ReferenceEquals(_stop, stop) && !stop.IsCancellationRequested)
                Message = $"正在监控 {Path.GetFileName(path)}，已发现 {n} 项改动";
        });
        try
        {
            var footprint = await _backend.StartMonitoredInstallAsync(path, progress, CancellationToken.None, stop.Token);
            if (stop.IsCancellationRequested && footprint.RootPid == 0)
            {
                // 安装程序还没启动就结束了：这份是空结果，别拿它顶掉界面上上一次的结果
                Message = "已结束监控，安装程序还没启动，没有记录";
            }
            else
            {
                Show(footprint);
                Message = null;
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Message = "已结束监控，安装程序还没启动，没有记录";
        }
        catch (Exception ex)
        {
            Message = $"监控没有完成：{ex.Message}";   // 后端的消息都是中文；上一次的结果保留不动
        }
        finally
        {
            _stop = null;
            stop.Dispose();
            IsRunning = false;
        }
    }

    private bool CanStop() => IsRunning;

    /// <summary>现在就结束监控：助手立即收尾并给出足迹（会标为"提前结束"，之后的改动不在记录内）。</summary>
    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop()
    {
        if (_stop is not { IsCancellationRequested: false } stop) return;
        Message = "正在结束监控…";
        stop.Cancel();
    }

    /// <summary>显示最近一次保存的足迹（打开安装记录页时调用）；读不到就保持空。</summary>
    public void LoadLatest()
    {
        if (IsRunning) return;
        try
        {
            if (_backend.ReadFootprints().FirstOrDefault() is { } latest) Show(latest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 读不到历史足迹不影响使用
        }
    }

    private void Show(MonitorFootprint fp)
    {
        Entries.Clear();
        foreach (var e in fp.Entries
                     .OrderBy(e => e.Confidence)   // 确定在前，可能在后
                     .ThenBy(e => e.Type)
                     .ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
        {
            // 默认值的路径以 \ 结尾（值名为空），给用户显示成"（默认）"
            var shown = e.Type == FootprintEntryType.RegistryValue && e.Path.EndsWith('\\') ? e.Path + "（默认）" : e.Path;
            Entries.Add(new FootprintRow(KindText(e.Type), shown,
                e.Confidence == FootprintConfidence.Certain ? "安装程序" : "系统服务",
                e.IsNew ? "新增" : "修改"));
        }

        ResultTitle = $"{Path.GetFileName(fp.RootExe)} · {fp.Start.ToLocalTime():yyyy-MM-dd HH:mm}";
        var possible = fp.Entries.Count(e => e.Confidence == FootprintConfidence.Possible);
        Summary = fp.Entries.Count == 0 ? "没有记录到改动"
            : possible == 0 ? $"共 {fp.Entries.Count} 项"
            : $"共 {fp.Entries.Count} 项，其中 {possible} 项由系统服务写入，不一定属于这个软件";
        // 完整时不占地方；只在不完整或旧版记录时提醒
        var notes = new List<string>();
        if (!fp.Completeness.IsComplete) notes.Add("记录可能不完整：" + string.Join("；", fp.Completeness.Reasons));
        if (fp.EngineVersion < MonitorFootprint.CurrentEngineVersion) notes.Add("这是旧版本的记录，“新增”和“修改”可能分得不准");
        CompletenessText = notes.Count == 0 ? null : string.Join("。", notes);
    }

    private static string KindText(FootprintEntryType t) => t switch
    {
        FootprintEntryType.File => "文件",
        FootprintEntryType.Directory => "文件夹",
        FootprintEntryType.RegistryKey => "注册表键",
        FootprintEntryType.RegistryValue => "注册表值",
        FootprintEntryType.Service => "服务",
        FootprintEntryType.Driver => "驱动",
        FootprintEntryType.ScheduledTask => "计划任务",
        _ => t.ToString(),
    };
}
