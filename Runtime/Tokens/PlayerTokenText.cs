using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json.Linq;

namespace SplatterVault
{
    /// <summary>
    /// What the player-token verifier needs to read text exactly as the Node SDK does (JavaScript semantics): Node's
    /// base64url decoder, JSON.parse's grammar and numbers, String.prototype.trim and Number(string), and the character
    /// classes of Node's regular expressions written out (no .NET Regex: its <c>$</c> also matches before a final
    /// newline and its <c>\d</c> matches non-ASCII digits).
    /// </summary>
    internal static class PlayerTokenText
    {
        /// <summary>The largest integer a JavaScript number holds exactly (Number.MAX_SAFE_INTEGER).</summary>
        internal const double MaxSafeInteger = 9007199254740991d;

        private static bool IsBase64UrlChar(char c)
        {
            return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
        }

        private static bool IsLowerHex(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
        }

        /// <summary>/^[A-Za-z0-9_-]+$/</summary>
        internal static bool IsBase64Url(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            foreach (var c in s)
                if (!IsBase64UrlChar(c)) return false;
            return true;
        }

        /// <summary>/^[0-9a-f]{16}$/</summary>
        internal static bool IsKid(string s)
        {
            if (s == null || s.Length != 16) return false;
            foreach (var c in s)
                if (!IsLowerHex(c)) return false;
            return true;
        }

        /// <summary>/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/</summary>
        internal static bool IsLowerUuid(string s)
        {
            if (s == null || s.Length != 36) return false;
            for (var i = 0; i < 36; i++)
            {
                var c = s[i];
                if (i == 8 || i == 13 || i == 18 || i == 23)
                {
                    if (c != '-') return false;
                }
                else if (!IsLowerHex(c))
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>/^[A-Za-z0-9_-]{16,64}$/</summary>
        internal static bool IsJti(string s)
        {
            return s != null && s.Length >= 16 && s.Length <= 64 && IsBase64Url(s);
        }

        /// <summary>/^[\x21-\x7e]{1,64}$/</summary>
        internal static bool IsAppId(string s)
        {
            if (s == null || s.Length < 1 || s.Length > 64) return false;
            foreach (var c in s)
                if (c < '\x21' || c > '\x7e') return false;
            return true;
        }

        /// <summary>/^[a-z][a-z0-9_-]{0,31}$/</summary>
        internal static bool IsSignInMethod(string s)
        {
            if (s == null || s.Length < 1 || s.Length > 32) return false;
            if (s[0] < 'a' || s[0] > 'z') return false;
            for (var i = 1; i < s.Length; i++)
            {
                var c = s[i];
                if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-')) return false;
            }
            return true;
        }

        /// <summary>
        /// /^(org|game):([1-9][0-9]{0,9})$/: the kind and the id (up to 10 digits, so it may exceed 2^31 - 1).
        /// </summary>
        internal static bool TryParseScope(string s, out string kind, out long id)
        {
            kind = null;
            id = 0;
            if (s == null) return false;
            string digits;
            if (s.StartsWith("org:", StringComparison.Ordinal)) { kind = "org"; digits = s.Substring(4); }
            else if (s.StartsWith("game:", StringComparison.Ordinal)) { kind = "game"; digits = s.Substring(5); }
            else return false;
            if (digits.Length < 1 || digits.Length > 10 || digits[0] < '1' || digits[0] > '9') return false;
            foreach (var c in digits)
            {
                if (c < '0' || c > '9') return false;
                id = id * 10 + (c - '0');
            }
            return true;
        }

        /// <summary>
        /// Node's Buffer.from(s, "base64url") for a string already checked with <see cref="IsBase64Url"/>: 6 bits per
        /// character, whole bytes only (a last group of 1 character gives nothing; leftover bits are dropped).
        /// </summary>
        internal static byte[] Base64UrlDecode(string s)
        {
            var rem = s.Length % 4;
            var length = s.Length / 4 * 3 + (rem == 2 ? 1 : rem == 3 ? 2 : 0);
            var outp = new byte[length];
            var o = 0;
            var acc = 0;
            var bits = 0;
            foreach (var c in s)
            {
                int v;
                if (c >= 'A' && c <= 'Z') v = c - 'A';
                else if (c >= 'a' && c <= 'z') v = c - 'a' + 26;
                else if (c >= '0' && c <= '9') v = c - '0' + 52;
                else if (c == '-') v = 62;
                else if (c == '_') v = 63;
                else throw new FormatException("not base64url");
                acc = (acc << 6) | v;
                bits += 6;
                if (bits >= 8)
                {
                    bits -= 8;
                    if (o < length) outp[o++] = (byte)(acc >> bits);
                    acc &= (1 << bits) - 1;
                }
            }
            return outp;
        }

        /// <summary>base64url without padding.</summary>
        internal static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>
        /// A token part as Node's decodeJsonPart reads it: base64url, then UTF-8 (bad bytes become U+FFFD), then
        /// JSON.parse; null unless the value is a JSON object.
        /// </summary>
        internal static JObject DecodeJsonPart(string part)
        {
            try
            {
                return ParseJson(Encoding.UTF8.GetString(Base64UrlDecode(part))) as JObject;
            }
            catch (Exception)
            {
                // As Node's decodeJsonPart: whatever fails, the part is not a JSON object.
                return null;
            }
        }

        // ---- JSON.parse ----

        /// <summary>
        /// JSON.parse's grammar exactly (ECMA-404): no comments, single quotes, NaN, leading zeros, trailing commas,
        /// trailing text or byte order mark; whitespace is space, tab, CR and LF only; a repeated name keeps its last
        /// value; any nesting depth (no recursion). Numbers: an integer literal that fits a long is a long, anything else
        /// a double (out of range: Infinity, as JavaScript). Throws <see cref="FormatException"/>.
        /// </summary>
        internal static JToken ParseJson(string text)
        {
            if (text == null) throw new FormatException("no JSON");
            return new JsonParser(text).ParseDocument();
        }

        private sealed class JsonParser
        {
            private readonly string _s;
            private int _i;

            internal JsonParser(string s)
            {
                _s = s;
            }

            private static FormatException Fail() => new FormatException("not JSON");

            private char Peek() => _i < _s.Length ? _s[_i] : '\0';

            private void SkipWhitespace()
            {
                while (_i < _s.Length)
                {
                    var c = _s[_i];
                    if (c != ' ' && c != '\t' && c != '\n' && c != '\r') return;
                    _i++;
                }
            }

            private void Expect(char c)
            {
                if (_i >= _s.Length || _s[_i] != c) throw Fail();
                _i++;
            }

            internal JToken ParseDocument()
            {
                var value = ParseValue();
                SkipWhitespace();
                if (_i != _s.Length) throw Fail();
                return value;
            }

            private JToken ParseValue()
            {
                var containers = new Stack<JContainer>();
                var names = new Stack<string>();
                while (true)
                {
                    SkipWhitespace();
                    JToken value;
                    var c = Peek();
                    if (c == '{')
                    {
                        _i++;
                        SkipWhitespace();
                        if (Peek() == '}')
                        {
                            _i++;
                            value = new JObject();
                        }
                        else
                        {
                            containers.Push(new JObject());
                            names.Push(ParseName());
                            continue;
                        }
                    }
                    else if (c == '[')
                    {
                        _i++;
                        SkipWhitespace();
                        if (Peek() == ']')
                        {
                            _i++;
                            value = new JArray();
                        }
                        else
                        {
                            containers.Push(new JArray());
                            continue;
                        }
                    }
                    else
                    {
                        value = ParseScalar();
                    }

                    // Hand the finished value to its container; close containers as their brackets come.
                    while (true)
                    {
                        if (containers.Count == 0) return value;
                        var parent = containers.Peek();
                        if (parent is JObject obj) obj[names.Pop()] = value;
                        else ((JArray)parent).Add(value);
                        SkipWhitespace();
                        var next = Peek();
                        _i++;
                        if (next == ',')
                        {
                            if (parent is JObject)
                            {
                                SkipWhitespace();
                                names.Push(ParseName());
                            }
                            break;
                        }
                        if ((next == '}' && parent is JObject) || (next == ']' && parent is JArray))
                        {
                            value = containers.Pop();
                            continue;
                        }
                        throw Fail();
                    }
                }
            }

            /// <summary>A member name and its colon.</summary>
            private string ParseName()
            {
                if (Peek() != '"') throw Fail();
                var name = ParseString();
                SkipWhitespace();
                Expect(':');
                return name;
            }

            private JToken ParseScalar()
            {
                var c = Peek();
                if (c == '"') return new JValue(ParseString());
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                if (Literal("true")) return new JValue(true);
                if (Literal("false")) return new JValue(false);
                if (Literal("null")) return JValue.CreateNull();
                throw Fail();
            }

            private bool Literal(string word)
            {
                if (_i + word.Length > _s.Length || string.CompareOrdinal(_s, _i, word, 0, word.Length) != 0) return false;
                _i += word.Length;
                return true;
            }

            private string ParseString()
            {
                Expect('"');
                var sb = new StringBuilder();
                while (true)
                {
                    if (_i >= _s.Length) throw Fail();
                    var c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c < '\x20') throw Fail();
                    if (c != '\\')
                    {
                        sb.Append(c);
                        continue;
                    }
                    if (_i >= _s.Length) throw Fail();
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
                            if (_i + 4 > _s.Length) throw Fail();
                            var code = 0;
                            for (var k = 0; k < 4; k++)
                            {
                                var h = _s[_i++];
                                int d;
                                if (h >= '0' && h <= '9') d = h - '0';
                                else if (h >= 'a' && h <= 'f') d = h - 'a' + 10;
                                else if (h >= 'A' && h <= 'F') d = h - 'A' + 10;
                                else throw Fail();
                                code = code * 16 + d;
                            }
                            sb.Append((char)code);
                            break;
                        default:
                            throw Fail();
                    }
                }
            }

            private static bool IsDigit(char c) => c >= '0' && c <= '9';

            private JToken ParseNumber()
            {
                var start = _i;
                if (Peek() == '-') _i++;
                if (Peek() == '0') _i++;
                else if (Peek() >= '1' && Peek() <= '9')
                    while (IsDigit(Peek())) _i++;
                else throw Fail();
                var integer = true;
                if (Peek() == '.')
                {
                    _i++;
                    if (!IsDigit(Peek())) throw Fail();
                    while (IsDigit(Peek())) _i++;
                    integer = false;
                }
                if (Peek() == 'e' || Peek() == 'E')
                {
                    _i++;
                    if (Peek() == '+' || Peek() == '-') _i++;
                    if (!IsDigit(Peek())) throw Fail();
                    while (IsDigit(Peek())) _i++;
                    integer = false;
                }
                var lexeme = _s.Substring(start, _i - start);
                if (integer && long.TryParse(lexeme, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l))
                    return new JValue(l);
                return new JValue(ParseDouble(lexeme));
            }
        }

        /// <summary>A decimal literal as a double; out of range is +-Infinity (Mono throws there, .NET Core does not).</summary>
        private static double ParseDouble(string lexeme)
        {
            try
            {
                return double.Parse(lexeme, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
            catch (OverflowException)
            {
                return lexeme.StartsWith("-", StringComparison.Ordinal) ? double.NegativeInfinity : double.PositiveInfinity;
            }
        }

        /// <summary>The JavaScript number of a JSON value (typeof === "number"), or false.</summary>
        internal static bool TryGetNumber(JToken token, out double value)
        {
            value = 0;
            if (!(token is JValue v)) return false;
            if (v.Type == JTokenType.Integer)
            {
                if (v.Value is long l) { value = l; return true; }
                value = Convert.ToDouble(v.Value, CultureInfo.InvariantCulture);
                return true;
            }
            if (v.Type == JTokenType.Float)
            {
                value = Convert.ToDouble(v.Value, CultureInfo.InvariantCulture);
                return true;
            }
            return false;
        }

        /// <summary>Number.isSafeInteger.</summary>
        internal static bool IsSafeInteger(double d)
        {
            return !double.IsNaN(d) && !double.IsInfinity(d) && Math.Floor(d) == d && Math.Abs(d) <= MaxSafeInteger;
        }

        /// <summary>A JSON number that is a whole number from 1 to 2^31 - 1.</summary>
        internal static bool IsPositiveInt32(JToken token, out int value)
        {
            value = 0;
            if (!TryGetNumber(token, out var d) || !IsSafeInteger(d) || d <= 0 || d > int.MaxValue) return false;
            value = (int)d;
            return true;
        }

        /// <summary>typeof value === "string".</summary>
        internal static bool IsString(JToken token, out string value)
        {
            if (token is JValue v && v.Type == JTokenType.String)
            {
                value = (string)v.Value;
                return true;
            }
            value = null;
            return false;
        }

        // ---- String.prototype.trim and Number(string) ----

        /// <summary>JavaScript's WhiteSpace and LineTerminator characters.</summary>
        private static bool IsJsWhitespace(char c)
        {
            switch (c)
            {
                case (char)0x0009:
                case (char)0x000A:
                case (char)0x000B:
                case (char)0x000C:
                case (char)0x000D:
                case (char)0x0020:
                case (char)0x00A0:
                case (char)0x2028:
                case (char)0x2029:
                case (char)0xFEFF:
                    return true;
                default:
                    return CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.SpaceSeparator;
            }
        }

        /// <summary>String.prototype.trim.</summary>
        internal static string JsTrim(string s)
        {
            var start = 0;
            var end = s.Length;
            while (start < end && IsJsWhitespace(s[start])) start++;
            while (end > start && IsJsWhitespace(s[end - 1])) end--;
            return s.Substring(start, end - start);
        }

        /// <summary>
        /// Number(string): trimmed; "" is 0; [+-]Infinity; 0x / 0o / 0b integers (no sign); decimal literals with an
        /// optional sign, point and exponent; anything else NaN.
        /// </summary>
        internal static double JsStringToNumber(string s)
        {
            s = JsTrim(s);
            if (s.Length == 0) return 0;
            if (s == "Infinity" || s == "+Infinity") return double.PositiveInfinity;
            if (s == "-Infinity") return double.NegativeInfinity;
            if (s.Length >= 2 && s[0] == '0')
            {
                var radix = 0;
                switch (s[1])
                {
                    case 'x': case 'X': radix = 16; break;
                    case 'o': case 'O': radix = 8; break;
                    case 'b': case 'B': radix = 2; break;
                }
                if (radix != 0)
                {
                    if (s.Length == 2) return double.NaN;
                    double v = 0;
                    for (var i = 2; i < s.Length; i++)
                    {
                        var c = char.ToLowerInvariant(s[i]);
                        int d;
                        if (c >= '0' && c <= '9') d = c - '0';
                        else if (c >= 'a' && c <= 'z') d = c - 'a' + 10;
                        else return double.NaN;
                        if (d >= radix) return double.NaN;
                        v = v * radix + d;
                    }
                    return v;
                }
            }
            // [+-]? (digits [. digits?] | . digits) ([eE] [+-]? digits)?
            var j = 0;
            if (s[j] == '+' || s[j] == '-') j++;
            var intDigits = 0;
            while (j < s.Length && s[j] >= '0' && s[j] <= '9') { j++; intDigits++; }
            var fracDigits = 0;
            if (j < s.Length && s[j] == '.')
            {
                j++;
                while (j < s.Length && s[j] >= '0' && s[j] <= '9') { j++; fracDigits++; }
            }
            if (intDigits + fracDigits == 0) return double.NaN;
            if (j < s.Length && (s[j] == 'e' || s[j] == 'E'))
            {
                j++;
                if (j < s.Length && (s[j] == '+' || s[j] == '-')) j++;
                var expDigits = 0;
                while (j < s.Length && s[j] >= '0' && s[j] <= '9') { j++; expDigits++; }
                if (expDigits == 0) return double.NaN;
            }
            if (j != s.Length) return double.NaN;
            return ParseDouble(s);
        }
    }
}
