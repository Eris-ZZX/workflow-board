using System.Text;
using System.Text.Json;

namespace WorkflowBoard.Core.Services;

/// <summary>Cross-process start marks stored at logs/.starting.json.</summary>
public sealed class StartMarks
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly object _lock = new();

    public sealed class Entry
    {
        public string? StartedAt { get; set; }
        public int Timeout { get; set; }
        public string? Fail { get; set; }
    }

    public static string PathOf(string rootDir) => Path.Combine(rootDir, "logs", ".starting.json");

    public Dictionary<string, Entry> Load(string rootDir)
    {
        lock (_lock)
        {
            var map = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var p = PathOf(rootDir);
                if (!File.Exists(p)) return map;
                var raw = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(p, Encoding.UTF8), Json);
                if (raw != null)
                    foreach (var kv in raw) map[kv.Key] = kv.Value;
            }
            catch { /* corrupt marks are ignored */ }
            return map;
        }
    }

    public void Save(string rootDir, Dictionary<string, Entry> map)
    {
        lock (_lock)
        {
            try
            {
                var p = PathOf(rootDir);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllText(p, JsonSerializer.Serialize(map, Json), new UTF8Encoding(false));
            }
            catch { /* best-effort */ }
        }
    }

    public void Begin(string rootDir, string key, int timeoutSec)
    {
        var map = Load(rootDir);
        map[key] = new Entry { StartedAt = DateTime.Now.ToString("o"), Timeout = timeoutSec, Fail = null };
        Save(rootDir, map);
    }

    public void Clear(string rootDir, string key)
    {
        var map = Load(rootDir);
        if (map.Remove(key)) Save(rootDir, map);
    }

    public void Fail(string rootDir, string key, string reason)
    {
        var map = Load(rootDir);
        map[key] = new Entry { StartedAt = DateTime.Now.ToString("o"), Timeout = 0, Fail = reason };
        Save(rootDir, map);
    }
}
