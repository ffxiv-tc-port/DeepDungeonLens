using System;
using System.Text;
using System.Text.Json;

namespace DeepDungeonLens.util;

public static class JsonBytes
{
    /// <summary>舊插件寫的 JSON 可能帶 UTF-8 BOM，JsonDocument 不收，在這裡去掉。只給 JSON 用。</summary>
    public static JsonDocument Parse(ReadOnlyMemory<byte> data)
    {
        var bom = Encoding.UTF8.Preamble;
        return JsonDocument.Parse(data.Span.StartsWith(bom) ? data[bom.Length..] : data);
    }
}
