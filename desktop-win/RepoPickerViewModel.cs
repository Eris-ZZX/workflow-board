using System.Collections.ObjectModel;
using System.ComponentModel;
using WorkflowBoard.Core.Board;

namespace WorkflowBoard;

public sealed class RepoPickVm : INotifyPropertyChanged
{
    bool _isChecked;
    string _description = "";
    string? _pushedAt;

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

    public bool InitiallyTracked { get; private set; }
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

    internal void MarkTracked(string? name)
    {
        InitiallyTracked = true;
        IsChecked = true;
        if (!string.IsNullOrWhiteSpace(name)) Description = name!.Trim();
    }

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

    static string RelativeTime(string? iso)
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
    void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RepoPickerViewModel : INotifyPropertyChanged
{
    readonly BoardService _board;
    readonly Func<Task> _reloadBoard;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly Dictionary<string, RepoPickVm> _known = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _trackedKeys = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _visibleKeys = new(StringComparer.OrdinalIgnoreCase);

    string _query = "";
    bool _isBusy;
    bool _isSaving;
    bool _isLoading;
    string _status = "加载中…";
    string? _errorText;

    public RepoPickerViewModel(BoardService board, Func<Task> reloadBoard)
    {
        _board = board;
        _reloadBoard = reloadBoard;
    }

    public ObservableCollection<RepoPickVm> Items { get; } = new();

    public string Query
    {
        get => _query;
        set
        {
            if (_query == value) return;
            _query = value;
            Raise(nameof(Query));
            RebuildItems();
            UpdateStatus();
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
    public bool HasMore => false;
    public bool CanLoadMore => false;
    public bool IsEmpty => Items.Count == 0 && !IsLoading;
    public bool CanSave => !IsBusy && !_isSaving && CheckedCount > 0;
    public int CheckedCount => _known.Values.Count(v => v.IsChecked);
    public string SaveText => _isSaving ? "保存中…" : $"保存（{CheckedCount} 个仓）";

    public async Task LoadAsync(CancellationToken ct)
    {
        IsLoading = true;
        ErrorText = null;
        await _gate.WaitAsync(ct).ConfigureAwait(true);
        try
        {
            _board.Reload();
            _trackedKeys.Clear();
            _known.Clear();
            foreach (var r in _board.Config.Repos)
            {
                var fullName = $"{r.Owner}/{r.Repo}";
                if (string.IsNullOrWhiteSpace(r.Owner) || string.IsNullOrWhiteSpace(r.Repo)) continue;
                var vm = new RepoPickVm { Owner = r.Owner, Repo = r.Repo };
                vm.MarkTracked(r.Name);
                _trackedKeys.Add(fullName);
                _known[fullName] = vm;
                Watch(vm);
            }

            var visible = await _board.ListVisibleReposAsync(force: true, ct: ct).ConfigureAwait(true);
            ApplyVisible(visible);
            RebuildItems();
            UpdateStatus();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
            Status = "加载失败";
            RebuildItems();
        }
        finally
        {
            _gate.Release();
            IsLoading = false;
        }
    }

    public Task LoadMoreAsync(CancellationToken ct) => Task.CompletedTask;

    void ApplyVisible(List<VisibleRepo> items)
    {
        _visibleKeys.Clear();
        foreach (var r in items)
        {
            var fullName = string.IsNullOrWhiteSpace(r.FullName) ? $"{r.Owner}/{r.Repo}" : r.FullName;
            if (string.IsNullOrWhiteSpace(fullName) || fullName == "/") continue;
            _visibleKeys.Add(fullName);
            if (_known.TryGetValue(fullName, out var existing))
            {
                existing.FillFrom(r.Description, r.PushedAt, r.Tracked);
                continue;
            }
            var vm = new RepoPickVm { Owner = r.Owner, Repo = r.Repo };
            vm.FillFrom(r.Description, r.PushedAt, r.Tracked || _trackedKeys.Contains(fullName));
            if (r.Tracked || _trackedKeys.Contains(fullName)) vm.IsChecked = true;
            _known[fullName] = vm;
            Watch(vm);
        }
    }

    void Watch(RepoPickVm vm) => vm.PropertyChanged += (_, e) =>
    {
        if (e.PropertyName != nameof(RepoPickVm.IsChecked)) return;
        Raise(nameof(CheckedCount));
        Raise(nameof(SaveText));
        Raise(nameof(CanSave));
    };

    void RebuildItems()
    {
        Items.Clear();
        var q = _query.Trim();
        foreach (var vm in _known.Values
                     .Where(v => q.Length == 0
                         || v.FullName.Contains(q, StringComparison.OrdinalIgnoreCase)
                         || v.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                         || v.IsChecked
                         || _trackedKeys.Contains(v.FullName))
                     .OrderByDescending(v => v.IsChecked)
                     .ThenBy(v => v.FullName, StringComparer.OrdinalIgnoreCase))
        {
            if (q.Length > 0
                && !vm.FullName.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !vm.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !vm.IsChecked)
                continue;
            Items.Add(vm);
        }
        Raise(nameof(CheckedCount));
        Raise(nameof(SaveText));
        Raise(nameof(CanSave));
        Raise(nameof(IsEmpty));
    }

    void UpdateStatus()
    {
        ErrorText = null;
        Status = string.IsNullOrWhiteSpace(_query)
            ? $"共 {Items.Count} 个仓"
            : $"匹配 {Items.Count} 个仓";
    }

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
            var desired = picked.Select(p => new DesiredRepo { Owner = p.Owner, Repo = p.Repo }).ToList();
            var res = _board.SaveAndReload(desired);
            Status = $"已保存：新增 {res.Added.Count}、移除 {res.Removed.Count}，共 {_board.Config.Repos.Count} 个仓";
            await _reloadBoard().ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            ErrorText = ex.Message;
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

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
