using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using WorkflowBoard.Core.Board;
using WorkflowBoard.Core.Services;
using WorkflowBoard.Core.Spend;

namespace WorkflowBoard;

public sealed class ShellViewModel : INotifyPropertyChanged
{
    string _spendText = "Cursor —";
    string _gatewayText = "网关 —";
    string _staleHint = "";
    string _serviceOverview = "服务 —";
    string _serviceRatioText = "—";
    string _serviceSummaryText = "服务 —";
    string _boardHint = "";
    string _refreshedAtText = "";
    string _servicesHint = "";
    string _selectedRepo = "全部仓库";
    string _serviceFilter = "all";
    bool _showBoard = true;
    bool _followLog = true;
    string _logLineCountText = "0 行";
    SpendRingVm _cursorRing = SpendRings.CursorPlaceholder();
    ServiceCardVm? _selectedService;

    public ObservableCollection<SpendRingVm> Rings { get; } = new();
    public ObservableCollection<string> RepoFilters { get; } = new() { "全部仓库" };
    public ObservableCollection<BoardColumnVm> Columns { get; } = new();
    public ObservableCollection<ServiceCardVm> Services { get; } = new();
    public ObservableCollection<ServiceCardVm> VisibleServices { get; } = new();
    public ObservableCollection<LogLineVm> LogLines { get; } = new();

    public string SpendText { get => _spendText; set => Set(ref _spendText, value); }
    public string GatewayText { get => _gatewayText; set => Set(ref _gatewayText, value); }
    public string StaleHint { get => _staleHint; set => Set(ref _staleHint, value); }
    public string ServiceOverview { get => _serviceOverview; set => Set(ref _serviceOverview, value); }
    public string ServiceRatioText { get => _serviceRatioText; set => Set(ref _serviceRatioText, value); }
    public string ServiceSummaryText { get => _serviceSummaryText; set => Set(ref _serviceSummaryText, value); }
    public string BoardHint { get => _boardHint; set => Set(ref _boardHint, value); }
    public string RefreshedAtText { get => _refreshedAtText; set => Set(ref _refreshedAtText, value); }
    public string ServicesHint { get => _servicesHint; set => Set(ref _servicesHint, value); }
    public string SelectedRepo
    {
        get => _selectedRepo;
        set
        {
            if (!Set(ref _selectedRepo, value)) return;
            ApplyRepoFilter();
        }
    }
    public bool ShowBoard
    {
        get => _showBoard;
        set
        {
            if (!Set(ref _showBoard, value)) return;
            Raise(nameof(ShowServices));
        }
    }
    public bool ShowServices => !_showBoard;
    public SpendRingVm CursorRing { get => _cursorRing; set => Set(ref _cursorRing, value); }

    public string ServiceFilter
    {
        get => _serviceFilter;
        set
        {
            if (!Set(ref _serviceFilter, value)) return;
            Raise(nameof(FilterAll));
            Raise(nameof(FilterRunning));
            Raise(nameof(FilterStarting));
            Raise(nameof(FilterStopped));
            Raise(nameof(FilterError));
            Raise(nameof(ServiceListTitle));
        }
    }
    public bool FilterAll => ServiceFilter == "all";
    public bool FilterRunning => ServiceFilter == "running";
    public bool FilterStarting => ServiceFilter == "starting";
    public bool FilterStopped => ServiceFilter == "stopped";
    public bool FilterError => ServiceFilter == "error";
    public int FilterAllCount => Services.Count;
    public int FilterRunningCount => Services.Count(s => s.KindKey == "running");
    public int FilterStartingCount => Services.Count(s => s.KindKey == "starting");
    public int FilterStoppedCount => Services.Count(s => s.KindKey == "stopped");
    public int FilterErrorCount => Services.Count(s => s.KindKey == "error");
    public string ServiceListTitle => ServiceFilter switch
    {
        "running" => "运行中",
        "starting" => "启动中",
        "stopped" => "已停止",
        "error" => "异常",
        _ => "服务列表",
    };
    public string ServiceListSummary
    {
        get
        {
            var running = FilterRunningCount;
            return Services.Count == 0 ? "0/0 运行中" : $"{running}/{Services.Count} 运行中";
        }
    }
    public bool FollowLog { get => _followLog; set => Set(ref _followLog, value); }
    public string LogLineCountText { get => _logLineCountText; private set => Set(ref _logLineCountText, value); }

    public void NotifyLogChanged() => LogLineCountText = LogLines.Count + " 行";

    public string? SelectedServiceKey
    {
        get => _selectedService?.Key;
        set
        {
            var match = Services.FirstOrDefault(s => string.Equals(s.Key, value, StringComparison.OrdinalIgnoreCase));
            SelectedService = match;
        }
    }

    public ServiceCardVm? SelectedService
    {
        get => _selectedService;
        set
        {
            if (ReferenceEquals(_selectedService, value)) return;
            if (_selectedService != null) _selectedService.IsSelected = false;
            _selectedService = value;
            if (_selectedService != null) _selectedService.IsSelected = true;
            Raise(nameof(SelectedService));
            Raise(nameof(SelectedServiceKey));
            Raise(nameof(HasSelectedService));
        }
    }
    public bool HasSelectedService => SelectedService != null;

    public void ApplyBoard(BoardSnapshot board)
    {
        var selected = SelectedRepo;
        RepoFilters.Clear();
        RepoFilters.Add("全部仓库");
        foreach (var name in board.Columns.SelectMany(c => c.Rows).Select(r => r.RepoName).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct())
            RepoFilters.Add(name);
        if (!RepoFilters.Contains(selected)) selected = "全部仓库";
        _selectedRepo = selected;
        Raise(nameof(SelectedRepo));

        Columns.Clear();
        foreach (var col in board.Columns)
        {
            var vm = new BoardColumnVm { Key = col.Key, Title = col.Title };
            foreach (var row in col.Rows)
                vm.AllCards.Add(IssueCardVm.From(row));
            Columns.Add(vm);
        }
        ApplyRepoFilter();
        BoardHint = board.Total == 0 ? "当前没有可展示的 Issue" : "";
        RefreshedAtText = "刷新于 " + DateTime.Now.ToString("HH:mm:ss");
    }

    public void ApplyBoardFailure(string message)
    {
        BoardHint = "看板刷新失败：" + message;
    }

    public void ApplySpend(CursorSpendSnapshot snap)
    {
        CursorRing = SpendRings.FromSpend(snap);
        SpendText = string.IsNullOrWhiteSpace(snap.Text) ? "Cursor —" : snap.Text!;
        UpdateStale(snap.Stale, false);
        RebuildRings();
    }

    public void ApplySpendFailure(string message, string? code)
    {
        CursorRing = SpendRings.FromSpendFailure(message);
        SpendText = code == "session_expired" ? "Cursor 会话失效" : "Cursor 花费不可用";
        RebuildRings();
    }

    public void ApplyGateway(GatewayBalanceSnapshot snap)
    {
        if (snap.Items.Count == 0)
            GatewayText = "网关 —";
        else
            GatewayText = string.Join(" · ", snap.Items.Select(i =>
                i.Ok ? $"{i.Name} 余 {Money(i.Remaining)}" : $"{i.Name} 不可用"));
        UpdateStale(false, snap.Stale);
        Rings.Clear();
        Rings.Add(CursorRing);
        var i = 0;
        foreach (var item in snap.Items)
            Rings.Add(SpendRings.FromGateway(item, i++));
    }

    public void ApplyGatewayFailure(string message)
    {
        GatewayText = "网关余额不可用";
        Rings.Clear();
        Rings.Add(CursorRing);
        Rings.Add(SpendRings.GatewayError(message));
    }

    public void ApplyServices(IReadOnlyList<ServiceDef> defs, IReadOnlyList<ServiceInfo> infos, string hint)
    {
        var selected = SelectedServiceKey;
        Services.Clear();
        var byKey = defs.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var info in infos)
        {
            byKey.TryGetValue(info.Key, out var def);
            Services.Add(ServiceCardVm.From(info, def));
        }
        var running = infos.Count(i => i.Kind == ServiceKind.Running);
        ServiceRatioText = infos.Count == 0 ? "0/0" : $"{running}/{infos.Count}";
        ServiceOverview = infos.Count == 0 ? "服务 0/0" : $"服务 {running}/{infos.Count}";
        ServiceSummaryText = infos.Count == 0 ? "服务 0/0" : $"服务 {running}/{infos.Count} 运行中";
        ServicesHint = hint;
        ApplyServiceFilter();
        RaiseFilterCounts();
        if (selected != null && Services.All(s => s.Key != selected))
            SelectedServiceKey = Services.FirstOrDefault()?.Key;
        else
            SelectedServiceKey = selected ?? Services.FirstOrDefault()?.Key;
        foreach (var card in Services)
            card.IsSelected = string.Equals(card.Key, SelectedServiceKey, StringComparison.OrdinalIgnoreCase);
        SelectedService = Services.FirstOrDefault(s => s.IsSelected);
    }

    public void ApplyServiceFilter()
    {
        VisibleServices.Clear();
        foreach (var card in Services)
        {
            if (ServiceFilter == "all" || card.KindKey == ServiceFilter)
                VisibleServices.Add(card);
        }
        Raise(nameof(ServiceListTitle));
        Raise(nameof(ServiceListSummary));
    }

    void RaiseFilterCounts()
    {
        Raise(nameof(FilterAllCount));
        Raise(nameof(FilterRunningCount));
        Raise(nameof(FilterStartingCount));
        Raise(nameof(FilterStoppedCount));
        Raise(nameof(FilterErrorCount));
        Raise(nameof(ServiceListSummary));
    }

    public int Count(string columnKey) =>
        Columns.FirstOrDefault(c => c.Key == columnKey)?.VisibleCards.Count
        ?? Columns.FirstOrDefault(c => c.Key == columnKey)?.AllCards.Count
        ?? 0;

    void ApplyRepoFilter()
    {
        foreach (var col in Columns)
            col.ApplyFilter(SelectedRepo);
    }

    void RebuildRings()
    {
        if (Rings.Count == 0) Rings.Add(CursorRing);
        else Rings[0] = CursorRing;
    }

    void UpdateStale(bool spendStale, bool gatewayStale)
    {
        if (spendStale || gatewayStale)
            StaleHint = "部分数据来自上次成功结果（stale）";
        else if (!spendStale && !gatewayStale && StaleHint.Contains("stale", StringComparison.Ordinal))
            StaleHint = "";
        if (!spendStale && !gatewayStale) StaleHint = "";
        if (spendStale || gatewayStale) StaleHint = "部分数据来自上次成功结果（stale）";
    }

    static string Money(double? value) => value is null ? "—" : $"${value.Value:0.##}";

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    bool Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        Raise(name ?? "");
        return true;
    }
}

public sealed class BoardColumnVm : INotifyPropertyChanged
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string ShortTitle => Key switch
    {
        "doing" => "进行",
        "review" => "评审",
        "done" => "完成",
        "blocked" => "阻塞",
        _ => "待办",
    };
    public ObservableCollection<IssueCardVm> AllCards { get; } = new();
    public ObservableCollection<IssueCardVm> VisibleCards { get; } = new();
    public int Count => VisibleCards.Count;
    public string CountText => Count.ToString();
    public bool IsZero => Count == 0;
    public Brush CapsuleBackground => IsZero ? M3Brushes.Tonal : HeaderBackground;
    public Brush CapsuleForeground => IsZero ? M3Brushes.Outline : HeaderForeground;
    public Brush HeaderBackground => Key switch
    {
        "doing" => M3Brushes.PrimaryContainer,
        "review" => M3Brushes.ReviewContainer,
        "done" => M3Brushes.DoneContainer,
        "blocked" => M3Brushes.BlockedContainer,
        _ => M3Brushes.NeutralContainer,
    };
    public Brush HeaderForeground => Key switch
    {
        "doing" => M3Brushes.OnPrimaryContainer,
        "review" => M3Brushes.OnReview,
        "done" => M3Brushes.OnDone,
        "blocked" => M3Brushes.OnBlocked,
        _ => M3Brushes.OnNeutral,
    };
    public Brush AccentBrush => Key switch
    {
        "doing" => M3Brushes.Primary,
        "review" => M3Brushes.OnReview,
        "done" => M3Brushes.OnDone,
        "blocked" => M3Brushes.OnBlocked,
        _ => M3Brushes.OnSurfaceVariant,
    };

    public void ApplyFilter(string repo)
    {
        VisibleCards.Clear();
        foreach (var card in AllCards)
        {
            if (repo == "全部仓库" || card.RepoName == repo)
                VisibleCards.Add(card);
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsZero)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CapsuleBackground)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CapsuleForeground)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class IssueCardVm
{
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string RepoName { get; init; } = "";
    public string MetaText { get; init; } = "";
    public string Url { get; init; } = "";
    public string NumberText => "#" + Number;

    public static IssueCardVm From(BoardIssue row) => new()
    {
        Number = row.Number,
        Title = row.Title,
        RepoName = row.RepoName,
        Url = row.Url,
        MetaText = FormatMeta(row),
    };

    static string FormatMeta(BoardIssue row)
    {
        var pr = row.LinkedPRs.Count == 0
            ? ""
            : "PR " + string.Join(" ", row.LinkedPRs.Select(n => "#" + n)) + " · ";
        return pr + row.State + " · " + ShortTime(row.UpdatedAt);
    }

    static string ShortTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso) || !DateTime.TryParse(iso, out var d)) return "—";
        return d.ToLocalTime().ToString("MM-dd HH:mm");
    }
}

public sealed class ServiceCardVm : INotifyPropertyChanged
{
    bool _isSelected;

    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Group { get; init; } = "";
    public int Port { get; init; }
    public string PortText { get; init; } = "";
    public string PortLabel => Port > 0 ? ":" + Port : "";
    public string PidText { get; init; } = "";
    public string DepsText { get; init; } = "";
    public string FailReason { get; init; } = "";
    public string KindKey { get; init; } = "stopped";
    public string KindText { get; init; } = "";
    public Brush DotBrush { get; init; } = Brushes.Gray;
    public Brush StatusBackground { get; init; } = M3Brushes.NeutralContainer;
    public Brush StatusForeground { get; init; } = M3Brushes.OnNeutral;
    public Brush CardBackground { get; init; } = M3Brushes.Card;
    public bool HasFail => !string.IsNullOrWhiteSpace(FailReason);
    public bool IsRunning => KindKey == "running";
    public bool CanStart => KindKey is "stopped" or "error";
    public bool ShowRestart => KindKey is "running" or "starting";
    public bool CanRestart => KindKey == "running";
    public bool CanStop => KindKey is "running" or "starting";
    public bool CanOpen => Port > 0;
    public string StatusHint
    {
        get
        {
            if (HasFail) return FailReason;
            if (KindKey == "starting") return "启动中";
            return Name + (Port > 0 ? " :" + Port : "");
        }
    }
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectBorder)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectThickness)));
        }
    }
    public Brush SelectBorder => IsSelected ? M3Brushes.Primary : M3Brushes.Hairline;
    public Thickness SelectThickness => IsSelected ? new Thickness(2) : new Thickness(1);

    public event PropertyChangedEventHandler? PropertyChanged;

    public static ServiceCardVm From(ServiceInfo info, ServiceDef? def)
    {
        var kind = info.Kind;
        return new ServiceCardVm
        {
            Key = info.Key,
            Name = string.IsNullOrWhiteSpace(info.Name) ? info.Key : info.Name,
            Group = def?.Group ?? "",
            Port = info.Port,
            PortText = info.Port > 0 ? info.Port.ToString() : "—",
            PidText = info.Pid > 0 ? info.Pid.ToString() : "—",
            DepsText = info.Deps.Count == 0 ? "无依赖" : string.Join(", ", info.Deps),
            FailReason = info.FailReason,
            KindKey = kind switch
            {
                ServiceKind.Running => "running",
                ServiceKind.Starting => "starting",
                ServiceKind.Error => "error",
                _ => "stopped",
            },
            KindText = kind switch
            {
                ServiceKind.Running => "运行中",
                ServiceKind.Starting => "启动中",
                ServiceKind.Error => "异常",
                _ => "已停止",
            },
            DotBrush = kind switch
            {
                ServiceKind.Running => M3Brushes.DotRunning,
                ServiceKind.Starting => M3Brushes.DotStarting,
                ServiceKind.Error => M3Brushes.DotError,
                _ => M3Brushes.DotStopped,
            },
            StatusBackground = kind switch
            {
                ServiceKind.Running => M3Brushes.DoneContainer,
                ServiceKind.Starting => M3Brushes.ReviewContainer,
                ServiceKind.Error => M3Brushes.BlockedContainer,
                _ => M3Brushes.NeutralContainer,
            },
            StatusForeground = kind switch
            {
                ServiceKind.Running => M3Brushes.OnDone,
                ServiceKind.Starting => M3Brushes.OnReview,
                ServiceKind.Error => M3Brushes.OnBlocked,
                _ => M3Brushes.OnSurfaceVariant,
            },
            CardBackground = kind == ServiceKind.Running ? M3Brushes.RunningCard : M3Brushes.Card,
        };
    }

}

internal static class M3Brushes
{
    public static readonly Brush Tonal = Freeze("#EDF2FA");
    public static readonly Brush Card = Freeze("#FFFFFF");
    public static readonly Brush RunningCard = Freeze("#F3FBF5");
    public static readonly Brush Primary = Freeze("#0B57D0");
    public static readonly Brush PrimaryContainer = Freeze("#D3E3FD");
    public static readonly Brush OnPrimaryContainer = Freeze("#041E49");
    public static readonly Brush OnSurface = Freeze("#1B1B1F");
    public static readonly Brush OnSurfaceVariant = Freeze("#44474E");
    public static readonly Brush Outline = Freeze("#74777F");
    public static readonly Brush Hairline = Freeze("#E1E2EC");
    public static readonly Brush NeutralContainer = Freeze("#E1E2EC");
    public static readonly Brush OnNeutral = Freeze("#2E3036");
    public static readonly Brush ReviewContainer = Freeze("#FFDDB3");
    public static readonly Brush OnReview = Freeze("#452B00");
    public static readonly Brush DoneContainer = Freeze("#C4EED0");
    public static readonly Brush OnDone = Freeze("#0A3818");
    public static readonly Brush BlockedContainer = Freeze("#F9DEDC");
    public static readonly Brush OnBlocked = Freeze("#8C1D18");
    public static readonly Brush DotRunning = Freeze("#188038");
    public static readonly Brush DotStarting = Freeze("#E37400");
    public static readonly Brush DotStopped = Freeze("#74777F");
    public static readonly Brush DotError = Freeze("#B3261E");

    static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}

public sealed class LogLineVm
{
    public string Text { get; init; } = "";
    public bool IsError { get; init; }
    public Brush Foreground => IsError ? M3Brushes.OnBlocked : M3Brushes.OnSurface;
}
