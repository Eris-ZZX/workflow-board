using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WorkflowBoard;

/// <summary>
/// 「配置跟踪仓」弹窗的可选框：勾选状态是唯一真值，其余字段只用于展示。
/// </summary>
public sealed class RepoPickVm : INotifyPropertyChanged
{
    private bool _isChecked;
    private string _description = "";
    private string? _pushedAt;

    public string Owner { get; init; } = "";
    public string Repo { get; init; } = "";
    public string FullName => string.IsNullOrWhiteSpace(Owner) ? Repo : $"{Owner}/{Repo}";

    public string Description
    {
        get => _description;
        private set
        {
            if (_description == value) return;
            _description = value;
            Raise(nameof(Description));
            Raise(nameof(MetaText));
            Raise(nameof(ToolTipText));
        }
    }

    public string? PushedAt
    {
        get => _pushedAt;
        private set
        {
            if (_pushedAt == value) return;
            _pushedAt = value;
            Raise(nameof(MetaText));
            Raise(nameof(ToolTipText));
        }
    }

    /// <summary>服务端（repos.yaml）里已跟踪，或本次打开时就是勾选状态。</summary>
    public bool InitiallyTracked { get; private set; }

    /// <summary>出现在 GET /api/github/repos 结果里；false 表示只在 repos.yaml 里（已跟踪但当前不可见）。</summary>
    public bool FromGithub { get; private set; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            Raise(nameof(IsChecked));
        }
    }

    /// <summary>本机已跟踪的仓先建条目（此时还没有 GitHub 侧数据）。</summary>
    internal void MarkTracked(string? name)
    {
        InitiallyTracked = true;
        IsChecked = true;
        if (!string.IsNullOrWhiteSpace(name)) Description = name!.Trim();
    }

    /// <summary>用服务端的可见仓数据补全展示字段（不动勾选状态）。</summary>
    internal void FillFrom(string? description, string? pushedAt, bool tracked)
    {
        if (!string.IsNullOrWhiteSpace(description) && Description.Length == 0) Description = description!;
        if (!string.IsNullOrWhiteSpace(pushedAt)) PushedAt = pushedAt;
        if (tracked && !InitiallyTracked) InitiallyTracked = true;
        if (FromGithub) return;
        FromGithub = true;
        Raise(nameof(Badges));
    }

    public string Badges
    {
        get
        {
            var parts = new List<string>();
            if (InitiallyTracked) parts.Add("已跟踪");
            if (!FromGithub) parts.Add("仅本机配置");
            return string.Join(" · ", parts);
        }
    }

    public string MetaText
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Description)) parts.Add(Description.Trim());
            var rel = RelativeTime(PushedAt);
            if (rel.Length > 0) parts.Add("最近推送 " + rel);
            return string.Join(" · ", parts);
        }
    }

    public string ToolTipText => string.IsNullOrWhiteSpace(MetaText) ? FullName : $"{FullName}\n{MetaText}";

    private static string RelativeTime(string? iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "";
        if (!DateTime.TryParse(iso, out var d)) return "";
        var age = DateTime.Now - d.ToLocalTime();
        if (age < TimeSpan.FromMinutes(2)) return "刚刚";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} 分钟前";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours} 小时前";
        if (age < TimeSpan.FromDays(30)) return $"{(int)age.TotalDays} 天前";
        return d.ToLocalTime().ToString("MM-dd");
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// 弹窗状态机：加载已跟踪列表 + 可见仓 → 勾选 → PUT /api/repos → 让主窗口刷新看板。
/// 失败一律把可读原因写进 <see cref="ErrorText"/>，不静默吞掉。
///
/// 关键约束：服务端分页返回，用户可能跨页勾选。已勾选的条目必须跨页/跨搜索结果保留，
/// 否则「搜索 A 勾上、再搜 B 勾上」会在保存时丢掉 A。这里用 _known 做全量登记，
/// Items 只放当前展示的子集。
/// </summary>
public sealed class RepoPickerViewModel : INotifyPropertyChanged
{
    private const int PageSize = 100;

    private readonly BoardClient _client;
    private readonly Func<Task> _reloadBoard;

    // 网络请求与状态变更串行化，避免「搜索刚发出去又点了加载更多」交叉改写 _known。
    private readonly SemaphoreSlim _gate = new(1, 1);

    private readonly Dictionary<string, RepoPickVm> _known = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _trackedKeys = new(StringComparer.OrdinalIgnoreCase);

    // 当前搜索结果里出现过的仓（决定列表展示哪些条目）。
    private readonly HashSet<string> _visibleKeys = new(StringComparer.OrdinalIgnoreCase);

    private string _query = "";
    private int _queryGen;
    private bool _isBusy;
    private bool _isSaving;
    private bool _isLoading;
    private string _status = "加载中…";
    private string? _errorText;
    private int _total;
    private bool _hasMore;
    private int _page = 1;

    public RepoPickerViewModel(BoardClient client, Func<Task> reloadBoard)
    {
        _client = client;
        _reloadBoard = reloadBoard;
    }

    /// <summary>当前展示的仓（已勾选在前）。</summary>
    public ObservableCollection<RepoPickVm> Items { get; } = new();

    public string Query
    {
        get => _query;
        set
        {
            if (_query == value) return;
            _query = value;
            Raise(nameof(Query));
            _ = SearchAsync();
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_isBusy == value) return;
            _isBusy = value;
            Raise(nameof(IsBusy));
            Raise(nameof(CanSave));
            Raise(nameof(CanLoadMore));
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (_isLoading == value) return;
            _isLoading = value;
            Raise(nameof(IsLoading));
            Raise(nameof(IsEmpty));
        }
    }

    public string Status
    {
        get => _status;
        private set
        {
            if (_status == value) return;
            _status = value;
            Raise(nameof(Status));
        }
    }

    public string? ErrorText
    {
        get => _errorText;
        private set
        {
            if (_errorText == value) return;
            _errorText = value;
            Raise(nameof(ErrorText));
            Raise(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorText);

    public bool HasMore
    {
        get => _hasMore;
        private set
        {
            if (_hasMore == value) return;
            _hasMore = value;
            Raise(nameof(HasMore));
            Raise(nameof(CanLoadMore));
        }
    }

    public bool CanLoadMore => HasMore && !IsBusy;

    /// <summary>列表空了且不在加载中 —— 显示「没有匹配的仓库」。</summary>
    public bool IsEmpty => Items.Count == 0 && !IsLoading;

    public bool CanSave => !IsBusy && !_isSaving && CheckedCount > 0;

    public int CheckedCount => _known.Values.Count(v => v.IsChecked);

    public string SaveText => _isSaving ? "保存中…" : $"保存（{CheckedCount} 个仓）";

    /// <summary>打开弹窗：先拉已跟踪列表（保证预勾选），再拉可见仓。</summary>
    public async Task LoadAsync(CancellationToken ct)
    {
        IsLoading = true;
        ErrorText = null;
        await _gate.WaitAsync(ct).ConfigureAwait(true);
        try
        {
            var tracked = await _client.GetTrackedReposAsync(ct).ConfigureAwait(true);
            _trackedKeys.Clear();
            _known.Clear();
            var trackedVms = new List<RepoPickVm>();
            foreach (var r in tracked.Repos ?? new List<TrackedRepoItem>())
            {
                var fullName = string.IsNullOrWhiteSpace(r.FullName)
                    ? $"{r.Owner}/{r.Repo}"
                    : r.FullName!;
                if (string.IsNullOrWhiteSpace(fullName) || fullName == "/") continue;
                var vm = new RepoPickVm { Owner = r.Owner ?? "", Repo = r.Repo ?? "" };
                vm.MarkTracked(r.Name);
                _trackedKeys.Add(fullName);
                _known[fullName] = vm;
                Watch(vm);
                trackedVms.Add(vm);
            }

            var gen = ++_queryGen;
            _page = 1;
            _visibleKeys.Clear();
            var res = await _client.GetGithubReposAsync(_query, _page, PageSize, ct).ConfigureAwait(true);
            if (gen == _queryGen)
            {
                ApplyPage(res.Items, append: false);
                _total = res.Total;
                HasMore = res.HasMore;
            }

            RebuildItems();
            UpdateStatus();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ErrorText = Describe(ex);
            Status = "加载失败";
            // 至少把已跟踪的仓显示出来，用户仍可取消勾选并保存。
            RebuildItems();
        }
        finally
        {
            _gate.Release();
            IsLoading = false;
        }
    }

    public async Task LoadMoreAsync(CancellationToken ct)
    {
        if (!CanLoadMore) return;
        var gen = _queryGen;
        await _gate.WaitAsync(ct).ConfigureAwait(true);
        IsBusy = true;
        try
        {
            var next = _page + 1;
            var res = await _client.GetGithubReposAsync(_query, next, PageSize, ct).ConfigureAwait(true);
            if (gen != _queryGen) return; // 期间换了搜索词：这页作废
            _page = next;
            ApplyPage(res.Items, append: true);
            _total = res.Total;
            HasMore = res.HasMore;
            RebuildItems();
            UpdateStatus();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ErrorText = Describe(ex);
        }
        finally
        {
            IsBusy = false;
            _gate.Release();
        }
    }

    private async Task SearchAsync()
    {
        // 每次改词都 +1：先发的请求即使后回来也会被丢弃，不会覆盖新结果。
        var gen = ++_queryGen;
        await _gate.WaitAsync().ConfigureAwait(true);
        IsBusy = true;
        try
        {
            var res = await _client.GetGithubReposAsync(_query, 1, PageSize, CancellationToken.None)
                .ConfigureAwait(true);
            if (gen != _queryGen) return;
            _page = 1;
            ApplyPage(res.Items, append: false);
            _total = res.Total;
            HasMore = res.HasMore;
            RebuildItems();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            if (gen == _queryGen) ErrorText = Describe(ex);
        }
        finally
        {
            IsBusy = false;
            _gate.Release();
        }
    }

    /// <summary>把一页结果合并进 _known；不替换已有实例，勾选状态因此不会被重排冲掉。</summary>
    private void ApplyPage(List<GithubRepoItem>? items, bool append)
    {
        if (!append) _visibleKeys.Clear();
        foreach (var r in items ?? new List<GithubRepoItem>())
        {
            var fullName = string.IsNullOrWhiteSpace(r.FullName) ? $"{r.Owner}/{r.Repo}" : r.FullName!;
            if (string.IsNullOrWhiteSpace(fullName) || fullName == "/") continue;
            _visibleKeys.Add(fullName);

            if (_known.TryGetValue(fullName, out var existing))
            {
                existing.FillFrom(r.Description, r.PushedAt, r.Tracked);
                continue;
            }

            var vm = new RepoPickVm { Owner = r.Owner ?? "", Repo = r.Repo ?? "" };
            vm.FillFrom(r.Description, r.PushedAt, r.Tracked || _trackedKeys.Contains(fullName));
            if (r.Tracked || _trackedKeys.Contains(fullName)) vm.IsChecked = true;
            _known[fullName] = vm;
            Watch(vm);
        }

        if (append) return;

        // 换页 / 换搜索词：本页之外、既没勾选也不在本机配置里的条目可以丢掉；
        // 勾选的与本机已跟踪的一律保留在 _known（保存时不能丢仓库），
        // 但只在无搜索词时才展示出来——有搜索词时列表应只显示命中项。
        foreach (var key in _known.Keys.ToList())
        {
            if (_visibleKeys.Contains(key)) continue;
            if (_known[key].IsChecked) continue;
            if (_trackedKeys.Contains(key)) continue;
            _known.Remove(key);
        }
    }

    private void Watch(RepoPickVm vm) => vm.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName != nameof(RepoPickVm.IsChecked)) return;
        Raise(nameof(CheckedCount));
        Raise(nameof(SaveText));
        Raise(nameof(CanSave));
    };

    private void RebuildItems()
    {
        Items.Clear();
        // 有搜索词时只展示命中项（保持搜索结果干净）；无搜索词时展示全部，
        // 包括本机已配置但当前 token 看不到的仓（否则用户没法取消它）。
        var showAll = string.IsNullOrWhiteSpace(_query);
        foreach (var vm in _known.Values
                     .Where(v => showAll || _visibleKeys.Contains(v.FullName))
                     .OrderByDescending(v => v.IsChecked)
                     .ThenBy(v => v.FullName, StringComparer.OrdinalIgnoreCase))
        {
            Items.Add(vm);
        }
        Raise(nameof(CheckedCount));
        Raise(nameof(SaveText));
        Raise(nameof(CanSave));
        Raise(nameof(IsEmpty));
    }

    private void UpdateStatus()
    {
        ErrorText = null;
        var shown = Items.Count;
        if (string.IsNullOrWhiteSpace(_query))
        {
            Status = _total > shown
                ? $"显示 {shown} / 共 {_total} 个仓（可继续加载）"
                : $"共 {shown} 个仓";
            return;
        }

        // 有搜索词时列表只显示命中项；勾选但未命中的仓另算一行提示，避免「怎么少了一个」。
        var hiddenChecked = _known.Values.Count(v => v.IsChecked && !_visibleKeys.Contains(v.FullName));
        Status = _total == 0
            ? $"没有匹配「{_query.Trim()}」的仓"
            : $"匹配 {_total} 个仓";
        if (hiddenChecked > 0) Status += $"（另有 {hiddenChecked} 个已勾选仓未参与搜索）";
    }

    /// <summary>保存：PUT 勾选结果 → 成功后让主窗口拉一次新看板。</summary>
    public async Task<bool> SaveAsync(CancellationToken ct)
    {
        var picked = _known.Values.Where(v => v.IsChecked).ToList();
        if (picked.Count == 0)
        {
            ErrorText = "至少保留一个跟踪仓";
            return false;
        }

        _isSaving = true;
        IsBusy = true;
        Raise(nameof(SaveText));
        ErrorText = null;
        Status = "保存中…";
        try
        {
            var req = new ReposPutRequest();
            foreach (var p in picked)
            {
                req.Repos.Add(new ReposPutItem { Owner = p.Owner, Repo = p.Repo });
            }

            var res = await _client.PutTrackedReposAsync(req, ct).ConfigureAwait(true);
            var added = res.Added?.Count ?? 0;
            var removed = res.Removed?.Count ?? 0;
            Status = $"已保存：新增 {added}、移除 {removed}，共 {(res.Repos?.Count ?? 0)} 个仓";

            _trackedKeys.Clear();
            foreach (var r in res.Repos ?? new List<TrackedRepoItem>())
            {
                var fullName = string.IsNullOrWhiteSpace(r.FullName) ? $"{r.Owner}/{r.Repo}" : r.FullName!;
                if (fullName.Length > 0) _trackedKeys.Add(fullName);
            }

            // 服务端已热重载，缓存也清了；这里再拉一次看板，让壳立刻反映新仓。
            await _reloadBoard().ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ErrorText = Describe(ex);
            Status = "保存失败";
            return false;
        }
        finally
        {
            _isSaving = false;
            IsBusy = false;
            Raise(nameof(SaveText));
            Raise(nameof(CanSave));
        }
    }

    /// <summary>把异常翻成「网络 / 401 / 校验」这类可读提示。</summary>
    private static string Describe(Exception ex) => ex switch
    {
        ReposApiException api when api.InnerException is not null
            => $"{api.Message}（{api.InnerException.Message}）",
        ReposApiException api => api.Message,
        _ => ex.Message,
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
