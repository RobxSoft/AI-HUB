// A small dependency-free JSON reader and writer with the shapes the hub was written against:
// objects -> Dictionary<string, object>, arrays -> object[], numbers -> int / long / decimal / double, plus a
// reflection mapper for typed records (settings, chats). Works the same on every OS.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;

namespace AIHub
{
    /// <summary>Leaves a property or field out of JSON.</summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
    public class JsonSkipAttribute : Attribute { }

    public static class Json
    {
        // ------------------------------------------------------------------ reading
        public static object Parse(string s)
        {
            if (s == null) throw new FormatException("null JSON");
            int i = 0;
            var v = Value(s, ref i);
            Ws(s, ref i);
            if (i != s.Length) throw new FormatException("Unexpected text after JSON at " + i);
            return v;
        }

        static void Ws(string s, ref int i) { while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r' || s[i] == '\uFEFF')) i++; }

        static object Value(string s, ref int i)
        {
            Ws(s, ref i);
            if (i >= s.Length) throw new FormatException("Unexpected end of JSON");
            char c = s[i];
            if (c == '{') return Obj(s, ref i);
            if (c == '[') return Arr(s, ref i);
            if (c == '"') return Str(s, ref i);
            if (c == 't' && string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (c == 'f' && string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (c == 'n' && string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            if (c == '-' || (c >= '0' && c <= '9')) return Num(s, ref i);
            throw new FormatException("Unexpected character '" + c + "' at " + i);
        }

        static Dictionary<string, object> Obj(string s, ref int i)
        {
            var d = new Dictionary<string, object>();
            i++; Ws(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return d; }
            while (true)
            {
                Ws(s, ref i);
                if (i >= s.Length || s[i] != '"') throw new FormatException("Expected a property name at " + i);
                var k = Str(s, ref i);
                Ws(s, ref i);
                if (i >= s.Length || s[i] != ':') throw new FormatException("Expected ':' at " + i);
                i++;
                d[k] = Value(s, ref i);
                Ws(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return d; }
                throw new FormatException("Expected ',' or '}' at " + i);
            }
        }

        static object[] Arr(string s, ref int i)
        {
            var l = new List<object>();
            i++; Ws(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return l.ToArray(); }
            while (true)
            {
                l.Add(Value(s, ref i));
                Ws(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return l.ToArray(); }
                throw new FormatException("Expected ',' or ']' at " + i);
            }
        }

        static string Str(string s, ref int i)
        {
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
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
                        if (i + 4 > s.Length) throw new FormatException("Bad \\u escape");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture)); i += 4; break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("Unterminated string");
        }

        static object Num(string s, ref int i)
        {
            int start = i;
            if (s[i] == '-') i++;
            bool frac = false;
            while (i < s.Length)
            {
                char c = s[i];
                if (c >= '0' && c <= '9') { i++; continue; }
                if (c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-') { frac = true; i++; continue; }
                break;
            }
            var t = s.Substring(start, i - start);
            if (!frac)
            {
                int n; if (int.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n)) return n;
                long l; if (long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out l)) return l;
            }
            decimal m; if (decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out m)) return m;
            return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------------ writing
        public static string Write(object o)
        {
            var sb = new StringBuilder();
            W(sb, o, 0);
            return sb.ToString();
        }

        static void W(StringBuilder sb, object o, int depth)
        {
            if (depth > 200) throw new InvalidOperationException("JSON nesting too deep");
            if (o == null) { sb.Append("null"); return; }
            if (o is string) { Q(sb, (string)o); return; }
            if (o is bool) { sb.Append((bool)o ? "true" : "false"); return; }
            if (o is char) { Q(sb, o.ToString()); return; }
            if (o is Enum) { sb.Append(Convert.ToInt64(o, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture)); return; }
            if (o is double) { var d = (double)o; sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("R", CultureInfo.InvariantCulture)); return; }
            if (o is float) { var f = (float)o; sb.Append(float.IsNaN(f) || float.IsInfinity(f) ? "null" : f.ToString("R", CultureInfo.InvariantCulture)); return; }
            if (o is int || o is long || o is short || o is byte || o is sbyte || o is uint || o is ulong || o is ushort || o is decimal)
            { sb.Append(Convert.ToString(o, CultureInfo.InvariantCulture)); return; }
            if (o is DateTime) { Q(sb, ((DateTime)o).ToString("o", CultureInfo.InvariantCulture)); return; }
            if (o is Guid) { Q(sb, o.ToString()); return; }
            var dict = o as IDictionary;
            if (dict != null)
            {
                sb.Append('{'); bool first = true;
                foreach (DictionaryEntry kv in dict)
                {
                    if (!first) sb.Append(','); first = false;
                    Q(sb, Convert.ToString(kv.Key, CultureInfo.InvariantCulture)); sb.Append(':'); W(sb, kv.Value, depth + 1);
                }
                sb.Append('}'); return;
            }
            var seq = o as IEnumerable;
            if (seq != null)
            {
                sb.Append('['); bool first = true;
                foreach (var x in seq) { if (!first) sb.Append(','); first = false; W(sb, x, depth + 1); }
                sb.Append(']'); return;
            }
            // a record: its public properties and fields
            sb.Append('{'); bool f1 = true;
            foreach (var m in Members(o.GetType()))
            {
                if (!f1) sb.Append(','); f1 = false;
                Q(sb, m.Name); sb.Append(':'); W(sb, m.Get(o), depth + 1);
            }
            sb.Append('}');
        }

        static void Q(StringBuilder sb, string s)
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
                        if (c < 0x20 || c == '\u2028' || c == '\u2029') sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ------------------------------------------------------------------ typed records
        class Member
        {
            public string Name; public Type Type;
            public Func<object, object> Get; public Action<object, object> Set;
        }

        static readonly Dictionary<Type, List<Member>> members = new Dictionary<Type, List<Member>>();

        static List<Member> Members(Type t)
        {
            lock (members)
            {
                List<Member> l;
                if (members.TryGetValue(t, out l)) return l;
                l = new List<Member>();
                foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (p.GetIndexParameters().Length > 0 || !p.CanRead || p.IsDefined(typeof(JsonSkipAttribute), true)) continue;
                    var pp = p;
                    l.Add(new Member { Name = p.Name, Type = p.PropertyType, Get = o => pp.GetValue(o), Set = p.CanWrite ? (Action<object, object>)((o, v) => pp.SetValue(o, v)) : null });
                }
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (f.IsDefined(typeof(JsonSkipAttribute), true)) continue;
                    var ff = f;
                    l.Add(new Member { Name = f.Name, Type = f.FieldType, Get = o => ff.GetValue(o), Set = f.IsInitOnly ? null : (Action<object, object>)((o, v) => ff.SetValue(o, v)) });
                }
                members[t] = l;
                return l;
            }
        }

        /// <summary>Turns a parsed value (Dictionary / object[] / primitive) into an instance of type t.</summary>
        public static object Map(object v, Type t)
        {
            if (t == typeof(object)) return v;
            var nt = Nullable.GetUnderlyingType(t);
            if (v == null) return t.IsValueType && nt == null ? Activator.CreateInstance(t) : null;
            if (nt != null) t = nt;
            if (t == typeof(string)) return v is string ? v : Convert.ToString(v, CultureInfo.InvariantCulture);
            if (t.IsEnum) return v is string ? Enum.Parse(t, (string)v, true) : Enum.ToObject(t, Convert.ToInt64(v, CultureInfo.InvariantCulture));
            if (t == typeof(bool)) return v is bool ? v : Convert.ToBoolean(v, CultureInfo.InvariantCulture);
            if (t.IsPrimitive || t == typeof(decimal)) return Convert.ChangeType(v, t, CultureInfo.InvariantCulture);
            if (t == typeof(DateTime)) return DateTime.Parse(Convert.ToString(v, CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            var arr = v as object[];
            if (t.IsArray)
            {
                var et = t.GetElementType();
                var src = arr ?? new object[0];
                var a = Array.CreateInstance(et, src.Length);
                for (int i = 0; i < src.Length; i++) a.SetValue(Map(src[i], et), i);
                return a;
            }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>))
            {
                var d = (IDictionary)Activator.CreateInstance(t);
                var vt = t.GetGenericArguments()[1];
                var src = v as Dictionary<string, object>;
                if (src != null) foreach (var kv in src) d[kv.Key] = Map(kv.Value, vt);
                return d;
            }
            if (t.IsGenericType && (t.GetGenericTypeDefinition() == typeof(List<>) || t.GetGenericTypeDefinition() == typeof(IList<>) || t.GetGenericTypeDefinition() == typeof(IEnumerable<>)))
            {
                var et = t.GetGenericArguments()[0];
                var l = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(et));
                if (arr != null) foreach (var x in arr) l.Add(Map(x, et));
                return l;
            }
            var obj = v as Dictionary<string, object>;
            if (obj == null) throw new FormatException("Cannot read " + t.Name + " from a " + v.GetType().Name);
            var inst = Activator.CreateInstance(t);
            var ms = Members(t);
            foreach (var kv in obj)
            {
                var m = ms.FirstOrDefault(x => x.Name == kv.Key) ?? ms.FirstOrDefault(x => string.Equals(x.Name, kv.Key, StringComparison.OrdinalIgnoreCase));
                if (m == null || m.Set == null) continue;
                m.Set(inst, Map(kv.Value, m.Type));
            }
            return inst;
        }
    }
}
