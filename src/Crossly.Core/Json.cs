// A small JSON reader that keeps character offsets: the editor features need to know where every key
// and value is in the text, which System.Text.Json and Newtonsoft do not give. It accepts comments and
// trailing commas (like the VS JSON editor), and on a syntax error keeps the part it read so far, so hover
// and completion still work in a half-typed file.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Crossly.Core
{
    public enum JsonKind { Object, Array, String, Number, Boolean, Null }

    public sealed class JsonProperty
    {
        public string Key;
        /// <summary>Span of the key token, quotes included.</summary>
        public int KeyStart, KeyEnd;
        /// <summary>The value; null when the text ends (or breaks) before it.</summary>
        public JsonNode Value;
        public JsonNode Owner;
    }

    public sealed class JsonNode
    {
        public JsonKind Kind;
        /// <summary>Span [Start, End) in the text.</summary>
        public int Start, End;
        public JsonNode Parent;
        /// <summary>The property this node is the value of, if any.</summary>
        public JsonProperty ParentProperty;
        public readonly List<JsonProperty> Properties = new List<JsonProperty>();
        public readonly List<JsonNode> Items = new List<JsonNode>();
        public string StringValue;
        public double NumberValue;
        public bool BoolValue;
        public string RawNumber;

        public bool IsInteger => Kind == JsonKind.Number && Math.Floor(NumberValue) == NumberValue && !double.IsInfinity(NumberValue);

        public JsonProperty GetProperty(string key)
        {
            if (Kind != JsonKind.Object) return null;
            // JSON allows duplicate keys; like JSON.parse, the last one wins.
            for (int i = Properties.Count - 1; i >= 0; i--) if (Properties[i].Key == key) return Properties[i];
            return null;
        }

        public JsonNode Get(string key) => GetProperty(key)?.Value;

        public string GetString(string key)
        {
            var n = Get(key);
            return n != null && n.Kind == JsonKind.String ? n.StringValue : null;
        }

        public bool Has(string key) => GetProperty(key) != null;

        /// <summary>Distinct keys, in order of last occurrence semantics (first position kept).</summary>
        public IEnumerable<string> Keys
        {
            get
            {
                var seen = new HashSet<string>();
                foreach (var p in Properties) if (seen.Add(p.Key)) yield return p.Key;
            }
        }

        public static string TypeName(JsonNode n)
        {
            if (n == null) return "nothing";
            switch (n.Kind)
            {
                case JsonKind.Object: return "object";
                case JsonKind.Array: return "array";
                case JsonKind.String: return "string";
                case JsonKind.Boolean: return "boolean";
                case JsonKind.Null: return "null";
                default: return n.IsInteger ? "integer" : "number";
            }
        }

        /// <summary>The value as compact JSON text.</summary>
        public string ToJson()
        {
            var sb = new StringBuilder();
            Write(sb);
            return sb.ToString();
        }

        void Write(StringBuilder sb)
        {
            switch (Kind)
            {
                case JsonKind.Object:
                    sb.Append('{');
                    bool first = true;
                    foreach (var k in Keys)
                    {
                        if (!first) sb.Append(',');
                        first = false;
                        sb.Append(Quote(k)).Append(':');
                        var v = Get(k);
                        if (v == null) sb.Append("null"); else v.Write(sb);
                    }
                    sb.Append('}');
                    break;
                case JsonKind.Array:
                    sb.Append('[');
                    for (int i = 0; i < Items.Count; i++)
                    {
                        if (i > 0) sb.Append(',');
                        Items[i].Write(sb);
                    }
                    sb.Append(']');
                    break;
                case JsonKind.String: sb.Append(Quote(StringValue)); break;
                case JsonKind.Boolean: sb.Append(BoolValue ? "true" : "false"); break;
                case JsonKind.Null: sb.Append("null"); break;
                default: sb.Append(RawNumber ?? NumberValue.ToString("R", CultureInfo.InvariantCulture)); break;
            }
        }

        public static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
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
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        public static bool DeepEquals(JsonNode a, JsonNode b)
        {
            if (a == null || b == null) return a == b;
            if (a.Kind != b.Kind) return false;
            switch (a.Kind)
            {
                case JsonKind.Object:
                    var ka = new List<string>(a.Keys);
                    var kb = new HashSet<string>(b.Keys);
                    if (ka.Count != kb.Count) return false;
                    foreach (var k in ka) if (!kb.Contains(k) || !DeepEquals(a.Get(k), b.Get(k))) return false;
                    return true;
                case JsonKind.Array:
                    if (a.Items.Count != b.Items.Count) return false;
                    for (int i = 0; i < a.Items.Count; i++) if (!DeepEquals(a.Items[i], b.Items[i])) return false;
                    return true;
                case JsonKind.String: return a.StringValue == b.StringValue;
                case JsonKind.Boolean: return a.BoolValue == b.BoolValue;
                case JsonKind.Null: return true;
                default: return a.NumberValue == b.NumberValue;
            }
        }
    }

    public enum TokenKind { LBrace, RBrace, LBracket, RBracket, Colon, Comma, String, Number, True, False, Null, Unknown, EOF }

    public sealed class JsonToken
    {
        public TokenKind Kind;
        public int Start, End;
        /// <summary>Decoded string value (String tokens) or raw text (others).</summary>
        public string Value;
        /// <summary>A string with no closing quote before the end of the line.</summary>
        public bool Unterminated;
        public string Error;
    }

    public sealed class JsonScanner
    {
        readonly string _text;
        int _pos;

        public JsonScanner(string text) { _text = text ?? ""; }

        public JsonToken Next()
        {
            SkipTrivia();
            int start = _pos;
            if (_pos >= _text.Length) return new JsonToken { Kind = TokenKind.EOF, Start = start, End = start };
            char c = _text[_pos];
            switch (c)
            {
                case '{': _pos++; return Tok(TokenKind.LBrace, start);
                case '}': _pos++; return Tok(TokenKind.RBrace, start);
                case '[': _pos++; return Tok(TokenKind.LBracket, start);
                case ']': _pos++; return Tok(TokenKind.RBracket, start);
                case ':': _pos++; return Tok(TokenKind.Colon, start);
                case ',': _pos++; return Tok(TokenKind.Comma, start);
                case '"': return ScanString(start);
            }
            if (c == '-' || (c >= '0' && c <= '9')) return ScanNumber(start);
            while (_pos < _text.Length && IsWordChar(_text[_pos])) _pos++;
            if (_pos == start) _pos++;
            var word = _text.Substring(start, _pos - start);
            var kind = word == "true" ? TokenKind.True : word == "false" ? TokenKind.False : word == "null" ? TokenKind.Null : TokenKind.Unknown;
            return new JsonToken { Kind = kind, Start = start, End = _pos, Value = word };
        }

        static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '-' || c == '.' || c == '$';

        JsonToken Tok(TokenKind k, int start) => new JsonToken { Kind = k, Start = start, End = _pos, Value = _text.Substring(start, _pos - start) };

        void SkipTrivia()
        {
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '﻿') { _pos++; continue; }
                if (c == '/' && _pos + 1 < _text.Length && _text[_pos + 1] == '/')
                {
                    while (_pos < _text.Length && _text[_pos] != '\n') _pos++;
                    continue;
                }
                if (c == '/' && _pos + 1 < _text.Length && _text[_pos + 1] == '*')
                {
                    int end = _text.IndexOf("*/", _pos + 2, StringComparison.Ordinal);
                    _pos = end < 0 ? _text.Length : end + 2;
                    continue;
                }
                break;
            }
        }

        JsonToken ScanString(int start)
        {
            _pos++; // opening quote
            var sb = new StringBuilder();
            while (_pos < _text.Length)
            {
                char c = _text[_pos];
                if (c == '"')
                {
                    _pos++;
                    return new JsonToken { Kind = TokenKind.String, Start = start, End = _pos, Value = sb.ToString() };
                }
                if (c == '\n' || c == '\r') break;
                if (c == '\\' && _pos + 1 < _text.Length)
                {
                    char e = _text[_pos + 1];
                    _pos += 2;
                    switch (e)
                    {
                        case 'n': sb.Append('\n'); break;
                        case 't': sb.Append('\t'); break;
                        case 'r': sb.Append('\r'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'u':
                            if (_pos + 4 <= _text.Length && int.TryParse(_text.Substring(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int cp))
                            {
                                sb.Append((char)cp);
                                _pos += 4;
                            }
                            break;
                        default: sb.Append(e); break;
                    }
                    continue;
                }
                sb.Append(c);
                _pos++;
            }
            return new JsonToken { Kind = TokenKind.String, Start = start, End = _pos, Value = sb.ToString(), Unterminated = true, Error = "Unterminated string" };
        }

        JsonToken ScanNumber(int start)
        {
            if (_text[_pos] == '-') _pos++;
            while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.' || _text[_pos] == 'e' || _text[_pos] == 'E' || _text[_pos] == '+' || _text[_pos] == '-')) _pos++;
            var raw = _text.Substring(start, _pos - start);
            var t = new JsonToken { Kind = TokenKind.Number, Start = start, End = _pos, Value = raw };
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) t.Error = "Invalid number";
            return t;
        }
    }

    public sealed class JsonParseResult
    {
        /// <summary>The root value; partial when <see cref="Error"/> is set; null when nothing was read.</summary>
        public JsonNode Root;
        public string Error;
        public int ErrorOffset;
        public bool Ok => Error == null;
    }

    public static class JsonParser
    {
        sealed class ParseException : Exception
        {
            public readonly int Offset;
            public ParseException(string message, int offset) : base(message) { Offset = offset; }
        }

        public static JsonParseResult Parse(string text)
        {
            var scanner = new JsonScanner(text);
            var result = new JsonParseResult();
            var state = new State { Scanner = scanner };
            try
            {
                state.Advance();
                if (state.Tok.Kind == TokenKind.EOF) throw new ParseException("Empty document", 0);
                result.Root = state.ParseValue(null, null, r => result.Root = r);
                if (state.Tok.Kind != TokenKind.EOF) throw new ParseException("Unexpected content after the end of the document", state.Tok.Start);
            }
            catch (ParseException e)
            {
                result.Error = e.Message;
                result.ErrorOffset = e.Offset;
            }
            return result;
        }

        sealed class State
        {
            public JsonScanner Scanner;
            public JsonToken Tok;

            public void Advance()
            {
                Tok = Scanner.Next();
                if (Tok.Error != null) throw new ParseException(Tok.Error, Tok.Start);
                if (Tok.Kind == TokenKind.Unknown) throw new ParseException($"Unexpected \"{Tok.Value}\"", Tok.Start);
            }

            public JsonNode ParseValue(JsonNode parent, JsonProperty prop, Action<JsonNode> attach)
            {
                var t = Tok;
                var node = new JsonNode { Start = t.Start, End = t.End, Parent = parent, ParentProperty = prop };
                switch (t.Kind)
                {
                    case TokenKind.LBrace:
                        node.Kind = JsonKind.Object;
                        attach(node);
                        ParseObject(node);
                        return node;
                    case TokenKind.LBracket:
                        node.Kind = JsonKind.Array;
                        attach(node);
                        ParseArray(node);
                        return node;
                    case TokenKind.String:
                        node.Kind = JsonKind.String;
                        node.StringValue = t.Value;
                        break;
                    case TokenKind.Number:
                        node.Kind = JsonKind.Number;
                        node.RawNumber = t.Value;
                        node.NumberValue = double.Parse(t.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                        break;
                    case TokenKind.True:
                    case TokenKind.False:
                        node.Kind = JsonKind.Boolean;
                        node.BoolValue = t.Kind == TokenKind.True;
                        break;
                    case TokenKind.Null:
                        node.Kind = JsonKind.Null;
                        break;
                    case TokenKind.EOF:
                        throw new ParseException("Unexpected end of the document: a value is missing", t.Start);
                    default:
                        throw new ParseException($"Expected a value, found \"{t.Value}\"", t.Start);
                }
                attach(node);
                Advance();
                return node;
            }

            void ParseObject(JsonNode obj)
            {
                Advance(); // {
                while (true)
                {
                    if (Tok.Kind == TokenKind.RBrace) { obj.End = Tok.End; Advance(); return; }
                    if (Tok.Kind != TokenKind.String)
                    {
                        obj.End = Tok.Start;
                        throw new ParseException(Tok.Kind == TokenKind.EOF ? "Unexpected end of the document: \"}\" is missing" : "Expected a property name in double quotes", Tok.Start);
                    }
                    var p = new JsonProperty { Key = Tok.Value, KeyStart = Tok.Start, KeyEnd = Tok.End, Owner = obj };
                    obj.Properties.Add(p);
                    obj.End = Tok.End;
                    Advance();
                    if (Tok.Kind != TokenKind.Colon) throw new ParseException("Expected \":\" after the property name", Tok.Start);
                    obj.End = Tok.End;
                    Advance();
                    ParseValue(obj, p, v => p.Value = v);
                    obj.End = p.Value.End;
                    if (Tok.Kind == TokenKind.Comma) { obj.End = Tok.End; Advance(); continue; }
                    if (Tok.Kind == TokenKind.RBrace) continue;
                    throw new ParseException(Tok.Kind == TokenKind.EOF ? "Unexpected end of the document: \"}\" is missing" : "Expected \",\" or \"}\"", Tok.Start);
                }
            }

            void ParseArray(JsonNode arr)
            {
                Advance(); // [
                while (true)
                {
                    if (Tok.Kind == TokenKind.RBracket) { arr.End = Tok.End; Advance(); return; }
                    var item = ParseValue(arr, null, v => arr.Items.Add(v));
                    arr.End = item.End;
                    if (Tok.Kind == TokenKind.Comma) { arr.End = Tok.End; Advance(); continue; }
                    if (Tok.Kind == TokenKind.RBracket) continue;
                    throw new ParseException(Tok.Kind == TokenKind.EOF ? "Unexpected end of the document: \"]\" is missing" : "Expected \",\" or \"]\"", Tok.Start);
                }
            }
        }

        /// <summary>The node at a path of keys (string) and indexes (int), or null.</summary>
        public static JsonNode NodeAt(JsonNode root, IList<object> path)
        {
            var n = root;
            foreach (var seg in path)
            {
                if (n == null) return null;
                if (seg is string k) n = n.Kind == JsonKind.Object ? n.Get(k) : null;
                else if (seg is int i) n = n.Kind == JsonKind.Array && i >= 0 && i < n.Items.Count ? n.Items[i] : null;
                else return null;
            }
            return n;
        }
    }

    /// <summary>Where an offset is in a JSON document (like jsonc-parser's getLocation).</summary>
    public sealed class JsonLocation
    {
        /// <summary>
        /// The path of the value at the offset. When <see cref="AtPropertyKey"/>, the path of the object whose key is
        /// being written, and <see cref="PartialKey"/> holds the key text so far.
        /// </summary>
        public List<object> Path = new List<object>();
        public bool AtPropertyKey;
        public string PartialKey;
        /// <summary>The token under the offset (a string, number or word), or null between tokens.</summary>
        public JsonToken Token;
        /// <summary>The offset is inside a string token (after its opening quote).</summary>
        public bool InString;

        public static JsonLocation At(string text, int offset)
        {
            var scanner = new JsonScanner(text);
            var frames = new List<Frame>();
            while (true)
            {
                var t = scanner.Next();
                if (t.Kind == TokenKind.EOF || t.Start >= offset) return Build(frames, null, offset);
                if (t.Kind == TokenKind.String)
                {
                    if (offset < t.End || (t.Unterminated && offset <= t.End)) return Build(frames, t, offset);
                }
                else if ((t.Kind == TokenKind.Number || t.Kind == TokenKind.True || t.Kind == TokenKind.False || t.Kind == TokenKind.Null || t.Kind == TokenKind.Unknown) && offset <= t.End)
                {
                    return Build(frames, t, offset);
                }
                Apply(frames, t);
            }
        }

        sealed class Frame
        {
            public bool IsObject;
            public bool ExpectKey;
            public string Key;
            public int Index;
        }

        static void Apply(List<Frame> frames, JsonToken t)
        {
            var top = frames.Count > 0 ? frames[frames.Count - 1] : null;
            switch (t.Kind)
            {
                case TokenKind.LBrace: frames.Add(new Frame { IsObject = true, ExpectKey = true }); break;
                case TokenKind.LBracket: frames.Add(new Frame { IsObject = false }); break;
                case TokenKind.RBrace:
                case TokenKind.RBracket:
                    if (frames.Count > 0) frames.RemoveAt(frames.Count - 1);
                    break;
                case TokenKind.Colon:
                    if (top != null && top.IsObject) top.ExpectKey = false;
                    break;
                case TokenKind.Comma:
                    if (top == null) break;
                    if (top.IsObject) { top.ExpectKey = true; top.Key = null; }
                    else top.Index++;
                    break;
                case TokenKind.String:
                    if (top != null && top.IsObject && top.ExpectKey) top.Key = t.Value;
                    break;
            }
        }

        static JsonLocation Build(List<Frame> frames, JsonToken token, int offset)
        {
            var loc = new JsonLocation { Token = token, InString = token != null && token.Kind == TokenKind.String && offset > token.Start };
            for (int i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                bool last = i == frames.Count - 1;
                if (!last)
                {
                    if (f.IsObject) loc.Path.Add(f.Key ?? "");
                    else loc.Path.Add(f.Index);
                    continue;
                }
                if (f.IsObject)
                {
                    if (f.ExpectKey)
                    {
                        loc.AtPropertyKey = true;
                        loc.PartialKey = token != null && token.Kind == TokenKind.String ? token.Value : "";
                    }
                    else loc.Path.Add(f.Key ?? "");
                }
                else loc.Path.Add(f.Index);
            }
            return loc;
        }
    }
}
