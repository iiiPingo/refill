using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Refill
{
    // Minimal zero-dependency JSON reader (copied from Blend's MiniJson) plus a small writer.
    // Objects read as Dictionary<string, object> (keys ignore case), arrays as List<object>, numbers as double.
    static class MiniJson
    {
        public static object Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            int i = 0;
            depth = 0;
            try { return ReadValue(json, ref i); }
            catch { return null; }
        }

        // a number as it is written in the file: 283746529384756293 or 1.10 doesn't survive being a double
        public sealed class Digits { public string Raw; public override string ToString() => Raw; }
        [ThreadStatic] static bool keepDigits;
        // like Parse, with every number as Digits
        public static object ParseDigits(string json) { keepDigits = true; try { return Parse(json); } finally { keepDigits = false; } }

        // false for a file cut short: a bracket or a quote never closed, or closed too often. Parse itself reads what it can.
        public static bool Whole(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return false;
            var open = new Stack<char>();
            bool quoted = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (quoted) { if (c == '\\') i++; else if (c == '"') quoted = false; }
                else if (c == '"') quoted = true;
                else if (c == '{' || c == '[') open.Push(c);
                else if (c == '}' || c == ']') { if (open.Count == 0 || open.Pop() != (c == '}' ? '{' : '[')) return false; }
            }
            return !quoted && open.Count == 0;
        }

        // deep nesting ([[[[...) would overflow the stack, which can't be caught and ends the whole process: stop well before
        [ThreadStatic] static int depth;
        const int MaxDepth = 128;
        static void Deeper() { if (++depth > MaxDepth) throw new FormatException("JSON nested too deep"); }

        static void Skip(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }

        static object ReadValue(string s, ref int i)
        {
            Skip(s, ref i);
            if (i >= s.Length) return null;
            char c = s[i];
            if (c == '{') return ReadObject(s, ref i);
            if (c == '[') return ReadArray(s, ref i);
            if (c == '"') return ReadString(s, ref i);
            if (c == 't' && i + 4 <= s.Length && s.Substring(i, 4) == "true") { i += 4; return true; }
            if (c == 'f' && i + 5 <= s.Length && s.Substring(i, 5) == "false") { i += 5; return false; }
            if (c == 'n' && i + 4 <= s.Length && s.Substring(i, 4) == "null") { i += 4; return null; }
            int from = i;
            double num = ReadNumber(s, ref i);
            return keepDigits && i > from ? (object)new Digits { Raw = s.Substring(from, i - from) } : num;
        }

        static Dictionary<string, object> ReadObject(string s, ref int i)
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            Deeper();
            i++; // '{'
            while (i < s.Length)
            {
                Skip(s, ref i);
                if (i < s.Length && s[i] == '}') { i++; depth--; return d; }
                string key = ReadString(s, ref i);
                Skip(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                d[key ?? ""] = ReadValue(s, ref i);
                Skip(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; depth--; return d; }
                break;
            }
            depth--;
            return d;
        }

        static List<object> ReadArray(string s, ref int i)
        {
            var list = new List<object>();
            Deeper();
            i++; // '['
            while (i < s.Length)
            {
                Skip(s, ref i);
                if (i < s.Length && s[i] == ']') { i++; depth--; return list; }
                list.Add(ReadValue(s, ref i));
                Skip(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; depth--; return list; }
                break;
            }
            depth--;
            return list;
        }

        static string ReadString(string s, ref int i)
        {
            if (i >= s.Length || s[i] != '"') return null;
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && i < s.Length)
                {
                    char e = s[i++];
                    switch (e)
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
                            if (i + 4 <= s.Length && int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                            { sb.Append((char)code); i += 4; }
                            break;
                        default: sb.Append(e); break;
                    }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        static double ReadNumber(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && ("-0123456789.eE+".IndexOf(s[i]) >= 0)) i++;
            string raw = s.Substring(start, i - start);
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : 0;
        }

        public static string Str(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) ? v as string : null;

        public static double Num(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) && v is double n ? n : 0;

        public static bool Bool(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) && v is bool b && b;

        public static Dictionary<string, object> Obj(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) ? v as Dictionary<string, object> : null;

        public static List<object> Arr(Dictionary<string, object> d, string k) =>
            d != null && d.TryGetValue(k, out var v) ? v as List<object> : null;
    }

    static class JsonOut
    {
        // writes strings, numbers, bools, null, IDictionary (string keys) and IEnumerable as JSON
        public static string Write(object v) { var sb = new StringBuilder(); Put(sb, v); return sb.ToString(); }

        static void Put(StringBuilder sb, object v)
        {
            switch (v)
            {
                case null: sb.Append("null"); return;
                case string s: Str(sb, s); return;
                case MiniJson.Digits n: sb.Append(n.Raw); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case double d: sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "0" : d.ToString("R", CultureInfo.InvariantCulture)); return;
                case float f: sb.Append(((double)f).ToString("R", CultureInfo.InvariantCulture)); return;
                case int _: case long _: case short _: case byte _: case uint _: case ulong _:
                    sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture)); return;
                case IDictionary dict:
                {
                    sb.Append('{');
                    bool first = true;
                    foreach (DictionaryEntry e in dict)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        Str(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                        sb.Append(':');
                        Put(sb, e.Value);
                    }
                    sb.Append('}');
                    return;
                }
                case IEnumerable list:
                {
                    sb.Append('[');
                    bool first = true;
                    foreach (var x in list) { if (!first) sb.Append(','); first = false; Put(sb, x); }
                    sb.Append(']');
                    return;
                }
                default: Str(sb, Convert.ToString(v, CultureInfo.InvariantCulture)); return;
            }
        }

        public static string Str(string s) { var sb = new StringBuilder(); Str(sb, s); return sb.ToString(); }

        public static void Str(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20 || c == '\u2028' || c == '\u2029') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
