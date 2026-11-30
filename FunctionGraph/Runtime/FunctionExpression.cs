using System;
using System.Collections.Generic;
using System.Globalization;

namespace FunctionGraphs
{
    /// <summary>
    /// Compiles a text formula in the variable x into a delegate, e.g. "sin(x * 2 * pi) * 0.5 + 2x^2".
    ///
    /// Operators:  + - * / % ^   (^ is right-associative, unary minus supported)
    /// Implicit multiplication: 2x, 3(x+1), (x+1)(x-1), 2sin(x)
    /// Constants:  pi, tau, e
    /// 1 arg:      sin cos tan asin acos atan sinh cosh tanh sqrt cbrt abs floor ceil round sign exp ln log frac saturate
    /// 2 args:     min max pow atan2 mod log(value, base)
    /// 3 args:     clamp(v, lo, hi)  lerp(a, b, t)
    /// Trigonometry works in radians. log(v) is base 10, ln(v) is natural.
    /// </summary>
    public sealed class FunctionExpression
    {
        readonly Func<float, float> fn;

        FunctionExpression(Func<float, float> fn)
        {
            this.fn = fn;
        }

        public float Evaluate(float x)
        {
            return fn(x);
        }

        public static bool TryCompile(string source, out FunctionExpression expression, out string error)
        {
            expression = null;
            error = null;

            if (string.IsNullOrWhiteSpace(source))
            {
                error = "Expression is empty.";
                return false;
            }

            try
            {
                expression = new FunctionExpression(new Parser(source).ParseAll());
                return true;
            }
            catch (ParseException ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // ------------------------------------------------------------------

        sealed class ParseException : Exception
        {
            public ParseException(string message) : base(message) { }
        }

        enum TokenType { Number, Identifier, Plus, Minus, Star, Slash, Percent, Caret, LParen, RParen, Comma, End }

        struct Token
        {
            public TokenType Type;
            public float Number;
            public string Text;
            public int Position;
        }

        static float Mod(float a, float b)
        {
            return a - b * MathF.Floor(a / b);
        }

        static readonly Dictionary<string, Func<float, float>> Functions1 = new Dictionary<string, Func<float, float>>
        {
            { "sin", v => MathF.Sin(v) },
            { "cos", v => MathF.Cos(v) },
            { "tan", v => MathF.Tan(v) },
            { "asin", v => MathF.Asin(v) },
            { "acos", v => MathF.Acos(v) },
            { "atan", v => MathF.Atan(v) },
            { "sinh", v => MathF.Sinh(v) },
            { "cosh", v => MathF.Cosh(v) },
            { "tanh", v => MathF.Tanh(v) },
            { "sqrt", v => MathF.Sqrt(v) },
            { "cbrt", v => MathF.Cbrt(v) },
            { "abs", v => MathF.Abs(v) },
            { "floor", v => MathF.Floor(v) },
            { "ceil", v => MathF.Ceiling(v) },
            { "round", v => MathF.Round(v, MidpointRounding.AwayFromZero) },
            { "sign", v => v > 0f ? 1f : (v < 0f ? -1f : 0f) },
            { "exp", v => MathF.Exp(v) },
            { "ln", v => MathF.Log(v) },
            { "frac", v => v - MathF.Floor(v) },
            { "saturate", v => v < 0f ? 0f : (v > 1f ? 1f : v) },
        };

        static readonly Dictionary<string, Func<float, float, float>> Functions2 = new Dictionary<string, Func<float, float, float>>
        {
            { "min", (a, b) => MathF.Min(a, b) },
            { "max", (a, b) => MathF.Max(a, b) },
            { "pow", (a, b) => MathF.Pow(a, b) },
            { "atan2", (a, b) => MathF.Atan2(a, b) },
            { "mod", (a, b) => Mod(a, b) },
        };

        static readonly Dictionary<string, Func<float, float, float, float>> Functions3 = new Dictionary<string, Func<float, float, float, float>>
        {
            { "clamp", (v, lo, hi) => MathF.Max(lo, MathF.Min(hi, v)) },
            { "lerp", (a, b, t) => a + (b - a) * t },
        };

        static bool IsFunction(string name)
        {
            return name == "log" || Functions1.ContainsKey(name) || Functions2.ContainsKey(name) || Functions3.ContainsKey(name);
        }

        sealed class Parser
        {
            readonly string src;
            int pos;
            Token cur;

            public Parser(string source)
            {
                src = source;
                Advance();
            }

            public Func<float, float> ParseAll()
            {
                var f = ParseAdd();
                if (cur.Type != TokenType.End)
                    throw Fail("Unexpected '" + cur.Text + "'", cur.Position);
                return f;
            }

            // ---------------- grammar ----------------

            Func<float, float> ParseAdd()
            {
                var left = ParseMul();
                while (cur.Type == TokenType.Plus || cur.Type == TokenType.Minus)
                {
                    bool plus = cur.Type == TokenType.Plus;
                    Advance();
                    var l = left;
                    var r = ParseMul();
                    if (plus) left = x => l(x) + r(x);
                    else left = x => l(x) - r(x);
                }
                return left;
            }

            Func<float, float> ParseMul()
            {
                var left = ParseUnary();
                while (true)
                {
                    var l = left;
                    if (cur.Type == TokenType.Star)
                    {
                        Advance();
                        var r = ParseUnary();
                        left = x => l(x) * r(x);
                    }
                    else if (cur.Type == TokenType.Slash)
                    {
                        Advance();
                        var r = ParseUnary();
                        left = x => l(x) / r(x);
                    }
                    else if (cur.Type == TokenType.Percent)
                    {
                        Advance();
                        var r = ParseUnary();
                        left = x => Mod(l(x), r(x));
                    }
                    else if (cur.Type == TokenType.Number || cur.Type == TokenType.Identifier || cur.Type == TokenType.LParen)
                    {
                        // implicit multiplication: 2x, 3(x+1), (a)(b)
                        var r = ParseUnary();
                        left = x => l(x) * r(x);
                    }
                    else
                    {
                        return left;
                    }
                }
            }

            Func<float, float> ParseUnary()
            {
                if (cur.Type == TokenType.Minus)
                {
                    Advance();
                    var f = ParseUnary();
                    return x => -f(x);
                }
                if (cur.Type == TokenType.Plus)
                {
                    Advance();
                    return ParseUnary();
                }
                return ParsePower();
            }

            Func<float, float> ParsePower()
            {
                var b = ParsePrimary();
                if (cur.Type == TokenType.Caret)
                {
                    Advance();
                    var e = ParseUnary(); // right-associative, allows 2^-1
                    return x => MathF.Pow(b(x), e(x));
                }
                return b;
            }

            Func<float, float> ParsePrimary()
            {
                switch (cur.Type)
                {
                    case TokenType.Number:
                    {
                        float v = cur.Number;
                        Advance();
                        return _ => v;
                    }
                    case TokenType.LParen:
                    {
                        Advance();
                        var f = ParseAdd();
                        Expect(TokenType.RParen, "')'");
                        return f;
                    }
                    case TokenType.Identifier:
                        return ParseIdentifier();
                    case TokenType.End:
                        throw Fail("Unexpected end of expression", cur.Position);
                    default:
                        throw Fail("Unexpected '" + cur.Text + "'", cur.Position);
                }
            }

            Func<float, float> ParseIdentifier()
            {
                string name = cur.Text.ToLowerInvariant();
                int at = cur.Position;
                Advance();

                if (cur.Type == TokenType.LParen && IsFunction(name))
                {
                    Advance();
                    var args = new List<Func<float, float>>();
                    if (cur.Type != TokenType.RParen)
                    {
                        do
                        {
                            args.Add(ParseAdd());
                        }
                        while (Accept(TokenType.Comma));
                    }
                    Expect(TokenType.RParen, "')'");
                    return BuildCall(name, args, at);
                }

                switch (name)
                {
                    case "x":
                        return x => x;
                    case "pi":
                    {
                        float v = MathF.PI;
                        return _ => v;
                    }
                    case "tau":
                    {
                        float v = MathF.PI * 2f;
                        return _ => v;
                    }
                    case "e":
                    {
                        float v = MathF.E;
                        return _ => v;
                    }
                }

                throw Fail("Unknown name '" + name + "'", at);
            }

            Func<float, float> BuildCall(string name, List<Func<float, float>> args, int at)
            {
                int n = args.Count;

                if (name == "log")
                {
                    if (n == 1)
                    {
                        var a = args[0];
                        return x => MathF.Log10(a(x));
                    }
                    if (n == 2)
                    {
                        var a = args[0];
                        var b = args[1];
                        return x => MathF.Log(a(x)) / MathF.Log(b(x));
                    }
                    throw Fail("log expects 1 or 2 arguments, got " + n, at);
                }

                if (Functions1.TryGetValue(name, out var f1))
                {
                    Require(name, 1, n, at);
                    var a = args[0];
                    return x => f1(a(x));
                }

                if (Functions2.TryGetValue(name, out var f2))
                {
                    Require(name, 2, n, at);
                    var a = args[0];
                    var b = args[1];
                    return x => f2(a(x), b(x));
                }

                if (Functions3.TryGetValue(name, out var f3))
                {
                    Require(name, 3, n, at);
                    var a = args[0];
                    var b = args[1];
                    var c = args[2];
                    return x => f3(a(x), b(x), c(x));
                }

                throw Fail("Unknown function '" + name + "'", at);
            }

            static void Require(string name, int expected, int actual, int at)
            {
                if (expected != actual)
                    throw Fail(name + " expects " + expected + " argument(s), got " + actual, at);
            }

            // ---------------- tokenizer ----------------

            bool Accept(TokenType type)
            {
                if (cur.Type != type) return false;
                Advance();
                return true;
            }

            void Expect(TokenType type, string what)
            {
                if (cur.Type != type)
                    throw Fail("Expected " + what + " but found '" + cur.Text + "'", cur.Position);
                Advance();
            }

            void Advance()
            {
                while (pos < src.Length && char.IsWhiteSpace(src[pos])) pos++;

                int start = pos;
                if (pos >= src.Length)
                {
                    cur = new Token { Type = TokenType.End, Text = "end of expression", Position = pos };
                    return;
                }

                char c = src[pos];

                if (char.IsDigit(c) || (c == '.' && pos + 1 < src.Length && char.IsDigit(src[pos + 1])))
                {
                    ReadNumber();
                    return;
                }

                if (char.IsLetter(c) || c == '_')
                {
                    while (pos < src.Length && (char.IsLetterOrDigit(src[pos]) || src[pos] == '_')) pos++;
                    cur = new Token { Type = TokenType.Identifier, Text = src.Substring(start, pos - start), Position = start };
                    return;
                }

                pos++;
                TokenType type;
                switch (c)
                {
                    case '+': type = TokenType.Plus; break;
                    case '-': type = TokenType.Minus; break;
                    case '*': type = TokenType.Star; break;
                    case '/': type = TokenType.Slash; break;
                    case '%': type = TokenType.Percent; break;
                    case '^': type = TokenType.Caret; break;
                    case '(': type = TokenType.LParen; break;
                    case ')': type = TokenType.RParen; break;
                    case ',': type = TokenType.Comma; break;
                    default: throw Fail("Unexpected character '" + c + "'", start);
                }
                cur = new Token { Type = type, Text = c.ToString(), Position = start };
            }

            void ReadNumber()
            {
                int start = pos;
                while (pos < src.Length && char.IsDigit(src[pos])) pos++;
                if (pos < src.Length && src[pos] == '.')
                {
                    pos++;
                    while (pos < src.Length && char.IsDigit(src[pos])) pos++;
                }

                // exponent (1e-3). Only if followed by digits, so "2e" still means 2 * e.
                if (pos < src.Length && (src[pos] == 'e' || src[pos] == 'E'))
                {
                    int p = pos + 1;
                    if (p < src.Length && (src[p] == '+' || src[p] == '-')) p++;
                    if (p < src.Length && char.IsDigit(src[p]))
                    {
                        while (p < src.Length && char.IsDigit(src[p])) p++;
                        pos = p;
                    }
                }

                string text = src.Substring(start, pos - start);
                if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value))
                    throw Fail("Invalid number '" + text + "'", start);

                cur = new Token { Type = TokenType.Number, Number = value, Text = text, Position = start };
            }

            static ParseException Fail(string message, int position)
            {
                return new ParseException(message + " (position " + (position + 1) + ")");
            }
        }
    }
}
