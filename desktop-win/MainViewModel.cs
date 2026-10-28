using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;

namespace WorkflowBoard;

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

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Status { get => _status; set => Set(ref _status, value); }
    public List<ColumnVm> Columns { get => _columns; set => Set(ref _columns, value); }
    public List<CardVm> Cards { get => _cards; set => Set(ref _cards, value); }
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool HasData { get => _hasData; set => Set(ref _hasData, value); }

    public bool ShowEmpty => IsExpanded && Cards.Count == 0;

    public string ExpandedHeader => IsExpanded ? $"{_expandedTitle} · {Cards.Count}" : "";

    /// <summary>顶栏同步状态：已同步 · 刚刚 / 已同步 · 3 分钟前 / 未同步。</summary>
    public string SyncText
    {
        get
        {
            if (_lastSyncedAt is null) return "未同步";
            var age = DateTime.Now - _lastSyncedAt.Value;
            if (age < TimeSpan.FromSeconds(45)) return "已同步 · 刚刚";
            if (age < TimeSpan.FromMinutes(60)) return $"已同步 · {(int)age.TotalMinutes} 分钟前";
            if (age < TimeSpan.FromHours(24)) return $"已同步 · {(int)age.TotalHours} 小时前";
            return _lastSyncedAt.Value.ToString("MM-dd HH:mm");
        }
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
    }

    public void ApplyBoard(BoardData? board)
    {
        _lastBoard = board;
        if (board is null)
        {
            HasData = false;
            return;
        }
        HasData = true;
        _lastSyncedAt = DateTime.Now;
        RebuildColumns();
        if (IsExpanded) RefreshCards();
        Raise(nameof(SyncText));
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

    /// <summary>卡片副标题：仓库名 · 相对更新时间。</summary>
    private static string BuildMeta(IssueRow r)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(r.RepoName)) parts.Add(r.RepoName!);
        var rel = RelativeTime(r.UpdatedAt);
        if (rel.Length > 0) parts.Add(rel);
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
