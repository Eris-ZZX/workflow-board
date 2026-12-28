namespace WorkflowBoard.Core.Board;

/// <summary>
/// In-process board backend: load/hot-reload repos.yaml, 30s aggregation cache, visible repo list.
/// </summary>
public sealed class BoardService
{
    readonly string _configPath;
    readonly GitHubClient _github;
    readonly IssueCollector _collector;
    readonly Func<DateTimeOffset> _now;
    readonly Func<string?> _doneClosedDaysEnv;
    readonly object _gate = new();

    BoardConfig _config;
    BoardSnapshot? _boardCache;
    DateTimeOffset _boardCacheAt;
    Exception? _cacheError;
    bool _inFlight;
    List<VisibleRepo>? _repoListCache;
    DateTimeOffset _repoListAt;

    public BoardService(
        string configPath,
        GitHubClient github,
        Func<DateTimeOffset>? now = null,
        Func<string?>? doneClosedDaysEnv = null)
    {
        _configPath = configPath;
        _github = github;
        _collector = new IssueCollector(github);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _doneClosedDaysEnv = doneClosedDaysEnv ?? (() => Environment.GetEnvironmentVariable("DONE_CLOSED_DAYS"));
        _config = ReposConfigLoader.LoadChecked(_configPath, _doneClosedDaysEnv());
    }

    public BoardConfig Config
    {
        get { lock (_gate) return _config; }
    }

    public string ConfigPath => _configPath;

    public BoardConfig Reload()
    {
        lock (_gate)
        {
            _config = ReposConfigLoader.LoadChecked(_configPath, _doneClosedDaysEnv());
            _boardCache = null;
            _cacheError = null;
            _boardCacheAt = default;
            return _config;
        }
    }

    public void ClearMemoryCache()
    {
        lock (_gate)
        {
            _boardCache = null;
            _cacheError = null;
            _boardCacheAt = default;
            _repoListCache = null;
            _repoListAt = default;
        }
    }

    /// <summary>Re-read disk if the file changed (manual edits / hot reload).</summary>
    public BoardConfig ReloadIfChanged()
    {
        return Reload();
    }

    public SaveReposResult SaveAndReload(IReadOnlyList<DesiredRepo> desired)
    {
        SaveReposResult saved;
        try
        {
            saved = ReposYamlStore.Save(_configPath, desired);
        }
        catch
        {
            throw;
        }

        try
        {
            Reload();
            return saved;
        }
        catch (Exception err)
        {
            try
            {
                ReposYamlStore.WriteAtomic(_configPath, saved.Original);
                Reload();
            }
            catch
            {
                // keep original error
            }
            throw new BoardException($"新配置无法加载，已回滚: {err.Message}");
        }
    }

    public async Task<BoardSnapshot> GetBoardAsync(bool force = false, CancellationToken ct = default)
    {
        BoardSnapshot? cached;
        BoardConfig config;
        lock (_gate)
        {
            var now = _now();
            if (!force && _boardCache != null && (now - _boardCacheAt).TotalMilliseconds < BoardConstants.BoardCacheTtlMs)
            {
                var hit = CloneSnapshot(_boardCache);
                hit.Cached = true;
                return hit;
            }
            if (_inFlight && _boardCache != null)
            {
                var hit = CloneSnapshot(_boardCache);
                hit.Cached = true;
                return hit;
            }
            _inFlight = true;
            cached = _boardCache;
            config = _config;
        }

        try
        {
            var issues = await _collector.CollectAsync(config, ct: ct).ConfigureAwait(false);
            var board = BoardAggregator.BuildBoard(config, issues, _now());
            lock (_gate)
            {
                _boardCache = board;
                _cacheError = null;
                _boardCacheAt = _now();
            }
            return CloneSnapshot(board);
        }
        catch (Exception err)
        {
            lock (_gate)
            {
                _cacheError = err;
                if (cached != null)
                {
                    var stale = CloneSnapshot(cached);
                    stale.Cached = true;
                    return stale;
                }
            }
            throw;
        }
        finally
        {
            lock (_gate) _inFlight = false;
        }
    }

    public async Task<List<VisibleRepo>> ListVisibleReposAsync(string? owner = null, bool force = false, CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (!force && _repoListCache != null && (_now() - _repoListAt).TotalMilliseconds < BoardConstants.RepoListTtlMs)
                return _repoListCache.Select(CloneRepo).ToList();
        }

        var items = await _github.ListVisibleReposAsync(owner ?? Environment.GetEnvironmentVariable("GITHUB_DEFAULT_OWNER") ?? "Eris-ZZX", 3, ct)
            .ConfigureAwait(false);
        lock (_gate)
        {
            _repoListCache = items;
            _repoListAt = _now();
            var tracked = _config.Repos.Select(r => $"{r.Owner}/{r.Repo}".ToLowerInvariant()).ToHashSet();
            foreach (var item in items)
                item.Tracked = tracked.Contains(item.FullName.ToLowerInvariant());
            return items.Select(CloneRepo).ToList();
        }
    }

    public object Health()
    {
        var cfg = ReposConfigLoader.Load(_configPath, _doneClosedDaysEnv());
        lock (_gate)
        {
            return new
            {
                ok = true,
                repos = cfg.Repos.Select(r => new { id = r.Id, repo = $"{r.Owner}/{r.Repo}" }),
                columns = cfg.Columns.Count,
                doneClosedDays = cfg.DoneClosedDays,
                tokenSet = !string.IsNullOrEmpty(GitHubClient.ReadTokenFromEnv()),
                cached = _boardCache != null,
                cacheAgeMs = _boardCache != null ? (long)(_now() - _boardCacheAt).TotalMilliseconds : (long?)null,
            };
        }
    }

    static BoardSnapshot CloneSnapshot(BoardSnapshot src) => new()
    {
        Ok = src.Ok,
        FetchedAt = src.FetchedAt,
        Total = src.Total,
        Cached = src.Cached,
        Columns = src.Columns.Select(c => new BoardColumn
        {
            Key = c.Key,
            Title = c.Title,
            Label = c.Label,
            Rows = c.Rows.ToList(),
        }).ToList(),
    };

    static VisibleRepo CloneRepo(VisibleRepo r) => new()
    {
        Owner = r.Owner,
        Repo = r.Repo,
        FullName = r.FullName,
        Description = r.Description,
        Private = r.Private,
        Fork = r.Fork,
        Archived = r.Archived,
        HtmlUrl = r.HtmlUrl,
        DefaultBranch = r.DefaultBranch,
        PushedAt = r.PushedAt,
        UpdatedAt = r.UpdatedAt,
        Tracked = r.Tracked,
    };
}
