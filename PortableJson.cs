using System;
using System.Collections.Generic;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

// The existing settings contain strings and a second JSON document for profiles.
// Health checks and SSE messages use dictionaries, lists and boolean values.
internal sealed class PortableJson
{
    static readonly JsonSerializerOptions Options = new() {
        PropertyNameCaseInsensitive = true, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
    };
    public int MaxJsonLength { get; init; } = 16 * 1024 * 1024;

    public string Serialize<T>(T value)
    {
        string s = JsonSerializer.Serialize(value, Options);
        if (s.Length > MaxJsonLength) throw new InvalidOperationException("JSON 内容过长。");
        return s;
    }

    public T Deserialize<T>(string s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (s.Length > MaxJsonLength) throw new ArgumentException("JSON 内容过长。");
        try {
            if (typeof(T) != typeof(Dictionary<string, object>))
                return JsonSerializer.Deserialize<T>(s, Options);
            using var doc = JsonDocument.Parse(s);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("服务返回的内容不是 JSON 对象。");
            return (T)Read(doc.RootElement);
        } catch (JsonException ex) { throw new ArgumentException("无法解析 JSON。", ex); }
    }

    static object Read(JsonElement e)
    {
        switch (e.ValueKind) {
            case JsonValueKind.Object:
                var obj = new Dictionary<string, object>();
                foreach (var p in e.EnumerateObject()) obj[p.Name] = Read(p.Value);
                return obj;
            case JsonValueKind.Array:
                var list = new List<object>();
                foreach (var item in e.EnumerateArray()) list.Add(Read(item));
                return list;
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.String: return e.GetString();
            case JsonValueKind.Number:
                if (e.TryGetInt64(out long l)) return l;
                return e.GetDouble();
            default: return null;
        }
    }
}
