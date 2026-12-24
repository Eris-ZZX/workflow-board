using System.Text.Json;

namespace WorkflowBoard.Core.Services;

/// <summary>
/// Loads services.json. Corrupt JSON keeps the last successful list and exposes LastError.
/// </summary>
public sealed class ServiceConfig
{
    List<ServiceDef>? _lastGood;
    public string LastError { get; private set; } = "";

    public List<ServiceDef> Load(string path)
    {
        var list = new List<ServiceDef>();
        if (!File.Exists(path)) return list;

        JsonDocument doc;
        try
        {
            var text = File.ReadAllText(path);
            doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (Exception ex)
        {
            LastError = Sanitize(ex.Message);
            return Clone(_lastGood) ?? list;
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                LastError = "顶层不是数组";
                return Clone(_lastGood) ?? list;
            }

            try
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    var s = new ServiceDef
                    {
                        Key = Str(el, "key"),
                        Name = Str(el, "name"),
                        Description = Str(el, "description"),
                        Group = Str(el, "group"),
                        Port = Int(el, "port"),
                        Dir = Str(el, "dir"),
                        Cmd = Str(el, "cmd"),
                        StopCmd = Str(el, "stopCmd"),
                    };
                    if (s.Name.Length == 0) s.Name = s.Key;
                    if (el.TryGetProperty("env", out var env) && env.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var p in env.EnumerateObject())
                            s.Env[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() ?? "" : p.Value.ToString();
                    }
                    if (el.TryGetProperty("deps", out var deps) && deps.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var d in deps.EnumerateArray())
                        {
                            var ds = d.ValueKind == JsonValueKind.String ? d.GetString() : d.ToString();
                            if (!string.IsNullOrEmpty(ds)) s.Deps.Add(ds);
                        }
                    }
                    if (s.Key.Length > 0) list.Add(s);
                }
            }
            catch (Exception ex)
            {
                LastError = Sanitize(ex.Message);
                return Clone(_lastGood) ?? list;
            }
        }

        var keys = list.Select(x => x.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var s in list) s.Deps = s.Deps.Where(keys.Contains).ToList();

        LastError = "";
        _lastGood = Clone(list);
        return list;
    }

    static string Str(JsonElement el, string name) =>
        el.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ToString())
            : "";

    static int Int(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        return int.TryParse(v.ToString(), out var p) ? p : 0;
    }

    static List<ServiceDef>? Clone(List<ServiceDef>? src) =>
        src?.Select(s => new ServiceDef
        {
            Key = s.Key,
            Name = s.Name,
            Description = s.Description,
            Group = s.Group,
            Port = s.Port,
            Dir = s.Dir,
            Cmd = s.Cmd,
            StopCmd = s.StopCmd,
            Env = new Dictionary<string, string>(s.Env, StringComparer.Ordinal),
            Deps = s.Deps.ToList(),
        }).ToList();

    static string Sanitize(string message) => message.Replace('\n', ' ').Replace('\r', ' ');
}
