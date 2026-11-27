using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UpdateHelper.Core.Updates;
using UpdateHelper.Presentation.Settings;

namespace UpdateHelper.Presentation.ViewModels;

/// <summary>更新页顶部的概况：上次检查时间、识别到的软件数、警告、空列表时的提示。</summary>
public sealed partial class HomeViewModel : ObservableObject
{
    private readonly AppState _state;
    private readonly SettingsService _settings;

    public HomeViewModel(AppState state, SettingsService settings)
    {
        _state = state;
        _settings = settings;
        _state.PropertyChanged += OnStateChanged;
        _settings.PropertyChanged += (_, _) => OnPropertyChanged(nameof(ModeIndex));
    }

    private IEnumerable<JudgedUpdate> Visible => _state.Updates.Where(u => u.Tier != UpdateTier.Ignored);

    public string SummaryTitle
    {
        get
        {
            if (_state.IsBusy && _state.StatusText.Length > 0) return _state.StatusText;
            if (_state.LastChecked is null) return "还没有检查更新";
            var count = Visible.Count();
            return count == 0 ? "所有软件都是最新的" : $"有 {count} 个更新可用";
        }
    }

    public string LastCheckedText =>
        _state.LastChecked is { } t ? $"上次检查：{t:yyyy-MM-dd HH:mm}" : "还没有检查";

    public string SoftwareCountText =>
        $"已识别 {_state.Snapshot?.Result.Groups.Count(g => g.Primary is not null) ?? 0} 个软件";

    public string? Warning => _state.Warning;

    public int ModeIndex
    {
        get => (int)_settings.Current.Mode;
        set => _settings.Update(s => s with { Mode = (UpdateMode)value });
    }

    private bool CanCheck() => !_state.IsBusy;

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private Task CheckNowAsync() => _state.RefreshAsync();

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        OnPropertyChanged(nameof(SummaryTitle));
        OnPropertyChanged(nameof(LastCheckedText));
        OnPropertyChanged(nameof(SoftwareCountText));
        OnPropertyChanged(nameof(Warning));
        if (e.PropertyName == nameof(AppState.IsBusy)) CheckNowCommand.NotifyCanExecuteChanged();
    }
}
