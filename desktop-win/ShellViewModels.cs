using System.Collections.ObjectModel;
using System.ComponentModel;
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
    string _boardHint = "";
    string _servicesHint = "";
    string _selectedRepo = "全部仓库";
    bool _showBoard = true;
    SpendRingVm _cursorRing = SpendRings.CursorPlaceholder();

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
    public string BoardHint { get => _boardHint; set => Set(ref _boardHint, value); }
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

    public string ServiceFilter { get; set; } = "all";
    public string? SelectedServiceKey { get; set; }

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
        ServiceOverview = infos.Count == 0 ? "服务 0/0" : $"服务 {running}/{infos.Count}";
        ServicesHint = hint;
        ApplyServiceFilter();
        if (selected != null && Services.All(s => s.Key != selected))
            SelectedServiceKey = Services.FirstOrDefault()?.Key;
        else
            SelectedServiceKey = selected ?? Services.FirstOrDefault()?.Key;
    }

    public void ApplyServiceFilter()
    {
        VisibleServices.Clear();
        foreach (var card in Services)
        {
            if (ServiceFilter == "all" || card.KindKey == ServiceFilter)
                VisibleServices.Add(card);
        }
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
    public ObservableCollection<IssueCardVm> AllCards { get; } = new();
    public ObservableCollection<IssueCardVm> VisibleCards { get; } = new();
    public string CountText => VisibleCards.Count.ToString();

    public void ApplyFilter(string repo)
    {
        VisibleCards.Clear();
        foreach (var card in AllCards)
        {
            if (repo == "全部仓库" || card.RepoName == repo)
                VisibleCards.Add(card);
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CountText)));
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
        MetaText = $"{row.RepoName} · {row.State} · {ShortTime(row.UpdatedAt)}",
    };

    static string ShortTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso) || !DateTime.TryParse(iso, out var d)) return "—";
        return d.ToLocalTime().ToString("MM-dd HH:mm");
    }
}

public sealed class ServiceCardVm
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Group { get; init; } = "";
    public string PortText { get; init; } = "";
    public string PidText { get; init; } = "";
    public string DepsText { get; init; } = "";
    public string FailReason { get; init; } = "";
    public string KindKey { get; init; } = "stopped";
    public string KindText { get; init; } = "";
    public Brush DotBrush { get; init; } = Brushes.Gray;
    public bool HasFail => !string.IsNullOrWhiteSpace(FailReason);

    public static ServiceCardVm From(ServiceInfo info, ServiceDef? def)
    {
        var kind = info.Kind;
        return new ServiceCardVm
        {
            Key = info.Key,
            Name = string.IsNullOrWhiteSpace(info.Name) ? info.Key : info.Name,
            Group = def?.Group ?? "",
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
                ServiceKind.Running => BrushOf("#2FC7A4"),
                ServiceKind.Starting => BrushOf("#F0A93B"),
                ServiceKind.Error => BrushOf("#F2685E"),
                _ => BrushOf("#7C8291"),
            },
        };
    }

    static Brush BrushOf(string hex)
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
    public Brush Foreground => IsError ? BrushOf("#FF7B70") : BrushOf("#F3F4F8");

    static Brush BrushOf(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        if (brush.CanFreeze) brush.Freeze();
        return brush;
    }
}
