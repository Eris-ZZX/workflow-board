using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WorkflowBoard;

/// <summary>
/// 读取 <c>linkedPRs</c>：服务端固定输出数字数组（如 <c>[62]</c>），
/// 这里同时容忍数字字符串（<c>["62"]</c>）与非数字噪声，遇到无法解析的项跳过而不是让整板反序列化失败。
/// 单个字段的类型偏差不应该拖垮整个看板——这正是「关单后仍显示鬼影」的根因。
/// </summary>
internal sealed class LinkedPrsConverter : JsonConverter<List<int>?>
{
    public override List<int>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;

        if (reader.TokenType != JsonTokenType.StartArray)
        {
            reader.Skip();
            return null;
        }

        var numbers = new List<int>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Number:
                    if (reader.TryGetInt32(out var n)) numbers.Add(n);
                    else if (reader.TryGetDouble(out var d)) numbers.Add((int)d);
                    break;

                case JsonTokenType.String:
                    var text = reader.GetString();
                    if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                        numbers.Add(parsed);
                    break;

                default:
                    reader.Skip();
                    break;
            }
        }
        return numbers;
    }

    public override void Write(Utf8JsonWriter writer, List<int>? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStartArray();
        foreach (var n in value) writer.WriteNumberValue(n);
        writer.WriteEndArray();
    }
}
