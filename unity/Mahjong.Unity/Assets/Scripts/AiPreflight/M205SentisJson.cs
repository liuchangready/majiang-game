using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Mahjong.Unity.AiPreflight
{
    internal enum JsonKind
    {
        Null,
        Bool,
        Number,
        String,
        Array,
        Object
    }

    internal sealed class JsonNode
    {
        public JsonKind Kind { get; }
        public bool BoolValue { get; }
        public double NumberValue { get; }
        public string StringValue { get; }
        public List<JsonNode> ArrayItems { get; }
        public Dictionary<string, JsonNode> ObjectProps { get; }

        private JsonNode(
            JsonKind kind,
            bool boolValue = false,
            double numberValue = 0.0,
            string stringValue = null,
            List<JsonNode> arrayItems = null,
            Dictionary<string, JsonNode> objectProps = null)
        {
            Kind = kind;
            BoolValue = boolValue;
            NumberValue = numberValue;
            StringValue = stringValue;
            ArrayItems = arrayItems;
            ObjectProps = objectProps;
        }

        public static JsonNode Null() => new JsonNode(JsonKind.Null);
        public static JsonNode Bool(bool v) => new JsonNode(JsonKind.Bool, boolValue: v);
        public static JsonNode Number(double v) => new JsonNode(JsonKind.Number, numberValue: v);
        public static JsonNode String(string v) => new JsonNode(JsonKind.String, stringValue: v);
        public static JsonNode Array(List<JsonNode> items) => new JsonNode(JsonKind.Array, arrayItems: items);
        public static JsonNode Object(Dictionary<string, JsonNode> props) => new JsonNode(JsonKind.Object, objectProps: props);

        public bool IsNull => Kind == JsonKind.Null;

        public JsonNode GetProperty(string name)
        {
            if (Kind != JsonKind.Object || ObjectProps == null || !ObjectProps.TryGetValue(name, out JsonNode val))
            {
                throw new KeyNotFoundException("JSON property not found: " + name);
            }
            return val;
        }

        public bool TryGetProperty(string name, out JsonNode value)
        {
            if (Kind == JsonKind.Object && ObjectProps != null)
            {
                return ObjectProps.TryGetValue(name, out value);
            }
            value = null;
            return false;
        }

        public string GetString()
        {
            if (Kind == JsonKind.Null) return null;
            if (Kind != JsonKind.String) throw new InvalidOperationException("Expected JSON string, got " + Kind);
            return StringValue;
        }

        public bool GetBoolean()
        {
            if (Kind != JsonKind.Bool) throw new InvalidOperationException("Expected JSON bool, got " + Kind);
            return BoolValue;
        }

        public int GetInt32()
        {
            if (Kind != JsonKind.Number) throw new InvalidOperationException("Expected JSON number, got " + Kind);
            return checked((int)Math.Round(NumberValue));
        }

        public long GetInt64()
        {
            if (Kind != JsonKind.Number) throw new InvalidOperationException("Expected JSON number, got " + Kind);
            return checked((long)Math.Round(NumberValue));
        }

        public float GetSingle()
        {
            if (Kind != JsonKind.Number) throw new InvalidOperationException("Expected JSON number, got " + Kind);
            return (float)NumberValue;
        }

        public double GetDouble()
        {
            if (Kind != JsonKind.Number) throw new InvalidOperationException("Expected JSON number, got " + Kind);
            return NumberValue;
        }

        public List<JsonNode> EnumerateArray()
        {
            if (Kind != JsonKind.Array || ArrayItems == null)
            {
                throw new InvalidOperationException("Expected JSON array, got " + Kind);
            }
            return ArrayItems;
        }
    }

    internal static class M205SentisJson
    {
        public static JsonNode Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            int pos = 0;
            JsonNode node = ParseValue(json, ref pos);
            SkipWs(json, ref pos);
            if (pos != json.Length)
            {
                throw new FormatException("Trailing characters after JSON root at position " + pos);
            }
            return node;
        }

        private static JsonNode ParseValue(string s, ref int pos)
        {
            SkipWs(s, ref pos);
            if (pos >= s.Length) throw new FormatException("Unexpected end of JSON");

            char c = s[pos];
            if (c == '{') return ParseObject(s, ref pos);
            if (c == '[') return ParseArray(s, ref pos);
            if (c == '"') return JsonNode.String(ParseString(s, ref pos));
            if (c == 't')
            {
                ExpectLiteral(s, ref pos, "true");
                return JsonNode.Bool(true);
            }
            if (c == 'f')
            {
                ExpectLiteral(s, ref pos, "false");
                return JsonNode.Bool(false);
            }
            if (c == 'n')
            {
                ExpectLiteral(s, ref pos, "null");
                return JsonNode.Null();
            }
            if (c == '-' || (c >= '0' && c <= '9'))
            {
                return JsonNode.Number(ParseNumber(s, ref pos));
            }

            throw new FormatException($"Unexpected character '{c}' at pos {pos}");
        }

        private static JsonNode ParseObject(string s, ref int pos)
        {
            pos++; // '{'
            var dict = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == '}')
            {
                pos++;
                return JsonNode.Object(dict);
            }

            while (true)
            {
                SkipWs(s, ref pos);
                if (pos >= s.Length || s[pos] != '"') throw new FormatException("Expected string key at pos " + pos);
                string key = ParseString(s, ref pos);
                SkipWs(s, ref pos);
                if (pos >= s.Length || s[pos] != ':') throw new FormatException("Expected ':' at pos " + pos);
                pos++;
                JsonNode val = ParseValue(s, ref pos);
                dict[key] = val;
                SkipWs(s, ref pos);
                if (pos >= s.Length) throw new FormatException("Unterminated JSON object");
                if (s[pos] == '}')
                {
                    pos++;
                    return JsonNode.Object(dict);
                }
                if (s[pos] != ',') throw new FormatException("Expected ',' or '}' at pos " + pos);
                pos++;
            }
        }

        private static JsonNode ParseArray(string s, ref int pos)
        {
            pos++; // '['
            var list = new List<JsonNode>();
            SkipWs(s, ref pos);
            if (pos < s.Length && s[pos] == ']')
            {
                pos++;
                return JsonNode.Array(list);
            }

            while (true)
            {
                list.Add(ParseValue(s, ref pos));
                SkipWs(s, ref pos);
                if (pos >= s.Length) throw new FormatException("Unterminated JSON array");
                if (s[pos] == ']')
                {
                    pos++;
                    return JsonNode.Array(list);
                }
                if (s[pos] != ',') throw new FormatException("Expected ',' or ']' at pos " + pos);
                pos++;
            }
        }

        private static string ParseString(string s, ref int pos)
        {
            pos++; // '"'
            int simpleStart = pos;
            while (pos < s.Length)
            {
                char ch = s[pos];
                if (ch == '"')
                {
                    string fast = s.Substring(simpleStart, pos - simpleStart);
                    pos++;
                    return fast;
                }
                if (ch == '\\') break;
                pos++;
            }

            var sb = new StringBuilder();
            if (pos > simpleStart)
            {
                sb.Append(s, simpleStart, pos - simpleStart);
            }

            while (pos < s.Length)
            {
                char ch = s[pos++];
                if (ch == '"') return sb.ToString();
                if (ch != '\\')
                {
                    sb.Append(ch);
                    continue;
                }
                if (pos >= s.Length) throw new FormatException("Unterminated escape sequence");
                char esc = s[pos++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (pos + 4 > s.Length) throw new FormatException("Incomplete \\u escape");
                        int code = int.Parse(s.Substring(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        sb.Append((char)code);
                        pos += 4;
                        break;
                    default:
                        throw new FormatException("Invalid escape character \\" + esc);
                }
            }

            throw new FormatException("Unterminated JSON string");
        }

        private static double ParseNumber(string s, ref int pos)
        {
            int start = pos;
            while (pos < s.Length)
            {
                char c = s[pos];
                if ((c >= '0' && c <= '9') || c == '-' || c == '+' || c == '.' || c == 'e' || c == 'E')
                {
                    pos++;
                }
                else
                {
                    break;
                }
            }
            string slice = s.Substring(start, pos - start);
            return double.Parse(slice, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private static void ExpectLiteral(string s, ref int pos, string literal)
        {
            if (pos + literal.Length > s.Length || string.CompareOrdinal(s, pos, literal, 0, literal.Length) != 0)
            {
                throw new FormatException($"Expected '{literal}' at pos {pos}");
            }
            pos += literal.Length;
        }

        private static void SkipWs(string s, ref int pos)
        {
            while (pos < s.Length)
            {
                char c = s[pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') pos++;
                else break;
            }
        }

        public static string EscapeString(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ')
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
