using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace PaintWorld.Launcher
{
    /// <summary>작은 JSON 파서·작성기 (외부 DLL 없이). 객체 = Dictionary(이름 중복 거부), 배열 = List, 정수 = long.</summary>
    public static class Json
    {
        public static object Parse(string text)
        {
            var p = new Parser(text ?? throw new FormatException("JSON이 비었습니다."));
            p.Ws();
            var value = p.Value(0);
            p.Ws();
            if (!p.End) throw new FormatException("JSON 뒤에 남은 글자가 있습니다.");
            return value;
        }

        public static Dictionary<string, object> ParseObject(string text) =>
            Parse(text) as Dictionary<string, object> ?? throw new FormatException("JSON 객체가 아닙니다.");

        sealed class Parser
        {
            readonly string _s;
            int _i;
            public Parser(string s) { _s = s; }
            public bool End => _i >= _s.Length;

            public void Ws()
            {
                while (_i < _s.Length && (_s[_i] == ' ' || _s[_i] == '\t' || _s[_i] == '\r' || _s[_i] == '\n' || _s[_i] == '﻿')) _i++;
            }

            char Peek => _i < _s.Length ? _s[_i] : '\0';

            public object Value(int depth)
            {
                if (depth > 32) throw new FormatException("JSON이 너무 깊습니다.");
                switch (Peek)
                {
                    case '{': return Obj(depth);
                    case '[': return Arr(depth);
                    case '"': return Str();
                    case 't': Lit("true"); return true;
                    case 'f': Lit("false"); return false;
                    case 'n': Lit("null"); return null;
                    default: return Num();
                }
            }

            void Lit(string word)
            {
                if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) throw new FormatException($"JSON 오류 ({_i})");
                _i += word.Length;
            }

            Dictionary<string, object> Obj(int depth)
            {
                var d = new Dictionary<string, object>(StringComparer.Ordinal);
                _i++;
                Ws();
                if (Peek == '}') { _i++; return d; }
                while (true)
                {
                    Ws();
                    if (Peek != '"') throw new FormatException($"JSON 이름이 필요합니다 ({_i})");
                    var key = Str();
                    Ws();
                    if (Peek != ':') throw new FormatException($"JSON ':'가 필요합니다 ({_i})");
                    _i++;
                    Ws();
                    if (d.ContainsKey(key)) throw new FormatException($"JSON 이름이 중복됩니다: {key}");
                    d[key] = Value(depth + 1);
                    Ws();
                    if (Peek == ',') { _i++; continue; }
                    if (Peek == '}') { _i++; return d; }
                    throw new FormatException($"JSON ',' 또는 '}}'가 필요합니다 ({_i})");
                }
            }

            List<object> Arr(int depth)
            {
                var list = new List<object>();
                _i++;
                Ws();
                if (Peek == ']') { _i++; return list; }
                while (true)
                {
                    Ws();
                    list.Add(Value(depth + 1));
                    Ws();
                    if (Peek == ',') { _i++; continue; }
                    if (Peek == ']') { _i++; return list; }
                    throw new FormatException($"JSON ',' 또는 ']'가 필요합니다 ({_i})");
                }
            }

            string Str()
            {
                _i++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (_i >= _s.Length) throw new FormatException("JSON 문자열이 끝나지 않았습니다.");
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c < ' ') throw new FormatException("JSON 문자열에 제어 문자가 있습니다.");
                    if (c != '\\') { sb.Append(c); continue; }
                    if (_i >= _s.Length) throw new FormatException("JSON 이스케이프 오류");
                    char e = _s[_i++];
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
                            if (_i + 4 > _s.Length) throw new FormatException("JSON \\u 오류");
                            sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            _i += 4;
                            break;
                        default: throw new FormatException("JSON 이스케이프 오류");
                    }
                }
            }

            object Num()
            {
                int start = _i;
                if (Peek == '-') _i++;
                while (_i < _s.Length && "0123456789.eE+-".IndexOf(_s[_i]) >= 0) _i++;
                var text = _s.Substring(start, _i - start);
                if (text.Length == 0) throw new FormatException($"JSON 값이 필요합니다 ({start})");
                if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long l)) return l;
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
                throw new FormatException($"JSON 숫자 오류: {text}");
            }
        }

        public static string Write(object value, bool indent = false)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, indent, 0);
            return sb.ToString();
        }

        static void WriteValue(StringBuilder sb, object v, bool indent, int level)
        {
            switch (v)
            {
                case null: sb.Append("null"); break;
                case string s: WriteString(sb, s); break;
                case bool b: sb.Append(b ? "true" : "false"); break;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); break;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); break;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); break;
                case IDictionary<string, object> dict:
                    sb.Append('{');
                    bool first = true;
                    foreach (var kv in dict)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        NewLine(sb, indent, level + 1);
                        WriteString(sb, kv.Key);
                        sb.Append(indent ? ": " : ":");
                        WriteValue(sb, kv.Value, indent, level + 1);
                    }
                    if (!first) NewLine(sb, indent, level);
                    sb.Append('}');
                    break;
                case IDictionary<string, string> sdict:
                    var copy = new Dictionary<string, object>();
                    foreach (var kv in sdict) copy[kv.Key] = kv.Value;
                    WriteValue(sb, copy, indent, level);
                    break;
                case IEnumerable list:
                    sb.Append('[');
                    bool firstItem = true;
                    foreach (var item in list)
                    {
                        if (!firstItem) sb.Append(',');
                        firstItem = false;
                        NewLine(sb, indent, level + 1);
                        WriteValue(sb, item, indent, level + 1);
                    }
                    if (!firstItem) NewLine(sb, indent, level);
                    sb.Append(']');
                    break;
                default: throw new ArgumentException($"JSON으로 쓸 수 없는 값: {v.GetType()}");
            }
        }

        static void NewLine(StringBuilder sb, bool indent, int level)
        {
            if (!indent) return;
            sb.Append('\n').Append(' ', level * 2);
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ── 읽기 도우미: 형식이 틀리면 FormatException ──

        public static string Str(this Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) && v is string s ? s : throw new FormatException($"'{key}' 문자열이 필요합니다.");

        public static string OptStr(this Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) ? v as string : null;

        public static long Long(this Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) && v is long l ? l : throw new FormatException($"'{key}' 정수가 필요합니다.");

        public static long OptLong(this Dictionary<string, object> d, string key, long fallback = 0) =>
            d.TryGetValue(key, out var v) && v is long l ? l : fallback;

        public static bool Bool(this Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) && v is bool b ? b : throw new FormatException($"'{key}' 참/거짓 값이 필요합니다.");

        public static bool OptBool(this Dictionary<string, object> d, string key, bool fallback = false) =>
            d.TryGetValue(key, out var v) && v is bool b ? b : fallback;

        public static Dictionary<string, object> Obj(this Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) && v is Dictionary<string, object> o ? o : throw new FormatException($"'{key}' 객체가 필요합니다.");

        public static Dictionary<string, object> OptObj(this Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) ? v as Dictionary<string, object> : null;

        public static List<object> Arr(this Dictionary<string, object> d, string key) =>
            d.TryGetValue(key, out var v) && v is List<object> a ? a : throw new FormatException($"'{key}' 배열이 필요합니다.");
    }
}
