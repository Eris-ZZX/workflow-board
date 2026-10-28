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

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Status { get => _status; set => Set(ref _status, value); }
    public List<ColumnVm> Columns { get => _columns; set => Set(ref _columns, value); }
    public List<CardVm> Cards { get => _cards; set => Set(ref _cards, value); }
    public string ExpandedTitle { get => _expandedTitle; set => Set(ref _expandedTitle, value); }
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    public bool HasData { get => _hasData; set => Set(ref _hasData, value); }

    private BoardData? _lastBoard;

    public void ApplyBoard(BoardData? board)
    {
        _lastBoard = board;
        if (board is null)
        {
            HasData = false;
            return;
        }
        HasData = true;
        Columns = (board.Columns ?? new()).Select(c => new ColumnVm
        {
            Key = c.Key ?? "",
            Title = c.Title ?? c.Key ?? "",
            CountText = (c.Rows?.Count ?? 0).ToString(),
        }).ToList();

        if (IsExpanded) RefreshCards();
    }

    public void RefreshCards()
    {
        var col = (_lastBoard?.Columns ?? new()).FirstOrDefault(c => c.Key == _expandedKey);
        Cards = (col?.Rows ?? new()).Select(ToCard).ToList();
    }

    private string _expandedKey = "";

    public void ToggleExpand(string key)
    {
        if (IsExpanded && _expandedKey == key)
        {
            // 再点同行：收回
            IsExpanded = false;
            Cards = new();
            return;
        }
        _expandedKey = key;
        var vm = Columns.FirstOrDefault(c => c.Key == key);
        ExpandedTitle = vm?.Title ?? key;
        IsExpanded = true;
        RefreshCards();
    }

    public void Collapse()
    {
        IsExpanded = false;
        Cards = new();
    }

    private static CardVm ToCard(IssueRow r) => new()
    {
        Title = $"#{r.Number} {r.Title}".Trim(),
        MetaText = BuildMeta(r),
        Conclusion = r.Conclusion ?? "",
        Url = r.Url ?? "",
    };

    private static string BuildMeta(IssueRow r)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(r.RepoName)) parts.Add(r.RepoName);
        if (r.Assignees is { Count: > 0 }) parts.Add("@" + string.Join(" @", r.Assignees));
        if (r.LinkedPRs is { Count: > 0 }) parts.Add("PR#" + string.Join(" #", r.LinkedPRs));
        parts.Add("更新 " + (r.UpdatedAt ?? ""));
        return string.Join(" · ", parts);
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}