using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PlayTokenSdk
{
    static class Json
    {
        internal const string TimeFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
        const string HexDigits = "0123456789abcdef";
        const int MaxDepth = 32;
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        internal static string Event(StringBuilder sb, string name, IDictionary<string, object> properties, out string id, out int propertiesBytes)
        {
            var now = DateTime.UtcNow;
            Span<char> time = stackalloc char[32];
            now.TryFormat(time, out var timeLength, TimeFormat, Invariant);
            id = UuidV7(new DateTimeOffset(now).ToUnixTimeMilliseconds());
            sb.Clear().Append("{\"id\":\"").Append(id);
            AppendString(sb.Append("\",\"name\":"), name);
            sb.Append(",\"timestamp\":\"").Append(time.Slice(0, timeLength)).Append('"');
            var propertiesStart = sb.Length;
            if (properties != null && properties.Count > 0)
            {
                propertiesStart = sb.Append(",\"properties\":").Length;
                var separator = '{';
                foreach (var property in properties)
                {
                    if (property.Key == null) continue;
                    AppendString(sb.Append(separator), property.Key);
                    AppendValue(sb.Append(':'), property.Value);
                    separator = ',';
                }
                sb.Append(separator == '{' ? "{}" : "}");
            }
            var propertiesLength = sb.Length - propertiesStart;
            var json = sb.Append('}').ToString();
            propertiesBytes = Encoding.UTF8.GetByteCount(json.AsSpan(propertiesStart, propertiesLength));
            return json;
        }

        internal static string Object(params string[] namesAndValues)
        {
            var sb = new StringBuilder();
            for (var i = 0; i + 1 < namesAndValues.Length; i += 2)
                AppendString(AppendString(sb.Append(i == 0 ? '{' : ','), namesAndValues[i]).Append(':'), namesAndValues[i + 1]);
            return sb.Append('}').ToString();
        }

        internal static string Strings(List<string> values, int maxChars)
        {
            var kept = new List<string>();
            var sb = new StringBuilder();
            for (int i = values.Count - 1, total = 2; i >= 0; i--)
            {
                var piece = AppendString(sb.Clear(), values[i]).ToString();
                total += piece.Length + (kept.Count > 0 ? 1 : 0);
                if (total > maxChars) break;
                kept.Add(piece);
            }
            kept.Reverse();
            return "[" + string.Join(",", kept) + "]";
        }

        static string UuidV7(long unixMs)
        {
            Span<byte> bytes = stackalloc byte[16];
            Span<char> text = stackalloc char[36];
            var length = 0;
            Guid.NewGuid().TryWriteBytes(bytes);
            bytes[6] = (byte)(0x70 | (bytes[0] & 0x0F));
            bytes[7] = bytes[1];
            bytes[8] = (byte)(0x80 | (bytes[2] & 0x3F));
            for (var i = 5; i >= 0; i--, unixMs >>= 8) bytes[i] = (byte)unixMs;
            for (var i = 0; i < 16; i++)
            {
                if (i == 4 || i == 6 || i == 8 || i == 10) text[length++] = '-';
                text[length++] = HexDigits[bytes[i] >> 4];
                text[length++] = HexDigits[bytes[i] & 15];
            }
            return new string(text);
        }

        static void AppendValue(StringBuilder sb, object value)
        {
            Span<char> digits = stackalloc char[32];
            int length;
            switch (value)
            {
                case null:
                case float f when float.IsNaN(f) || float.IsInfinity(f):
                case double d when double.IsNaN(d) || double.IsInfinity(d): sb.Append("null"); return;
                case string text: AppendString(sb, text); return;
                case bool flag: sb.Append(flag ? "true" : "false"); return;
                case float f: f.TryFormat(digits, out length, "R", Invariant); break;
                case double d: d.TryFormat(digits, out length, "R", Invariant); break;
                case decimal m: m.TryFormat(digits, out length, default, Invariant); break;
                case ulong u: u.TryFormat(digits, out length, default, Invariant); break;
                case sbyte or byte or short or ushort or int or uint or long: Convert.ToInt64(value, Invariant).TryFormat(digits, out length, default, Invariant); break;
                default: AppendString(sb, Convert.ToString(value, Invariant)); return;
            }
            sb.Append(digits.Slice(0, length));
        }

        static StringBuilder AppendString(StringBuilder sb, string text)
        {
            if (text == null) return sb.Append("null");
            sb.Append('"');
            foreach (var c in text)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < ' ') sb.Append("\\u00").Append(HexDigits[c >> 4]).Append(HexDigits[c & 15]);
                else sb.Append(c);
            }
            return sb.Append('"');
        }

        internal static object Parse(string json)
        {
            var i = 0;
            return json != null && Value(json, ref i, 0, out var value) ? value : null;
        }

        internal static object Field(object node, string name) => node is Dictionary<string, object> map && map.TryGetValue(name, out var value) ? value : null;

        internal static string Text(object node, string name) => Field(node, name) as string;

        static bool Value(string s, ref int i, int depth, out object value)
        {
            value = null;
            var open = Peek(s, ref i);
            if (open == '"') return ReadString(s, ref i, out value);
            if (open != '{' && open != '[')
            {
                var start = i;
                while (i < s.Length && ",:}] \t\r\n".IndexOf(s[i]) < 0) i++;
                var literal = s.Substring(start, i - start);
                if (literal != "null") value = literal;
                return i > start;
            }
            if (depth >= MaxDepth) return false;
            var map = new Dictionary<string, object>();
            var list = new List<object>();
            for (i++; Peek(s, ref i) != (open == '{' ? '}' : ']');)
            {
                if (open == '[')
                {
                    if (!Value(s, ref i, depth + 1, out var item)) return false;
                    list.Add(item);
                }
                else
                {
                    if (!ReadString(s, ref i, out var name) || Peek(s, ref i) != ':') return false;
                    i++;
                    if (!Value(s, ref i, depth + 1, out var item)) return false;
                    map[(string)name] = item;
                }
                if (Peek(s, ref i) == ',') i++;
            }
            i++;
            value = open == '{' ? map : (object)list;
            return true;
        }

        static char Peek(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            return i < s.Length ? s[i] : '\0';
        }

        static bool ReadString(string s, ref int i, out object text)
        {
            text = null;
            if (Peek(s, ref i) != '"') return false;
            var sb = new StringBuilder();
            for (i++; i < s.Length; i++)
            {
                var c = s[i];
                if (c == '"') { i++; text = sb.ToString(); return true; }
                if (c == '\\' && ++i < s.Length)
                {
                    c = s[i];
                    var simple = "bfnrt".IndexOf(c);
                    if (simple >= 0) c = "\b\f\n\r\t"[simple];
                    else if (c == 'u' && i + 4 < s.Length && int.TryParse(s.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, Invariant, out var code)) { c = (char)code; i += 4; }
                    else if (c == 'u') return false;
                }
                sb.Append(c);
            }
            return false;
        }
    }
}
