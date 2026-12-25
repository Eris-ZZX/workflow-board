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
    string _syncStatusText = "尚未同步";
    string _servicesHint = "";
    string _selectedRepo = "全部仓库";
    string _selectedColumnKey = "reviewed";
    string _serviceFilter = "all";
    bool _showBoard = true;
    bool _showServicePage;
    bool _followLog = true;
    bool _columnPicked;
    string _logLineCountText = "0 行";
    int _repoCount;
    DateTime? _lastSync;
    SpendRingVm _cursorRing = SpendRings.CursorPlaceholder();
    ServiceCardVm? _selectedService;
    IReadOnlyList<ServiceDef> _lastDefs = [];
    IReadOnlyList<ServiceInfo> _lastInfos = [];
    string _lastServiceHint = "";
    CursorSpendSnapshot? _lastSpend;
    string? _lastSpendError;
    string? _lastSpendCode;
    GatewayBalanceSnapshot? _lastGateway;
    string? _lastGatewayError;
    string? _selectedIssueId;
    IssueCardVm? _selectedIssue;
    string _typeFilter = IssueTypeBoard.All;
    bool _groupByType;

    public ObservableCollection<SpendRingVm> Rings { get; } = new();
    public ObservableCollection<string> RepoFilters { get; } = new() { "全部仓库" };
    public ObservableCollection<BoardColumnVm> Columns { get; } = new();
    public ObservableCollection<IssueCardVm> SelectedCards { get; } = new();
    public ObservableCollection<IssueTypeFilterChipVm> TypeFilters { get; } = new();
    public ObservableCollection<IssueListGroupVm> IssueListGroups { get; } = new();
    public ObservableCollection<ServiceCardVm> Services { get; } = new();
    public ObservableCollection<ServiceCardVm> VisibleServices { get; } = new();
    public ObservableCollection<ServiceGroupVm> ServiceGroups { get; } = new();
    public ObservableCollection<LogLineVm> LogLines { get; } = new();

    public string SpendText { get => _spendText; set => Set(ref _spendText, value); }
    public string GatewayText { get => _gatewayText; set => Set(ref _gatewayText, value); }
    public string StaleHint { get => _staleHint; set => Set(ref _staleHint, value); }
    public string ServiceOverview { get => _serviceOverview; set => Set(ref _serviceOverview, value); }
    public string ServiceRatioText { get => _serviceRatioText; set => Set(ref _serviceRatioText, value); }
    public string ServiceSummaryText { get => _serviceSummaryText; set => Set(ref _serviceSummaryText, value); }
    public string BoardHint { get => _boardHint; set => Set(ref _boardHint, value); }
    public string RefreshedAtText { get => _refreshedAtText; set => Set(ref _refreshedAtText, value); }
    public string SyncStatusText { get => _syncStatusText; set => Set(ref _syncStatusText, value); }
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
    public string SelectedColumnKey
    {
        get => _selectedColumnKey;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            _columnPicked = true;
            if (!Set(ref _selectedColumnKey, value))
            {
                RefreshSelectedColumn();
                return;
            }
            RefreshSelectedColumn();
        }
    }
    public string SelectedColumnTitle =>
        Columns.FirstOrDefault(c => c.Key == SelectedColumnKey)?.Title ?? "工作流";
    public string SelectedColumnCountText
    {
        get
        {
            var col = Columns.FirstOrDefault(c => c.Key == SelectedColumnKey);
            return col is null ? "0" : col.Count + " 项";
        }
    }
    public bool ShowBoard
    {
        get => _showBoard;
        set
        {
            if (!Set(ref _showBoard, value)) return;
            Raise(nameof(ShowServices));
            Raise(nameof(ShowPageChrome));
            Raise(nameof(ShowMainChrome));
        }
    }
    public bool ShowServices => !_showBoard;
    public bool ShowServicePage
    {
        get => _showServicePage;
        set
        {
            if (!Set(ref _showServicePage, value)) return;
            Raise(nameof(ShowServiceList));
            Raise(nameof(ShowPageChrome));
            Raise(nameof(ShowMainChrome));
        }
    }
    public bool ShowServiceList => !_showServicePage;
    public bool ShowPageChrome => ShowServices && _showServicePage;
    public bool ShowMainChrome => !ShowPageChrome;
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
        _repoCount = Math.Max(0, RepoFilters.Count - 1);
        if (_repoCount == 0)
            _repoCount = board.Columns.SelectMany(c => c.Rows).Select(r => r.Repo).Distinct().Count();

        Columns.Clear();
        foreach (var col in board.Columns)
        {
            var vm = new BoardColumnVm { Key = col.Key, Title = col.Title };
            foreach (var row in col.Rows)
                vm.AllCards.Add(IssueCardVm.From(row, col.Key, col.Title));
            Columns.Add(vm);
        }
        ApplyRepoFilter();
        EnsureDefaultColumn();
        RefreshSelectedColumn();
        BoardHint = board.Total == 0 ? "当前没有可展示的 Issue" : "";
        _lastSync = DateTime.Now;
        RefreshedAtText = "刷新于 " + _lastSync.Value.ToString("HH:mm:ss");
        UpdateSyncStatus();
    }

    public void ApplyBoardFailure(string message)
    {
        BoardHint = "看板刷新失败：" + message;
    }

    public void ApplySpend(CursorSpendSnapshot snap)
    {
        _lastSpend = snap;
        _lastSpendError = null;
        _lastSpendCode = null;
        CursorRing = SpendRings.FromSpend(snap);
        SpendText = string.IsNullOrWhiteSpace(snap.Text) ? "Cursor —" : snap.Text!;
        UpdateStale(snap.Stale, false);
        RebuildRings();
    }

    public void ApplySpendFailure(string message, string? code)
    {
        _lastSpend = null;
        _lastSpendError = message;
        _lastSpendCode = code;
        CursorRing = SpendRings.FromSpendFailure(message);
        SpendText = code == "session_expired" ? "Cursor 会话失效" : "Cursor 花费不可用";
        RebuildRings();
    }

    public void ApplyGateway(GatewayBalanceSnapshot snap)
    {
        _lastGateway = snap;
        _lastGatewayError = null;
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
        _lastGateway = null;
        _lastGatewayError = message;
        GatewayText = "网关余额不可用";
        Rings.Clear();
        Rings.Add(CursorRing);
        Rings.Add(SpendRings.GatewayError(message));
    }

    public void ApplyServices(IReadOnlyList<ServiceDef> defs, IReadOnlyList<ServiceInfo> infos, string hint)
    {
        _lastDefs = defs;
        _lastInfos = infos;
        _lastServiceHint = hint;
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
        ServiceGroups.Clear();
        foreach (var card in Services)
        {
            if (ServiceFilter == "all" || card.KindKey == ServiceFilter)
                VisibleServices.Add(card);
        }
        AddServiceGroup("running", "运行中", "操作");
        AddServiceGroup("starting", "启动中", "操作");
        AddServiceGroup("error", "异常", "操作");
        AddServiceGroup("stopped", "已停止", "快速启动");
        Raise(nameof(ServiceListTitle));
        Raise(nameof(ServiceListSummary));
    }

    void AddServiceGroup(string kind, string label, string actionHeader)
    {
        var items = VisibleServices.Where(s => s.KindKey == kind).ToList();
        if (items.Count == 0) return;
        for (var i = 0; i < items.Count; i++)
            items[i].ShowDivider = i < items.Count - 1;
        var group = new ServiceGroupVm
        {
            Title = label + " · " + items.Count,
            ActionHeader = actionHeader,
            IsFirst = ServiceGroups.Count == 0,
        };
        foreach (var item in items) group.Items.Add(item);
        ServiceGroups.Add(group);
    }

    public void RefreshTheme()
    {
        foreach (var col in Columns)
            col.NotifyTheme();
        if (_lastSpend != null) ApplySpend(_lastSpend);
        else if (_lastSpendError != null) ApplySpendFailure(_lastSpendError, _lastSpendCode);
        if (_lastGateway != null) ApplyGateway(_lastGateway);
        else if (_lastGatewayError != null) ApplyGatewayFailure(_lastGatewayError);
        if (_lastInfos.Count > 0 || _lastDefs.Count > 0)
            ApplyServices(_lastDefs, _lastInfos, _lastServiceHint);
        foreach (var line in LogLines)
            line.NotifyTheme();
        foreach (var col in Columns)
        {
            foreach (var card in col.AllCards)
                card.NotifyTheme();
        }
        foreach (var chip in TypeFilters)
            chip.NotifyTheme();
        RefreshSelectedColumn();
        Raise(nameof(SelectedIssue));
        Raise(nameof(GroupByTypeLabel));
    }

    public void SelectColumn(string key)
    {
        SelectedColumnKey = key;
        ShowBoard = true;
    }

    public IssueCardVm? SelectedIssue
    {
        get => _selectedIssue;
        private set
        {
            if (ReferenceEquals(_selectedIssue, value))
            {
                if (_selectedIssue != null) _selectedIssue.IsSelected = true;
                return;
            }
            if (_selectedIssue != null) _selectedIssue.IsSelected = false;
            _selectedIssue = value;
            _selectedIssueId = value?.Id;
            if (_selectedIssue != null) _selectedIssue.IsSelected = true;
            Raise(nameof(SelectedIssue));
            Raise(nameof(HasSelectedIssue));
            Raise(nameof(HasDetailBody));
            Raise(nameof(ShowColumnEmpty));
            Raise(nameof(ShowFilterEmpty));
            Raise(nameof(ShowListEmpty));
            Raise(nameof(ShowIssueList));
            Raise(nameof(ShowBodyEmpty));
            Raise(nameof(DetailEmptyHint));
            Raise(nameof(ListEmptyHint));
        }
    }

    public bool HasSelectedIssue => SelectedIssue != null;
    public bool HasDetailBody => !string.IsNullOrWhiteSpace(SelectedIssue?.Body);
    public bool ShowColumnEmpty => ColumnVisibleCount == 0;
    public bool ShowFilterEmpty => ColumnVisibleCount > 0 && SelectedCards.Count == 0;
    public bool ShowListEmpty => SelectedCards.Count == 0;
    public bool ShowIssueList => SelectedCards.Count > 0;
    public bool ShowBodyEmpty => HasSelectedIssue && !HasDetailBody;
    public string DetailEmptyHint => ShowColumnEmpty
        ? "当前状态没有 Issue"
        : ShowFilterEmpty ? "当前筛选条件下无 Issue"
        : ShowBodyEmpty ? "主楼正文为空" : "";
    public string ListEmptyHint => ShowColumnEmpty ? "当前状态没有 Issue" : "当前筛选条件下无 Issue";
    public bool GroupByType
    {
        get => _groupByType;
        set
        {
            if (!Set(ref _groupByType, value)) return;
            Raise(nameof(GroupByTypeLabel));
            RefreshSelectedColumn();
        }
    }
    public string GroupByTypeLabel => GroupByType ? "按类型" : "分组";
    public string TypeFilter
    {
        get => _typeFilter;
        set
        {
            var next = IssueTypeBoard.NormalizeFilter(value);
            if (!Set(ref _typeFilter, next)) return;
            RefreshSelectedColumn();
        }
    }

    int ColumnVisibleCount =>
        Columns.FirstOrDefault(c => c.Key == _selectedColumnKey)?.VisibleCards.Count ?? 0;

    public void SelectTypeFilter(string? key) => TypeFilter = key ?? IssueTypeBoard.All;

    public void ToggleGroupByType() => GroupByType = !GroupByType;

    public void ResetTypeFilter() => TypeFilter = IssueTypeBoard.All;

    public void SelectIssue(IssueCardVm? card) => SelectedIssue = card;

    public void SelectIssueById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var match = SelectedCards.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));
        if (match != null) SelectedIssue = match;
    }

    void EnsureDefaultColumn()
    {
        if (_columnPicked && Columns.Any(c => c.Key == _selectedColumnKey))
            return;
        var reviewed = Columns.FirstOrDefault(c => c.Key == "reviewed");
        if (reviewed is { Count: > 0 })
        {
            _selectedColumnKey = "reviewed";
            Raise(nameof(SelectedColumnKey));
            return;
        }
        var first = Columns.FirstOrDefault(c => c.Count > 0) ?? reviewed ?? Columns.FirstOrDefault();
        if (first != null)
        {
            _selectedColumnKey = first.Key;
            Raise(nameof(SelectedColumnKey));
        }
    }

    void RefreshSelectedColumn()
    {
        foreach (var col in Columns)
            col.IsSelected = col.Key == _selectedColumnKey;
        SelectedCards.Clear();
        IssueListGroups.Clear();
        var current = Columns.FirstOrDefault(c => c.Key == _selectedColumnKey);
        var columnCards = current?.VisibleCards.ToList() ?? [];
        var counts = IssueTypeBoard.Count(columnCards.Select(c => c.IssueType));
        if (_typeFilter == IssueTypeBoard.Unclassified && !counts.HasUnclassified)
            _typeFilter = IssueTypeBoard.All;
        RebuildTypeFilters(counts);
        var visible = IssueTypeBoard.FilterAndSort(columnCards, c => c.IssueType, c => c.UpdatedAt, _typeFilter);
        foreach (var card in visible)
            SelectedCards.Add(card);
        foreach (var group in IssueTypeBoard.Group(visible, c => c.IssueType, c => c.UpdatedAt, _groupByType))
        {
            var vm = new IssueListGroupVm
            {
                Key = group.Key,
                Title = group.Title,
                ShowHeader = _groupByType && group.Items.Count > 0,
            };
            foreach (var card in group.Items)
                vm.Items.Add(card);
            IssueListGroups.Add(vm);
        }
        IssueCardVm? next = null;
        if (!string.IsNullOrEmpty(_selectedIssueId))
            next = SelectedCards.FirstOrDefault(c => string.Equals(c.Id, _selectedIssueId, StringComparison.Ordinal));
        next ??= SelectedCards.FirstOrDefault();
        SelectedIssue = next;
        Raise(nameof(SelectedColumnTitle));
        Raise(nameof(SelectedColumnCountText));
        Raise(nameof(ShowColumnEmpty));
        Raise(nameof(ShowFilterEmpty));
        Raise(nameof(ShowListEmpty));
        Raise(nameof(ShowIssueList));
        Raise(nameof(DetailEmptyHint));
        Raise(nameof(ListEmptyHint));
        Raise(nameof(TypeFilter));
        Raise(nameof(GroupByType));
        Raise(nameof(GroupByTypeLabel));
    }

    void RebuildTypeFilters(IssueTypeCounts counts)
    {
        TypeFilters.Clear();
        TypeFilters.Add(IssueTypeFilterChipVm.Create(IssueTypeBoard.All, "全部", counts.All, _typeFilter));
        TypeFilters.Add(IssueTypeFilterChipVm.Create(IssueTypeBoard.Bug, "Bug", counts.Bug, _typeFilter));
        TypeFilters.Add(IssueTypeFilterChipVm.Create(IssueTypeBoard.Feat, "功能", counts.Feat, _typeFilter));
        TypeFilters.Add(IssueTypeFilterChipVm.Create(IssueTypeBoard.Chore, "杂项", counts.Chore, _typeFilter));
        if (counts.HasUnclassified)
            TypeFilters.Add(IssueTypeFilterChipVm.Create(IssueTypeBoard.Unclassified, "未分类", counts.Unclassified, _typeFilter));
    }

    void UpdateSyncStatus()
    {
        if (_lastSync is null)
        {
            SyncStatusText = "尚未同步";
            return;
        }
        var age = DateTime.Now - _lastSync.Value;
        var when = age.TotalSeconds < 45 ? "刚刚同步" : _lastSync.Value.ToString("HH:mm") + " 同步";
        SyncStatusText = _repoCount > 0 ? $"{when} · {_repoCount} 仓" : when;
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
        RefreshSelectedColumn();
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
    bool _isSelected;

    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public string ShortTitle => Key switch
    {
        "doing" => "开发",
        "review" => "待审",
        "reviewed" => "待验",
        "blocked" => "阻塞",
        "done" => "完成",
        _ => "待开",
    };
    public ObservableCollection<IssueCardVm> AllCards { get; } = new();
    public ObservableCollection<IssueCardVm> VisibleCards { get; } = new();
    public int Count => VisibleCards.Count;
    public string CountText => Count.ToString();
    public bool IsZero => Count == 0;
    public Brush AccentBrush => ThemeBrushes.AccentFor(Key);
    public Brush SoftBrush => ThemeBrushes.SoftFor(Key);
    public Brush ChipBackground => IsZero ? ThemeBrushes.Tonal : SoftBrush;
    public Brush ChipForeground => IsZero ? ThemeBrushes.TextFaint : AccentBrush;
    public Brush RailForeground => IsSelected ? ThemeBrushes.OnAccentSoft : ThemeBrushes.Text;
    public Brush RailMutedForeground => IsSelected ? ThemeBrushes.OnAccentSoft : ThemeBrushes.TextMuted;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            NotifyTheme();
        }
    }
    public Brush RailBackground => IsSelected ? ThemeBrushes.RailSelected : Brushes.Transparent;
    public Brush RailBorder => IsSelected ? ThemeBrushes.RailSelectedStroke : Brushes.Transparent;

    public void ApplyFilter(string repo)
    {
        VisibleCards.Clear();
        foreach (var card in AllCards)
        {
            if (repo == "全部仓库" || card.RepoName == repo)
                VisibleCards.Add(card);
        }
        NotifyCounts();
    }

    public void NotifyTheme()
    {
        Raise(nameof(AccentBrush));
        Raise(nameof(SoftBrush));
        Raise(nameof(ChipBackground));
        Raise(nameof(ChipForeground));
        Raise(nameof(RailForeground));
        Raise(nameof(RailMutedForeground));
        Raise(nameof(RailBackground));
        Raise(nameof(RailBorder));
        Raise(nameof(IsSelected));
    }

    void NotifyCounts()
    {
        Raise(nameof(Count));
        Raise(nameof(CountText));
        Raise(nameof(IsZero));
        Raise(nameof(ChipBackground));
        Raise(nameof(ChipForeground));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class IssueTypeFilterChipVm : INotifyPropertyChanged
{
    public string Key { get; init; } = IssueTypeBoard.All;
    public string Label { get; init; } = "";
    public int Count { get; init; }
    public string Text => Label + " " + Count;
    public bool IsSelected { get; init; }
    public Brush Background => IsSelected ? ThemeBrushes.RailSelected : ThemeBrushes.Tonal;
    public Brush Foreground => IsSelected ? ThemeBrushes.OnAccentSoft : ThemeBrushes.TextMuted;

    public static IssueTypeFilterChipVm Create(string key, string label, int count, string selected) => new()
    {
        Key = key,
        Label = label,
        Count = count,
        IsSelected = string.Equals(IssueTypeBoard.NormalizeFilter(selected), key, StringComparison.Ordinal),
    };

    public void NotifyTheme()
    {
        Raise(nameof(Background));
        Raise(nameof(Foreground));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class IssueListGroupVm
{
    public string Key { get; init; } = "";
    public string Title { get; init; } = "";
    public bool ShowHeader { get; init; }
    public int Count => Items.Count;
    public string HeaderText => Title + " · " + Count;
    public ObservableCollection<IssueCardVm> Items { get; } = new();
}

public sealed class LinkedPrVm
{
    public int Number { get; init; }
    public string Label => "PR #" + Number;
    public string Url { get; init; } = "";
}

public sealed class IssueCardVm : INotifyPropertyChanged
{
    bool _isSelected;

    public string Id { get; init; } = "";
    public int Number { get; init; }
    public string Title { get; init; } = "";
    public string RepoName { get; init; } = "";
    public string Url { get; init; } = "";
    public string NumberText => "#" + Number;
    public string RepoNumberText => RepoName + "  " + NumberText;
    public string StatusText { get; init; } = "";
    public string StatusKey { get; init; } = "backlog";
    public Brush StatusBrush => ThemeBrushes.AccentFor(StatusKey);
    public Brush StatusSoft => ThemeBrushes.SoftFor(StatusKey);
    public IReadOnlyList<LinkedPrVm> LinkedPrs { get; init; } = [];
    public bool HasLinkedPrs => LinkedPrs.Count > 0;
    public IReadOnlyList<string> Labels { get; init; } = [];
    public bool HasLabels => Labels.Count > 0;
    public string AssigneesText { get; init; } = "";
    public bool HasAssignees => !string.IsNullOrWhiteSpace(AssigneesText);
    public string Body { get; init; } = "";
    public bool HasBody => !string.IsNullOrWhiteSpace(Body);
    public string IssueType { get; init; } = "";
    public bool HasIssueType => IssueTypeBoard.NormalizeType(IssueType).Length > 0;
    public string IssueTypeText => IssueTypeBoard.DisplayName(IssueType);
    public Brush TypeBadgeBg => ThemeBrushes.TypeBg(IssueType);
    public Brush TypeBadgeFg => ThemeBrushes.TypeFg(IssueType);
    public string UpdatedAt { get; init; } = "";
    public string UpdatedText { get; init; } = "";
    public string CreatedDetailText { get; init; } = "";
    public string UpdatedDetailText { get; init; } = "";
    public string Conclusion { get; init; } = "";
    public bool HasConclusion => !string.IsNullOrWhiteSpace(Conclusion);
    public Brush RowBackground => IsSelected ? ThemeBrushes.RowSelectedBg : Brushes.Transparent;
    public Brush SelectAccent => IsSelected ? ThemeBrushes.Accent : Brushes.Transparent;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            Raise(nameof(IsSelected));
            Raise(nameof(RowBackground));
            Raise(nameof(SelectAccent));
        }
    }

    public void NotifyTheme()
    {
        Raise(nameof(StatusBrush));
        Raise(nameof(StatusSoft));
        Raise(nameof(RowBackground));
        Raise(nameof(SelectAccent));
        Raise(nameof(TypeBadgeBg));
        Raise(nameof(TypeBadgeFg));
    }

    public static IssueCardVm From(BoardIssue row, string columnKey, string columnTitle)
    {
        var owner = string.IsNullOrWhiteSpace(row.Owner) ? "Eris-ZZX" : row.Owner;
        var slug = string.IsNullOrWhiteSpace(row.RepoSlug) ? row.Repo : row.RepoSlug;
        return new IssueCardVm
        {
            Id = string.IsNullOrWhiteSpace(row.Id) ? $"{row.Repo}#{row.Number}" : row.Id,
            Number = row.Number,
            Title = row.Title,
            RepoName = row.RepoName,
            Url = row.Url,
            StatusKey = columnKey,
            StatusText = columnTitle,
            LinkedPrs = row.LinkedPRs.Select(n => new LinkedPrVm
            {
                Number = n,
                Url = $"https://github.com/{owner}/{slug}/pull/{n}",
            }).ToList(),
            Labels = row.Labels
                .Where(l => !l.StartsWith("wf:", StringComparison.OrdinalIgnoreCase) && !BoardConstants.IsIssueTypeLabel(l))
                .ToList(),
            AssigneesText = row.Assignees.Count == 0 ? "" : string.Join("、", row.Assignees),
            Body = row.Body ?? "",
            IssueType = row.IssueType ?? "",
            UpdatedAt = row.UpdatedAt ?? "",
            UpdatedText = RelativeTime(row.UpdatedAt),
            CreatedDetailText = AbsoluteTime(row.CreatedAt),
            UpdatedDetailText = AbsoluteTime(row.UpdatedAt),
            Conclusion = string.IsNullOrWhiteSpace(row.Conclusion) || row.Conclusion == "（暂无结论）"
                ? ""
                : row.Conclusion!.Trim(),
        };
    }

    static string RelativeTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso) || !DateTime.TryParse(iso, out var parsed)) return "—";
        var local = parsed.ToLocalTime();
        var span = DateTime.Now - local;
        if (span.TotalSeconds < 45) return "刚刚";
        if (span.TotalMinutes < 60) return Math.Max(1, (int)span.TotalMinutes) + " 分钟前";
        if (span.TotalHours < 24) return Math.Max(1, (int)span.TotalHours) + " 小时前";
        if (span.TotalDays < 7) return Math.Max(1, (int)span.TotalDays) + " 天前";
        return local.ToString("MM-dd HH:mm");
    }

    static string AbsoluteTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso) || !DateTime.TryParse(iso, out var parsed)) return "—";
        return parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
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
    public Brush DotBrush => KindKey switch
    {
        "running" => ThemeBrushes.SvcDotRunning,
        "starting" => ThemeBrushes.SvcDotStarting,
        "error" => ThemeBrushes.SvcDotError,
        _ => ThemeBrushes.SvcDotStopped,
    };
    public Brush HaloBrush => KindKey == "running" ? ThemeBrushes.SvcDotRunningHalo : Brushes.Transparent;
    public bool ShowHalo => KindKey == "running";
    public string PortBadge => Port > 0 ? Port.ToString() : "";
    public bool HasPort => Port > 0;
    public FontWeight NameWeight => KindKey == "stopped" ? FontWeights.Medium : FontWeights.SemiBold;
    public Brush NameBrush => KindKey == "stopped" ? ThemeBrushes.TextMuted : ThemeBrushes.Text;
    public Brush PortBadgeBackground => IsSelected ? ThemeBrushes.PortBadgeSelectedBg : ThemeBrushes.PortBadgeBg;
    public Brush PortBadgeForeground => IsSelected ? ThemeBrushes.PortBadgeSelectedFg : ThemeBrushes.PortBadgeFg;
    public Brush RowBackground => IsSelected ? ThemeBrushes.RowSelectedBg : Brushes.Transparent;
    public bool ShowDivider { get; set; } = true;
    public bool ShowStart => CanStart;
    public bool ShowStop => CanStop;
    public Brush CardBackground => IsSelected
        ? ThemeBrushes.SelectedRow
        : KindKey == "running" ? ThemeBrushes.RunningCard : ThemeBrushes.Card;
    public bool HasFail => !string.IsNullOrWhiteSpace(FailReason);
    public bool IsRunning => KindKey == "running";
    public bool CanStart => KindKey is "stopped" or "error";
    public bool ShowRestart => KindKey == "running";
    public bool CanRestart => KindKey == "running";
    public bool CanStop => KindKey is "running" or "starting";
    public bool CanOpen => ServicePageUrls.HasBrowsablePage(Key, Name, Group, Port);
    public string? PageUrl => ServicePageUrls.InitialUrl(Key, Name, Group, Port);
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
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectAccent)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CardBackground)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RowBackground)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PortBadgeBackground)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PortBadgeForeground)));
        }
    }
    public Brush SelectBorder => IsSelected ? ThemeBrushes.SelectedRowStroke : ThemeBrushes.Hairline;
    public Brush SelectAccent => IsSelected ? ThemeBrushes.Accent : System.Windows.Media.Brushes.Transparent;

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
        };
    }
}

public sealed class ServiceGroupVm
{
    public string Title { get; init; } = "";
    public string ActionHeader { get; init; } = "";
    public bool IsFirst { get; init; }
    public ObservableCollection<ServiceCardVm> Items { get; } = new();
}

public sealed class LogLineVm : INotifyPropertyChanged
{
    public string Text { get; init; } = "";
    public bool IsError { get; init; }
    public Brush Foreground => IsError ? ThemeBrushes.LogError : ThemeBrushes.Text;

    public void NotifyTheme() =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Foreground)));

    public event PropertyChangedEventHandler? PropertyChanged;
}
