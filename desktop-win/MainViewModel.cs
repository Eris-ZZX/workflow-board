using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace WorkflowBoard;

/// <summary>一次轮询的结果状态；决定顶栏文案与配色。</summary>
public enum SyncState
{
    /// <summary>还没成功拉过（启动中）。</summary>
    Pending,
    /// <summary>最近一次拉取成功。</summary>
    Ok,
    /// <summary>最近一次拉取或反序列化失败。</summary>
    Failed,
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    private string _status = "连接中…";
    private List<ColumnVm> _columns = new();
    private List<CardVm> _cards = new();
    private string _expandedTitle = "";
    private bool _isExpanded;
    private bool _hasData;
    private string _expandedKey = "";
    private DateTime? _lastSyncedAt;
    private SyncState _syncState = SyncState.Pending;
    private string? _lastError;
    private string _spendText = "";
    private bool _spendFailed;
    private SpendRingVm _cursorRing = SpendRings.CursorPlaceholder();
    private List<SpendRingVm> _gatewayRings = new();
    private List<SpendRingVm> _rings = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Status { get => _status; set => Set(ref _status, value); }
    public List<ColumnVm> Columns { get => _columns; set => Set(ref _columns, value); }
    public List<CardVm> Cards { get => _cards; set => Set(ref _cards, value); }
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool HasData { get => _hasData; set => Set(ref _hasData, value); }

    public bool ShowEmpty => IsExpanded && Cards.Count == 0;

    public string ExpandedHeader => IsExpanded ? $"{_expandedTitle} · {Cards.Count}" : "";

    public SyncState SyncState
    {
        get => _syncState;
        private set
        {
            if (_syncState == value) return;
            _syncState = value;
            Raise(nameof(SyncState));
            Raise(nameof(SyncText));
            Raise(nameof(SyncFailed));
        }
    }

    /// <summary>失败态用于顶栏标红，成功/未同步时不做强调。</summary>
    public bool SyncFailed => _syncState == SyncState.Failed;

    /// <summary>展开顶栏第二行：花费短文案，或失败原因。与看板同步态无关。</summary>
    public string SpendText
    {
        get => _spendText;
        private set
        {
            if (_spendText == value) return;
            _spendText = value;
            Raise(nameof(SpendText));
            Raise(nameof(SpendToolTip));
        }
    }

    /// <summary>花费失败单独标红，不改 <see cref="SyncState"/>。</summary>
    public bool SpendFailed
    {
        get => _spendFailed;
        private set
        {
            if (_spendFailed == value) return;
            _spendFailed = value;
            Raise(nameof(SpendFailed));
            Raise(nameof(SpendToolTip));
        }
    }

    public string SpendToolTip => SpendFailed
        ? SpendText
        : (SpendText.Length == 0 ? "" : "Grok Bot · Cursor（含云端智能体）· 支出限额");

    /// <summary>最近一次失败原因（成功后会清空）。</summary>
    public string? LastError
    {
        get => _lastError;
        private set
        {
            if (_lastError == value) return;
            _lastError = value;
            Raise(nameof(LastError));
        }
    }

    /// <summary>
    /// 顶栏同步状态。失败时绝不再显示「已同步」——只报失败并保留上次成功时间供参考。
    /// </summary>
    public string SyncText
    {
        get
        {
            if (_syncState == SyncState.Failed)
            {
                return _lastSyncedAt is null
                    ? "拉取失败"
                    : $"拉取失败 · 上次 {ShortAge(_lastSyncedAt.Value)}";
            }

            if (_lastSyncedAt is null) return "未同步";

            var age = DateTime.Now - _lastSyncedAt.Value;
            if (age < TimeSpan.FromSeconds(45)) return "已同步 · 刚刚";
            if (age < TimeSpan.FromMinutes(60)) return $"已同步 · {(int)age.TotalMinutes} 分钟前";
            if (age < TimeSpan.FromHours(24)) return $"已同步 · {(int)age.TotalHours} 小时前";
            return "已同步 · " + _lastSyncedAt.Value.ToString("MM-dd HH:mm");
        }
    }

    private static string ShortAge(DateTime at)
    {
        var age = DateTime.Now - at;
        if (age < TimeSpan.FromMinutes(1)) return "刚刚";
        if (age < TimeSpan.FromMinutes(60)) return $"{(int)age.TotalMinutes} 分钟前";
        if (age < TimeSpan.FromHours(24)) return $"{(int)age.TotalHours} 小时前";
        return at.ToString("MM-dd HH:mm");
    }

    private BoardData? _lastBoard;

    /// <summary>未拿到数据前先铺固定的 5 行轨道，避免收起态出现空白窗。</summary>
    private static readonly (string Key, string Title)[] DefaultColumns =
    {
        ("backlog", "待办"),
        ("doing", "进行中"),
        ("review", "评审中"),
        ("done", "已完成"),
        ("blocked", "阻塞"),
    };

    public List<SpendRingVm> Rings
    {
        get => _rings;
        private set => Set(ref _rings, value);
    }

    public MainViewModel()
    {
        Columns = DefaultColumns
            .Select(c => new ColumnVm
            {
                Key = c.Key,
                Title = c.Title,
                ShortTitle = ShortLabel(c.Title),
                CountText = "–",
                Accent = Accents.For(c.Key),
            })
            .ToList();
        _rings = new List<SpendRingVm> { _cursorRing };
    }

    /// <summary>
    /// 成功路径：用最新 board 全量替换列与卡片。
    /// 注意：closed 的 wf:done 票在窗口期内仍会出现在 done 列（服务端行为），不会因关单消失。
    /// </summary>
    public void ApplyBoard(BoardData board)
    {
        _lastBoard = board;
        HasData = true;
        _lastSyncedAt = DateTime.Now;
        LastError = null;
        SyncState = SyncState.Ok;
        Status = "已同步";

        // 正在展开的列若在新 board 里已经不存在，就收起——否则会留下一个空的旧标题。
        // 注意：列仍存在但 rows 为空（关掉最后一张票）不算这种情况，应显示「暂无卡片」。
        if (IsExpanded && !ColumnExists(board, _expandedKey))
        {
            IsExpanded = false;
            _expandedKey = "";
            Cards = new();
        }

        RebuildColumns();
        RefreshCards();
        Raise(nameof(ExpandedHeader));
        Raise(nameof(ShowEmpty));
    }

    private static bool ColumnExists(BoardData board, string key) =>
        (board.Columns ?? new()).Any(c => c.Key == key);

    /// <summary>
    /// 失败路径：不改动已显示的列/卡片（避免闪成空白），但顶栏必须变成失败态，
    /// 让用户看得出「这是旧数据」。
    /// </summary>
    public void ApplyFailure(string message)
    {
        LastError = message;
        SyncState = SyncState.Failed;
        Status = string.IsNullOrWhiteSpace(message) ? "拉取失败" : "拉取失败: " + message;
    }

    /// <summary>
    /// 花费成功：只更新第二行短文案，不动看板的「已同步」。
    /// 没有可展示的数字时按失败处理，避免空行看起来像已经同步。
    /// </summary>
    public void ApplySpend(CursorSpendInfo? spend)
    {
        if (spend is { Ok: true })
        {
            var text = !string.IsNullOrWhiteSpace(spend.Text)
                ? spend.Text!
                : FormatSpend(spend.GrokBotSpend, spend.CursorSpend, spend.SpendLimit);
            if (text.Length > 0)
            {
                SpendFailed = false;
                SpendText = text;
                _cursorRing = SpendRings.FromSpend(spend, failed: false, error: null);
                PublishRings();
                return;
            }
        }

        SpendFailed = true;
        var err = spend?.Error;
        SpendText = string.IsNullOrWhiteSpace(err) ? "花费拉取失败" : err!;
        _cursorRing = SpendRings.FromSpend(spend, failed: true, error: SpendText);
        PublishRings();
    }

    /// <summary>花费请求本身抛错。不调用 <see cref="ApplyFailure"/>。</summary>
    public void ApplySpendFailure(string message)
    {
        SpendFailed = true;
        SpendText = string.IsNullOrWhiteSpace(message) ? "花费拉取失败" : message;
        _cursorRing = SpendRings.FromSpend(null, failed: true, error: SpendText);
        PublishRings();
    }

    /// <summary>网关圆环。失败只影响这些圆环，不改看板同步态。</summary>
    public void ApplyGateway(GatewayBalances? data)
    {
        if (data is { Ok: true })
        {
            var items = data.Items ?? new List<GatewayBalanceItem>();
            _gatewayRings = items.Select((item, i) => SpendRings.FromGateway(item, i)).ToList();
        }
        else
        {
            var err = data?.Error;
            _gatewayRings = new List<SpendRingVm>
            {
                SpendRings.GatewayError(string.IsNullOrWhiteSpace(err) ? "网关余额拉取失败" : err!),
            };
        }
        PublishRings();
    }

    private void PublishRings()
    {
        var next = new List<SpendRingVm> { _cursorRing };
        next.AddRange(_gatewayRings);
        Rings = next;
    }

    private static string FormatSpend(double? bot, double? cursor, double? limit)
    {
        if (bot is null || cursor is null) return "";
        return $"Bot {FormatUsd(bot)} · Cursor {FormatUsd(cursor)} · 限 {FormatUsd(limit)}";
    }

    private static string FormatUsd(double? value)
    {
        if (value is null || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) return "—";
        var cents = (long)Math.Round(value.Value * 100, MidpointRounding.AwayFromZero);
        var sign = cents < 0 ? "-" : "";
        var abs = Math.Abs(cents);
        var whole = abs / 100;
        var frac = abs % 100;
        return frac == 0 ? $"{sign}${whole}" : $"{sign}${whole}.{frac:00}";
    }

    /// <summary>还没拉过（启动探测阶段）时的状态文案。</summary>
    public void SetStatusOnly(string text)
    {
        Status = text;
        if (_syncState != SyncState.Failed) Raise(nameof(SyncText));
    }

    private void RebuildColumns()
    {
        var selected = IsExpanded ? _expandedKey : null;
        var source = _lastBoard?.Columns ?? new List<ColumnData>();
        var next = source.Select(c => new ColumnVm
        {
            Key = c.Key ?? "",
            Title = string.IsNullOrWhiteSpace(c.Title) ? c.Key ?? "" : c.Title!,
            ShortTitle = ShortLabel(c.Title ?? c.Key),
            CountText = (c.Rows?.Count ?? 0).ToString(),
            Accent = Accents.For(c.Key),
            IsSelected = selected is not null && selected == c.Key,
        }).ToList();

        // 轮询到相同内容时不替换列表：避免每 5 秒重建可视树、打断悬停与滚动。
        if (SameColumns(Columns, next)) return;
        Columns = next;
    }

    private static bool SameColumns(List<ColumnVm> a, List<ColumnVm> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Key != b[i].Key || a[i].Title != b[i].Title ||
                a[i].ShortTitle != b[i].ShortTitle || a[i].CountText != b[i].CountText ||
                a[i].IsSelected != b[i].IsSelected) return false;
        }
        return true;
    }

    /// <summary>收起态只有 40px 宽：标签压到两个汉字（进行中 → 进行，已完成 → 完成）。</summary>
    private static string ShortLabel(string? title)
    {
        var text = (title ?? "").Trim();
        return text.Length > 2 ? text[..2] : text;
    }

    public void RefreshCards()
    {
        var col = (_lastBoard?.Columns ?? new()).FirstOrDefault(c => c.Key == _expandedKey);
        var next = (col?.Rows ?? new()).Select(ToCard).ToList();
        if (!SameCards(Cards, next)) Cards = next;

        Raise(nameof(ExpandedHeader));
        Raise(nameof(ShowEmpty));
    }

    private static bool SameCards(List<CardVm> a, List<CardVm> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Title != b[i].Title || a[i].MetaText != b[i].MetaText ||
                a[i].Conclusion != b[i].Conclusion || a[i].Url != b[i].Url) return false;
        }
        return true;
    }

    public void ToggleExpand(string key)
    {
        if (IsExpanded && _expandedKey == key)
        {
            Collapse();
            return;
        }
        _expandedKey = key;
        var vm = Columns.FirstOrDefault(c => c.Key == key);
        _expandedTitle = vm is null || vm.Title.Length == 0 ? key : vm.Title;
        IsExpanded = true;
        RebuildColumns();
        RefreshCards();
        Raise(nameof(ExpandedHeader));
    }

    public void Collapse()
    {
        IsExpanded = false;
        _expandedKey = "";
        Cards = new();
        RebuildColumns();
        Raise(nameof(ExpandedHeader));
        Raise(nameof(ShowEmpty));
    }

    private static CardVm ToCard(IssueRow r) => new()
    {
        Title = $"#{r.Number} {r.Title}".Trim(),
        MetaText = BuildMeta(r),
        Conclusion = r.Conclusion ?? "",
        Url = r.Url ?? "",
    };

    /// <summary>卡片副标题：仓库名 · 相对更新时间（closed 项追加「已关闭」提示）。</summary>
    private static string BuildMeta(IssueRow r)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(r.RepoName)) parts.Add(r.RepoName!);
        var rel = RelativeTime(r.UpdatedAt);
        if (rel.Length > 0) parts.Add(rel);
        if (string.Equals(r.State, "closed", StringComparison.OrdinalIgnoreCase)) parts.Add("已关闭");
        return string.Join(" · ", parts);
    }

    private static string RelativeTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "";
        if (!DateTime.TryParse(iso, out var d)) return "";
        var age = DateTime.Now - d.ToLocalTime();
        if (age < TimeSpan.FromMinutes(2)) return "刚刚";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes}m";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours}h";
        if (age < TimeSpan.FromDays(30)) return $"{(int)age.TotalDays}d";
        return d.ToLocalTime().ToString("MM-dd");
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    private void Raise(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
