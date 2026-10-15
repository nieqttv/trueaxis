using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace TrueAxis.Core;

/// <summary>
/// A JSON object that keeps its keys in insertion order, so files written by older versions keep their layout
/// and keys this version does not know survive a save.
/// </summary>
public sealed class JObj : IEnumerable<KeyValuePair<string, object?>>
{
    readonly List<string> _keys = new();
    readonly Dictionary<string, object?> _map = new(StringComparer.Ordinal);

    public int Count => _keys.Count;
    public IEnumerable<string> Keys => _keys;

    public object? this[string key]
    {
        get => _map.TryGetValue(key, out var v) ? v : null;
        set
        {
            if (!_map.ContainsKey(key)) _keys.Add(key);
            _map[key] = value;
        }
    }

    public bool Has(string key) => _map.ContainsKey(key);

    public bool Remove(string key)
    {
        if (!_map.Remove(key)) return false;
        _keys.Remove(key);
        return true;
    }

    public JObj Copy()
    {
        var c = new JObj();
        foreach (var k in _keys) c[k] = Json.Clone(_map[k]);
        return c;
    }

    public IEnumerator<KeyValuePair<string, object?>> GetEnumerator()
    {
        foreach (var k in _keys) yield return new KeyValuePair<string, object?>(k, _map[k]);
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // Typed readers that accept whatever an older version (or a hand edit) left in the file
    public string Str(string key, string fallback = "") => this[key] is string s ? s : fallback;
    public bool Bool(string key, bool fallback = false) => Json.ToBool(this[key], fallback);
    public double Num(string key, double fallback = 0) => Json.ToDouble(this[key], fallback);
    public int Int(string key, int fallback = 0) => Json.ToInt(this[key], fallback);
    public JObj? Obj(string key) => this[key] as JObj;
    public List<object?>? Arr(string key) => this[key] as List<object?>;
}

/// <summary>
/// Reads and writes JSON the way Python's json module does (indent 2, ASCII escapes), so the settings files stay
/// interchangeable with TrueAxis 4.x.
/// </summary>
public static class Json
{
    public static object? Parse(string text)
    {
        var p = new Parser(text);
        p.Ws();
        var v = p.Value();
        p.Ws();
        if (!p.End) throw new FormatException("Unexpected text after JSON value");
        return v;
    }

    public static string Write(object? value, bool indent = true)
    {
        var sb = new StringBuilder();
        WriteValue(sb, value, indent, 0);
        return sb.ToString();
    }

    public static object? Clone(object? v) => v switch
    {
        JObj o => o.Copy(),
        List<object?> a => a.ConvertAll(Clone),
        _ => v,
    };

    public static bool ToBool(object? v, bool fallback = false) => v switch
    {
        bool b => b,
        long l => l != 0,
        double d => d != 0,
        null => fallback,
        _ => fallback,
    };

    public static double ToDouble(object? v, double fallback = 0)
    {
        switch (v)
        {
            case double d: return double.IsNaN(d) ? fallback : d;
            case long l: return l;
            case bool b: return b ? 1 : 0;
            case string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p): return p;
            default: return fallback;
        }
    }

    public static int ToInt(object? v, int fallback = 0)
    {
        switch (v)
        {
            case long l: return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, l));
            case double d when !double.IsNaN(d) && !double.IsInfinity(d): return (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, Math.Truncate(d)));
            case bool b: return b ? 1 : 0;
            case string s when int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p): return p;
            default: return fallback;
        }
    }

    // ---- files ----

    /// <summary>Write to a temp file, keep the previous file as .bak, then move the temp over the target.</summary>
    public static void SaveAtomic(string path, object? value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        var bak = path + ".bak";
        try
        {
            // CRLF like Python text mode on Windows, so files stay byte-identical with 4.x
            File.WriteAllText(tmp, Write(value).Replace("\n", "\r\n"), new UTF8Encoding(false));
            if (File.Exists(path))
            {
                try
                {
                    if (File.Exists(bak)) File.Delete(bak);
                    File.Move(path, bak);
                }
                catch { /* a missing backup must not block the save */ }
            }
            File.Move(tmp, path);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    /// <summary>The file, or its .bak when the file is missing or damaged; null when neither reads.</summary>
    public static object? LoadWithBackup(string path)
    {
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            try
            {
                if (!File.Exists(candidate)) continue;
                var text = File.ReadAllText(candidate).Trim();
                if (text.Length == 0) continue;
                return Parse(text);
            }
            catch { /* try the backup */ }
        }
        return null;
    }

    // ---- writer ----

    static void WriteValue(StringBuilder sb, object? v, bool indent, int depth)
    {
        switch (v)
        {
            case null: sb.Append("null"); break;
            case bool b: sb.Append(b ? "true" : "false"); break;
            case string s: WriteString(sb, s); break;
            case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); break;
            case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); break;
            case double d: sb.Append(FormatDouble(d)); break;
            case float f: sb.Append(FormatDouble(f)); break;
            case JObj o:
                if (o.Count == 0) { sb.Append("{}"); break; }
                sb.Append('{');
                var first = true;
                foreach (var kv in o)
                {
                    if (!first) sb.Append(indent ? "," : ", ");
                    first = false;
                    NewLine(sb, indent, depth + 1);
                    WriteString(sb, kv.Key);
                    sb.Append(": ");
                    WriteValue(sb, kv.Value, indent, depth + 1);
                }
                NewLine(sb, indent, depth);
                sb.Append('}');
                break;
            case IList list:
                if (list.Count == 0) { sb.Append("[]"); break; }
                sb.Append('[');
                for (var i = 0; i < list.Count; i++)
                {
                    if (i > 0) sb.Append(indent ? "," : ", ");
                    NewLine(sb, indent, depth + 1);
                    WriteValue(sb, list[i], indent, depth + 1);
                }
                NewLine(sb, indent, depth);
                sb.Append(']');
                break;
            default:
                WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture) ?? "");
                break;
        }
    }

    static void NewLine(StringBuilder sb, bool indent, int depth)
    {
        if (!indent) return; // compact form is Python's json.dumps default
        sb.Append('\n');
        sb.Append(' ', depth * 2);
    }

    static string FormatDouble(double d)
    {
        if (double.IsNaN(d) || double.IsInfinity(d)) return "0.0";
        if (d == Math.Floor(d) && Math.Abs(d) < 1e15) return d.ToString("0.0", CultureInfo.InvariantCulture);
        return d.ToString("R", CultureInfo.InvariantCulture);
    }

    static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                default:
                    if (c < 0x20 || c > 0x7e) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }

    // ---- parser ----

    sealed class Parser
    {
        readonly string _s;
        int _i;

        public Parser(string s) { _s = s; }
        public bool End => _i >= _s.Length;

        public void Ws()
        {
            while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
        }

        public object? Value()
        {
            if (End) throw new FormatException("Unexpected end of JSON");
            var c = _s[_i];
            switch (c)
            {
                case '{': return Obj();
                case '[': return Arr();
                case '"': return Str();
                case 't': Expect("true"); return true;
                case 'f': Expect("false"); return false;
                case 'n': Expect("null"); return null;
                case 'N': Expect("NaN"); return double.NaN;
                case 'I': Expect("Infinity"); return double.PositiveInfinity;
                default: return Number();
            }
        }

        void Expect(string word)
        {
            if (string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) throw new FormatException("Bad JSON literal");
            _i += word.Length;
        }

        JObj Obj()
        {
            var o = new JObj();
            _i++;
            Ws();
            if (_i < _s.Length && _s[_i] == '}') { _i++; return o; }
            while (true)
            {
                Ws();
                var key = Str();
                Ws();
                if (End || _s[_i] != ':') throw new FormatException("Expected ':'");
                _i++;
                Ws();
                o[key] = Value();
                Ws();
                if (End) throw new FormatException("Unclosed object");
                if (_s[_i] == ',') { _i++; continue; }
                if (_s[_i] == '}') { _i++; return o; }
                throw new FormatException("Expected ',' or '}'");
            }
        }

        List<object?> Arr()
        {
            var a = new List<object?>();
            _i++;
            Ws();
            if (_i < _s.Length && _s[_i] == ']') { _i++; return a; }
            while (true)
            {
                Ws();
                a.Add(Value());
                Ws();
                if (End) throw new FormatException("Unclosed array");
                if (_s[_i] == ',') { _i++; continue; }
                if (_s[_i] == ']') { _i++; return a; }
                throw new FormatException("Expected ',' or ']'");
            }
        }

        string Str()
        {
            if (End || _s[_i] != '"') throw new FormatException("Expected string");
            _i++;
            var sb = new StringBuilder();
            while (true)
            {
                if (End) throw new FormatException("Unclosed string");
                var c = _s[_i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (End) throw new FormatException("Bad escape");
                var e = _s[_i++];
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
                        if (_i + 4 > _s.Length) throw new FormatException("Bad unicode escape");
                        sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        _i += 4;
                        break;
                    default: throw new FormatException("Bad escape");
                }
            }
        }

        object Number()
        {
            var start = _i;
            var isFloat = false;
            if (_i < _s.Length && (_s[_i] == '-' || _s[_i] == '+')) _i++;
            if (string.CompareOrdinal(_s, _i, "Infinity", 0, 8) == 0)
            {
                _i += 8;
                return _s[start] == '-' ? double.NegativeInfinity : double.PositiveInfinity;
            }
            while (_i < _s.Length)
            {
                var c = _s[_i];
                if (char.IsDigit(c)) { _i++; continue; }
                if (c == '.' || c == 'e' || c == 'E' || ((c == '-' || c == '+') && _i > start && (_s[_i - 1] == 'e' || _s[_i - 1] == 'E')))
                {
                    isFloat = true;
                    _i++;
                    continue;
                }
                break;
            }
            var text = _s.Substring(start, _i - start);
            if (text.Length == 0) throw new FormatException("Bad JSON value");
            if (!isFloat && long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) return l;
            return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
