using System;
using System.IO;
using System.Linq;
using System.Text.Json;

sealed class JavaScriptSerializer
{
    public int MaxJsonLength { get; set; } = 2_097_152;
    public int RecursionLimit { get; set; } = 100;

    public object DeserializeObject(string source)
    {
        if (source.Length > MaxJsonLength)
            throw new InvalidDataException("Ответ превышает допустимый размер.");
        try
        {
            using var document = JsonDocument.Parse(source, new JsonDocumentOptions { MaxDepth = RecursionLimit });
            return ConvertElement(document.RootElement);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("Некорректный JSON.", nameof(source), ex);
        }
    }

    public string Serialize(object value) => JsonSerializer.Serialize(value);

    static object ConvertElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().ToDictionary(p => p.Name, p => ConvertElement(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().Select(ConvertElement).ToArray(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number when element.TryGetInt32(out int small) => (object)small,
        JsonValueKind.Number when element.TryGetInt64(out long large) => (object)large,
        JsonValueKind.Number => element.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };
}
