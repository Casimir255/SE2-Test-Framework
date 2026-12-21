using System.Text;
using System.Text.Json;

namespace SE2.TestFramework.Mods;

/// <summary>A JSON value that knows where in the file it is.</summary>
internal sealed class JsonValue
{
    public JsonValueKind Kind;
    public int Offset;
    /// <summary>The text of a string, or a number as written.</summary>
    public string Text = "";
    public List<(string Name, int Offset, JsonValue Value)> Members = [];
    public List<JsonValue> Items = [];

    public JsonValue? this[string name]
    {
        get
        {
            foreach (var m in Members)
                if (m.Name == name)
                    return m.Value;
            return null;
        }
    }

    public string? String(string name) => this[name] is { Kind: JsonValueKind.String } v ? v.Text : null;

    public bool IsObject => Kind == JsonValueKind.Object;
}

internal sealed class JsonFileException(string message, int line) : Exception(message)
{
    public int Line => line;
}

/// <summary>Parses a file the way the game does: strict JSON, no comments, no trailing commas, no byte order mark.</summary>
internal sealed class JsonFile
{
    private readonly byte[] _bytes;
    private int[]? _lines;

    public JsonValue Root { get; }

    private JsonFile(byte[] bytes)
    {
        _bytes = bytes;
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
            throw new JsonFileException("Starts with a byte order mark, which the game can't read. Save it as UTF-8 without BOM.", 1);
        var reader = new Utf8JsonReader(bytes);
        try
        {
            reader.Read();
            Root = Value(ref reader);
            reader.Read(); // anything after the value throws
        }
        catch (JsonException ex)
        {
            int line = (int)(ex.LineNumber ?? 0) + 1;
            string what = ex.Message.Split(" LineNumber:")[0].TrimEnd();
            throw new JsonFileException($"Invalid JSON at line {line}, column {(ex.BytePositionInLine ?? 0) + 1}: {what}", line);
        }
        catch (InvalidOperationException ex) // broken UTF-8 or escapes in a string
        {
            int line = LineOf((int)reader.TokenStartIndex);
            throw new JsonFileException($"Invalid JSON at line {line}: {ex.Message}", line);
        }
    }

    public static JsonFile Read(string path) => new(File.ReadAllBytes(path));

    public static JsonFile Parse(string text) => new(Encoding.UTF8.GetBytes(text));

    public int LineOf(int offset)
    {
        if (_lines == null)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < _bytes.Length; i++)
                if (_bytes[i] == '\n')
                    starts.Add(i + 1);
            _lines = [.. starts];
        }
        int at = Array.BinarySearch(_lines, offset);
        return at >= 0 ? at + 1 : ~at;
    }

    public int LineOf(JsonValue value) => LineOf(value.Offset);

    private static JsonValue Value(ref Utf8JsonReader reader)
    {
        var value = new JsonValue { Offset = (int)reader.TokenStartIndex };
        switch (reader.TokenType)
        {
            case JsonTokenType.StartObject:
                value.Kind = JsonValueKind.Object;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    string name = reader.GetString()!;
                    int offset = (int)reader.TokenStartIndex;
                    reader.Read();
                    value.Members.Add((name, offset, Value(ref reader)));
                }
                break;
            case JsonTokenType.StartArray:
                value.Kind = JsonValueKind.Array;
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    value.Items.Add(Value(ref reader));
                break;
            case JsonTokenType.String:
                value.Kind = JsonValueKind.String;
                value.Text = reader.GetString()!;
                break;
            case JsonTokenType.Number:
                value.Kind = JsonValueKind.Number;
                value.Text = Encoding.UTF8.GetString(reader.ValueSpan);
                break;
            case JsonTokenType.True: value.Kind = JsonValueKind.True; break;
            case JsonTokenType.False: value.Kind = JsonValueKind.False; break;
            default: value.Kind = JsonValueKind.Null; break;
        }
        return value;
    }
}
