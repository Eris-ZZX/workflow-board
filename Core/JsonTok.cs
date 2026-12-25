using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace WorkflowBoard.Core;

public enum JsonTokKind
{
    Undefined,
    Object,
    Array,
    String,
    Number,
    True,
    False,
    Null,
}

public readonly struct JsonTokProperty
{
    public JsonTokProperty(string name, JsonTok value)
    {
        Name = name;
        Value = value;
    }

    public string Name { get; }
    public JsonTok Value { get; }
}

/// <summary>
/// Newtonsoft-backed stand-in for the previous <c>JsonElement</c> DOM so GitHub / spend
/// parsers keep the same field names, kinds, and numeric conversions on net48 and net10.
/// </summary>
public readonly struct JsonTok
{
    readonly JToken? _token;

    public JsonTok(JToken? token) => _token = token;

    public JsonTokKind ValueKind => KindOf(_token);

    public static JsonTok Parse(string json) => Parse(json, skipComments: false, allowTrailingCommas: false);

    public static JsonTok Parse(string json, bool skipComments, bool allowTrailingCommas)
    {
        using var reader = new JsonTextReader(new StringReader(json))
        {
            DateParseHandling = DateParseHandling.None,
        };
        _ = skipComments;
        _ = allowTrailingCommas;
        var token = JToken.ReadFrom(reader);
        if (reader.Read())
            throw new JsonReaderException("Additional text encountered after finished reading JSON content.");
        return new JsonTok(token);
    }

    public JsonTok Clone() => new(_token?.DeepClone());

    public bool TryGetProperty(string name, out JsonTok value)
    {
        if (_token is JObject obj && obj.TryGetValue(name, StringComparison.Ordinal, out var found))
        {
            value = new JsonTok(found);
            return true;
        }
        value = default;
        return false;
    }

    public string? GetString()
    {
        if (_token is null || _token.Type == JTokenType.Null) return null;
        if (_token.Type == JTokenType.String) return _token.Value<string>();
        throw new InvalidOperationException("JSON value is not a string.");
    }

    public bool TryGetInt32(out int value)
    {
        value = 0;
        if (_token is null || (_token.Type != JTokenType.Integer && _token.Type != JTokenType.Float))
            return false;
        try
        {
            if (_token.Type == JTokenType.Integer)
            {
                var n = _token.Value<long>();
                if (n < int.MinValue || n > int.MaxValue) return false;
                value = (int)n;
                return true;
            }
            var d = _token.Value<double>();
            if (d < int.MinValue || d > int.MaxValue || Math.Abs(d % 1) > double.Epsilon) return false;
            value = (int)d;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryGetDouble(out double value)
    {
        value = 0;
        if (_token is null || (_token.Type != JTokenType.Integer && _token.Type != JTokenType.Float))
            return false;
        try
        {
            value = _token.Value<double>();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public IEnumerable<JsonTok> EnumerateArray()
    {
        if (_token is not JArray arr)
            throw new InvalidOperationException("JSON value is not an array.");
        foreach (var item in arr)
            yield return new JsonTok(item);
    }

    public IEnumerable<JsonTokProperty> EnumerateObject()
    {
        if (_token is not JObject obj)
            throw new InvalidOperationException("JSON value is not an object.");
        foreach (var prop in obj.Properties())
            yield return new JsonTokProperty(prop.Name, new JsonTok(prop.Value));
    }

    public override string ToString()
    {
        if (_token is null) return "";
        return _token.Type switch
        {
            JTokenType.String => _token.Value<string>() ?? "",
            JTokenType.Integer or JTokenType.Float => Convert.ToString(((JValue)_token).Value, CultureInfo.InvariantCulture) ?? "",
            JTokenType.Boolean => _token.Value<bool>() ? "True" : "False",
            JTokenType.Null => "",
            JTokenType.Undefined => "",
            _ => _token.ToString(Formatting.None),
        };
    }

    static JsonTokKind KindOf(JToken? token)
    {
        if (token is null) return JsonTokKind.Undefined;
        return token.Type switch
        {
            JTokenType.Object => JsonTokKind.Object,
            JTokenType.Array => JsonTokKind.Array,
            JTokenType.String => JsonTokKind.String,
            JTokenType.Integer or JTokenType.Float => JsonTokKind.Number,
            JTokenType.Boolean => token.Value<bool>() ? JsonTokKind.True : JsonTokKind.False,
            JTokenType.Null => JsonTokKind.Null,
            JTokenType.Undefined => JsonTokKind.Undefined,
            _ => JsonTokKind.Undefined,
        };
    }
}

public static class JsonUtil
{
    public static readonly JsonSerializerSettings Web = new()
    {
        ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver(),
        NullValueHandling = NullValueHandling.Include,
        DateParseHandling = DateParseHandling.None,
    };

    public static readonly JsonSerializerSettings WebIndented = new()
    {
        ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver(),
        NullValueHandling = NullValueHandling.Include,
        Formatting = Formatting.Indented,
        DateParseHandling = DateParseHandling.None,
    };

    public static readonly JsonSerializerSettings Indented = new()
    {
        Formatting = Formatting.Indented,
        DateParseHandling = DateParseHandling.None,
    };

    public static string Serialize(object? value, JsonSerializerSettings? settings = null) =>
        JsonConvert.SerializeObject(value, settings ?? new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });

    public static byte[] SerializeToUtf8Bytes(object? value, JsonSerializerSettings? settings = null) =>
        System.Text.Encoding.UTF8.GetBytes(Serialize(value, settings));

    public static T? Deserialize<T>(string json, JsonSerializerSettings? settings = null) =>
        JsonConvert.DeserializeObject<T>(json, settings ?? new JsonSerializerSettings
        {
            DateParseHandling = DateParseHandling.None,
        });

    public static T? DeserializeUtf8<T>(byte[] utf8, JsonSerializerSettings? settings = null) =>
        Deserialize<T>(System.Text.Encoding.UTF8.GetString(utf8), settings);
}
