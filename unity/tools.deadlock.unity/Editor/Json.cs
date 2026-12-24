// SPDX-License-Identifier: MIT
#nullable disable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DeadlockTools.Unity
{
    /// <summary>
    /// A small JSON reader and writer. Unity's own JsonUtility cannot tell a missing field from zero, and glTF gives
    /// those different meanings; the alternative is a package every project would have to download.
    /// Objects become Dictionary&lt;string, object&gt;, lists List&lt;object&gt;, whole numbers long, others double.
    /// </summary>
    internal static class Json
    {
        private const int MaxDepth = 64;

        public static object Parse(string text)
        {
            var at = 0;
            var value = ReadValue(text, ref at, 0);
            SkipSpace(text, ref at);
            if (at != text.Length)
            {
                throw Error("there is text after the end", at);
            }

            return value;
        }

        public static string Write(object value)
        {
            var into = new StringBuilder();
            WriteValue(value, into);
            return into.ToString();
        }

        private static FormatException Error(string what, int at) => new FormatException($"Not valid JSON: {what} (character {at + 1}).");

        private static void SkipSpace(string s, ref int at)
        {
            while (at < s.Length && (s[at] == ' ' || s[at] == '\n' || s[at] == '\r' || s[at] == '\t'))
            {
                at++;
            }
        }

        private static object ReadValue(string s, ref int at, int depth)
        {
            if (depth > MaxDepth)
            {
                throw Error("it is nested too deeply", at);
            }

            SkipSpace(s, ref at);
            if (at >= s.Length)
            {
                throw Error("it ends too early", at);
            }

            switch (s[at])
            {
                case '{': return ReadObject(s, ref at, depth);
                case '[': return ReadList(s, ref at, depth);
                case '"': return ReadString(s, ref at);
                case 't': return ReadWord(s, ref at, "true", true);
                case 'f': return ReadWord(s, ref at, "false", false);
                case 'n': return ReadWord(s, ref at, "null", null);
                default: return ReadNumber(s, ref at);
            }
        }

        private static object ReadWord(string s, ref int at, string word, object value)
        {
            if (string.CompareOrdinal(s, at, word, 0, word.Length) != 0)
            {
                throw Error("unknown word", at);
            }

            at += word.Length;
            return value;
        }

        private static Dictionary<string, object> ReadObject(string s, ref int at, int depth)
        {
            var result = new Dictionary<string, object>();
            at++;
            SkipSpace(s, ref at);
            if (at < s.Length && s[at] == '}')
            {
                at++;
                return result;
            }

            while (true)
            {
                SkipSpace(s, ref at);
                if (at >= s.Length || s[at] != '"')
                {
                    throw Error("a name in quotes was expected", at);
                }

                var name = ReadString(s, ref at);
                SkipSpace(s, ref at);
                if (at >= s.Length || s[at] != ':')
                {
                    throw Error("a colon was expected", at);
                }

                at++;
                result[name] = ReadValue(s, ref at, depth + 1);
                if (!Next(s, ref at, '}'))
                {
                    return result;
                }
            }
        }

        private static List<object> ReadList(string s, ref int at, int depth)
        {
            var result = new List<object>();
            at++;
            SkipSpace(s, ref at);
            if (at < s.Length && s[at] == ']')
            {
                at++;
                return result;
            }

            while (true)
            {
                result.Add(ReadValue(s, ref at, depth + 1));
                if (!Next(s, ref at, ']'))
                {
                    return result;
                }
            }
        }

        /// <summary>After a value: true for a comma, false for the end.</summary>
        private static bool Next(string s, ref int at, char end)
        {
            SkipSpace(s, ref at);
            if (at < s.Length && s[at] == ',')
            {
                at++;
                return true;
            }

            if (at < s.Length && s[at] == end)
            {
                at++;
                return false;
            }

            throw Error($"a comma or {end} was expected", at);
        }

        private static string ReadString(string s, ref int at)
        {
            var start = ++at;
            while (at < s.Length && s[at] != '"' && s[at] != '\\')
            {
                if (s[at] < ' ')
                {
                    throw Error("a control character in text", at);
                }

                at++;
            }

            if (at < s.Length && s[at] == '"')
            {
                return s.Substring(start, at++ - start);
            }

            var text = new StringBuilder(s, start, at - start, Math.Max(16, (at - start) * 2));
            while (at < s.Length)
            {
                var c = s[at++];
                if (c == '"')
                {
                    return text.ToString();
                }

                if (c < ' ')
                {
                    throw Error("a control character in text", at - 1);
                }

                if (c != '\\')
                {
                    text.Append(c);
                    continue;
                }

                if (at >= s.Length)
                {
                    break;
                }

                var escape = s[at++];
                switch (escape)
                {
                    case '"': case '\\': case '/': text.Append(escape); break;
                    case 'b': text.Append('\b'); break;
                    case 'f': text.Append('\f'); break;
                    case 'n': text.Append('\n'); break;
                    case 'r': text.Append('\r'); break;
                    case 't': text.Append('\t'); break;
                    case 'u':
                        if (at + 4 > s.Length || !ushort.TryParse(s.Substring(at, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
                        {
                            throw Error("a wrong \\u code", at);
                        }

                        text.Append((char)code);
                        at += 4;
                        break;
                    default: throw Error("an unknown escape", at - 1);
                }
            }

            throw Error("text without an end", start);
        }

        private static object ReadNumber(string s, ref int at)
        {
            var start = at;
            var whole = true;
            while (at < s.Length)
            {
                var c = s[at];
                if (c >= '0' && c <= '9' || c == '-')
                {
                    at++;
                }
                else if (c == '.' || c == 'e' || c == 'E' || c == '+')
                {
                    whole = false;
                    at++;
                }
                else
                {
                    break;
                }
            }

            var text = s.Substring(start, at - start);
            if (whole && long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number))
            {
                return number;
            }

            if (text.Length > 0 && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var real) && !double.IsInfinity(real))
            {
                return real;
            }

            throw Error("a value was expected", start);
        }

        private static void WriteValue(object value, StringBuilder into)
        {
            switch (value)
            {
                case null: into.Append("null"); break;
                case string text: WriteString(text, into); break;
                case bool flag: into.Append(flag ? "true" : "false"); break;
                case float or double: into.Append(Convert.ToDouble(value).ToString("R", CultureInfo.InvariantCulture)); break;
                case int or long or uint or ushort: into.Append(Convert.ToString(value, CultureInfo.InvariantCulture)); break;
                case IDictionary<string, object> map:
                    into.Append('{');
                    var first = true;
                    foreach (var pair in map)
                    {
                        into.Append(first ? "" : ",");
                        WriteString(pair.Key, into);
                        into.Append(':');
                        WriteValue(pair.Value, into);
                        first = false;
                    }

                    into.Append('}');
                    break;
                case IEnumerable list:
                    into.Append('[');
                    var start = true;
                    foreach (var item in list)
                    {
                        into.Append(start ? "" : ",");
                        WriteValue(item, into);
                        start = false;
                    }

                    into.Append(']');
                    break;
                default: throw new ArgumentException($"Cannot write {value.GetType()} as JSON.");
            }
        }

        private static void WriteString(string text, StringBuilder into)
        {
            into.Append('"');
            foreach (var c in text)
            {
                if (c == '"' || c == '\\')
                {
                    into.Append('\\').Append(c);
                }
                else if (c < ' ')
                {
                    into.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                }
                else
                {
                    into.Append(c);
                }
            }

            into.Append('"');
        }
    }
}
