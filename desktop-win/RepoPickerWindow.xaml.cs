using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace WorkflowBoard;

public partial class RepoPickerWindow : Window, INotifyPropertyChanged
{
    private readonly BoardClient _client;
    private readonly CancellationTokenSource _life = new();
    private readonly Dictionary<string, RepoRef> _selected = new(StringComparer.Ordinal);
    private readonly HashSet<string> _savedKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _rowKeys = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _debounce;

    private CancellationTokenSource? _fetchCts;
    private int _fetchGen;
    private int _page;
    private bool _loaded;
    private string _query = "";
    private string _statusText = "正在读取…";
    private string _errorText = "";
    private string _saveLabel = "保存";
    private bool _isBusy;
    private bool _isSaving;
    private bool _hasMore;
    private bool _isEmpty;

    public RepoPickerWindow(BoardClient client)
    {
        _client = client;
        DataContext = this;
        InitializeComponent();

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(280) };
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            await FetchPageAsync(reset: true);
        };

        Loaded += async (_, _) =>
        {
            _loaded = true;
            await InitializeAsync();
        };
        Closed += (_, _) =>
        {
            _debounce.Stop();
            _life.Cancel();
            _fetchCts?.Cancel();
        };
    }

    public ObservableCollection<RepoRowVm> Rows { get; } = new();

    public string Query
    {
        get => _query;
        set
        {
            if (_query == value) return;
            _query = value ?? "";
            Notify();
            Notify(nameof(HasQuery));
            if (!_loaded) return;
            _debounce.Stop();
            _debounce.Start();
        }
    }

    public bool HasQuery => !string.IsNullOrEmpty(_query);
    public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (!Set(ref _errorText, value)) return;
            Notify(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(_errorText);
    public string SaveLabel { get => _saveLabel; private set => Set(ref _saveLabel, value); }
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!Set(ref _isBusy, value)) return;
            Notify(nameof(CanSave));
        }
    }
    public bool IsSaving
    {
        get => _isSaving;
        private set
        {
            if (!Set(ref _isSaving, value)) return;
            Notify(nameof(CanSave));
            Notify(nameof(CanDismiss));
        }
    }

    public bool HasMore { get => _hasMore; private set => Set(ref _hasMore, value); }
    public bool IsEmpty { get => _isEmpty; private set => Set(ref _isEmpty, value); }
    public bool CanSave => !IsBusy && !IsSaving && _selected.Count > 0;
    public bool CanDismiss => !IsSaving;

    public event PropertyChangedEventHandler? PropertyChanged;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var src = PresentationSource.FromVisual(this) as HwndSource;
        if (src is not null) NativeMethods.ApplyDarkChrome(src.Handle);
    }

    private async Task InitializeAsync()
    {
        IsBusy = true;
        ErrorText = "";
        RefreshChrome();
        try
        {
            var tracked = await _client.GetTrackedReposAsync(_life.Token);
            Seed(tracked.Repos);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (RepoApiException ex)
        {
            ErrorText = ex.Message;
            IsBusy = false;
            RefreshChrome();
            return;
        }
        catch (Exception)
        {
            ErrorText = "网络错误：无法连接看板服务";
            IsBusy = false;
            RefreshChrome();
            return;
        }

        await FetchPageAsync(reset: true);
    }

    private void Seed(IEnumerable<TrackedRepoDto>? repos)
    {
        _selected.Clear();
        _savedKeys.Clear();
        foreach (var repo in repos ?? [])
        {
            if (string.IsNullOrWhiteSpace(repo.Owner) || string.IsNullOrWhiteSpace(repo.Repo)) continue;
            var key = KeyOf(repo.Owner, repo.Repo);
            _savedKeys.Add(key);
            _selected[key] = new RepoRef
            {
                Owner = repo.Owner!,
                Repo = repo.Repo!,
                Name = string.IsNullOrWhiteSpace(repo.Name) ? repo.Repo : repo.Name,
            };
        }
    }

    private async Task FetchPageAsync(bool reset)
    {
        var query = _query ?? "";
        var page = reset ? 1 : _page + 1;
        var gen = ++_fetchGen;
        _fetchCts?.Cancel();
        _fetchCts = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
        var ct = _fetchCts.Token;

        IsBusy = true;
        if (reset) ErrorText = "";
        RefreshChrome();
        try
        {
            var result = await _client.GetGithubReposAsync(query, page, ct);
            if (gen != _fetchGen) return;
            if (reset)
            {
                _page = 1;
                _rowKeys.Clear();
                Rows.Clear();
            }
            _page = result.Page > 0 ? result.Page : page;
            HasMore = result.HasMore;
            ErrorText = "";
            foreach (var repo in result.Repos ?? []) AddRow(repo);
        }
        catch (OperationCanceledException)
        {
            // 下一次搜索或关窗会取消上一次请求。
        }
        catch (RepoApiException ex)
        {
            if (gen != _fetchGen) return;
            ErrorText = ex.Message;
            if (reset)
            {
                HasMore = false;
                if (Rows.Count == 0) ShowSelectedAsRows();
            }
        }
        catch (Exception)
        {
            if (gen != _fetchGen) return;
            ErrorText = "网络错误：无法连接看板服务";
            if (reset)
            {
                HasMore = false;
                if (Rows.Count == 0) ShowSelectedAsRows();
            }
        }
        finally
        {
            if (gen == _fetchGen && !_life.IsCancellationRequested)
            {
                IsBusy = false;
                RefreshChrome();
            }
        }
    }

    private void ShowSelectedAsRows()
    {
        _rowKeys.Clear();
        Rows.Clear();
        foreach (var repo in _selected.Values)
        {
            AddRow(new GithubRepoDto
            {
                Owner = repo.Owner,
                Repo = repo.Repo,
                FullName = repo.Owner + "/" + repo.Repo,
                Tracked = true,
            });
        }
        HasMore = false;
    }

    private void AddRow(GithubRepoDto repo)
    {
        if (string.IsNullOrWhiteSpace(repo.Owner) || string.IsNullOrWhiteSpace(repo.Repo)) return;
        var key = KeyOf(repo.Owner, repo.Repo);
        if (!_rowKeys.Add(key)) return;
        var row = new RepoRowVm(
            key,
            repo.Owner!,
            repo.Repo!,
            string.IsNullOrWhiteSpace(repo.FullName) ? repo.Owner + "/" + repo.Repo : repo.FullName!,
            repo.Description ?? "",
            repo.Private,
            _selected.ContainsKey(key));
        row.CheckedChanged += OnRowChecked;
        Rows.Add(row);
    }

    private void OnRowChecked(RepoRowVm row)
    {
        if (row.IsChecked)
        {
            _selected[row.Key] = new RepoRef { Owner = row.Owner, Repo = row.Repo, Name = row.Repo };
        }
        else
        {
            _selected.Remove(row.Key);
        }
        RefreshChrome();
    }

    private void RefreshChrome()
    {
        StatusText = IsBusy
            ? "正在读取 GitHub 仓库…"
            : _selected.Count == 0
                ? "至少保留一个跟踪仓"
                : "已选 " + _selected.Count + " 个";
        IsEmpty = !IsBusy && Rows.Count == 0;
        SaveLabel = IsSaving ? "保存中…" : "保存";
        Notify(nameof(CanSave));
    }

    private async void LoadMore_Click(object sender, RoutedEventArgs e)
    {
        if (!HasMore || IsBusy || IsSaving) return;
        await FetchPageAsync(reset: false);
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!CanSave) return;
        if (_selected.Count == 0)
        {
            ErrorText = "至少保留一个跟踪仓";
            return;
        }

        IsSaving = true;
        ErrorText = "";
        RefreshChrome();
        try
        {
            await _client.SaveTrackedReposAsync(_selected.Values.ToList(), _life.Token);
            try
            {
                DialogResult = true;
            }
            catch (InvalidOperationException)
            {
                Close();
            }
        }
        catch (OperationCanceledException)
        {
            // 关窗取消。
        }
        catch (RepoApiException ex)
        {
            ErrorText = ex.Message;
        }
        catch (Exception ex)
        {
            ErrorText = "保存失败：" + ex.Message;
        }
        finally
        {
            if (!_life.IsCancellationRequested)
            {
                IsSaving = false;
                RefreshChrome();
            }
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => TryCloseDialog(false);

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        TryCloseDialog(false);
        e.Handled = true;
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _debounce.Stop();
        _ = FetchPageAsync(reset: true);
        e.Handled = true;
    }

    private void TryCloseDialog(bool accepted)
    {
        try
        {
            DialogResult = accepted;
        }
        catch (InvalidOperationException)
        {
            Close();
        }
    }

    private static string KeyOf(string? owner, string? repo) =>
        (owner ?? "").Trim().ToLowerInvariant() + "/" + (repo ?? "").Trim().ToLowerInvariant();

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }

    private void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RepoRowVm : INotifyPropertyChanged
{
    private bool _isChecked;

    internal RepoRowVm(string key, string owner, string repo, string fullName, string description, bool isPrivate, bool isChecked)
    {
        Key = key;
        Owner = owner;
        Repo = repo;
        FullName = fullName;
        Description = description ?? "";
        IsPrivate = isPrivate;
        _isChecked = isChecked;
    }

    public string Key { get; }
    public string Owner { get; }
    public string Repo { get; }
    public string FullName { get; }
    public string Description { get; }
    public bool IsPrivate { get; }
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (_isChecked == value) return;
            _isChecked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsChecked)));
            CheckedChanged?.Invoke(this);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action<RepoRowVm>? CheckedChanged;
}

public sealed class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
    {
        var flag = value is true;
        return flag ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
        => throw new NotSupportedException();
}
