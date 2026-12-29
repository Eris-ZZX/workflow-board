using System.Text;

namespace WorkflowBoard.Core.Services;

/// <summary>
/// Atomic services.json writer: copy to .bak, write .tmp, then File.Replace.
/// Field order and 2-space indent stay hand-editable; Chinese is not escaped.
/// </summary>
public static class ServiceConfigWriter
{
    public static void Save(string path, IReadOnlyList<ServiceDef> defs)
    {
        var json = BuildJson(defs);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        try
        {
            if (File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
        }
        catch { /* backup is best-effort */ }

        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(false));

        if (File.Exists(path))
        {
            try { File.Replace(tmp, path, destinationBackupFileName: null); }
            catch
            {
                File.Copy(tmp, path, overwrite: true);
                try { File.Delete(tmp); } catch { /* ignore */ }
            }
        }
        else File.Move(tmp, path);
    }

    public static string BuildJson(IReadOnlyList<ServiceDef> defs)
    {
        var sb = new StringBuilder();
        sb.AppendLine("[");
        for (var i = 0; i < defs.Count; i++)
        {
            var d = defs[i];
            sb.AppendLine("  {");
            AppendField(sb, "key", d.Key, true);
            AppendField(sb, "name", d.Name, true);
            if (!string.IsNullOrEmpty(d.Description)) AppendField(sb, "description", d.Description, true);
            if (!string.IsNullOrEmpty(d.Group)) AppendField(sb, "group", d.Group, true);
            sb.AppendLine("    \"port\": " + d.Port + ",");
            AppendField(sb, "dir", d.Dir, true);
            AppendField(sb, "cmd", d.Cmd, true);
            if (!string.IsNullOrEmpty(d.StopCmd)) AppendField(sb, "stopCmd", d.StopCmd, true);
            if (d.StartTimeoutSec > 0)
                sb.AppendLine("    \"startTimeoutSec\": " + d.StartTimeoutSec + ",");

            if (d.Env != null && d.Env.Count > 0)
            {
                sb.AppendLine("    \"env\": {");
                var k = 0;
                foreach (var kv in d.Env)
                {
                    k++;
                    sb.Append("      ").Append(Quote(kv.Key)).Append(": ").Append(Quote(kv.Value));
                    sb.AppendLine(k < d.Env.Count ? "," : "");
                }
                sb.AppendLine("    },");
            }

            sb.Append("    \"deps\": [");
            for (var k = 0; k < d.Deps.Count; k++)
            {
                if (k > 0) sb.Append(", ");
                sb.Append(Quote(d.Deps[k]));
            }
            sb.AppendLine("]");
            sb.Append("  }");
            sb.AppendLine(i < defs.Count - 1 ? "," : "");
        }
        sb.AppendLine("]");
        return sb.ToString();
    }

    public static string MakeKey(string? name, IEnumerable<string>? existing)
    {
        var sb = new StringBuilder();
        foreach (var c in (name ?? "").ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_') sb.Append(c);
            else if (c is ' ' or '.' or '\\' or '/') sb.Append('-');
        }
        var k = sb.ToString().Trim('-');
        if (k.Length == 0) k = "service";
        if (k.Length > 40) k = k.Substring(0, 40).TrimEnd('-');

        var set = new HashSet<string>(existing ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(k)) return k;
        for (var i = 2; i < 1000; i++)
        {
            var cand = k + "-" + i;
            if (!set.Contains(cand)) return cand;
        }
        return k + "-" + DateTime.Now.Ticks;
    }

    static void AppendField(StringBuilder sb, string name, string value, bool trailingComma)
    {
        sb.Append("    ").Append(Quote(name)).Append(": ").Append(Quote(value ?? ""));
        sb.AppendLine(trailingComma ? "," : "");
    }

    static string Quote(string? s)
    {
        s ??= "";
        var sb = new StringBuilder(s.Length + 8);
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
