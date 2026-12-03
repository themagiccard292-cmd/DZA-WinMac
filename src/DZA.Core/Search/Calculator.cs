using System.Globalization;

namespace DZA.Core.Search;

/// <summary>
/// A small, safe arithmetic evaluator for Spotlight ("12*(3+4)", "2^10", "15% of 80", "sqrt(144)"). It is a hand-written
/// parser: nothing is ever compiled or executed from the input.
/// </summary>
public static class Calculator
{
    public static bool TryEvaluate(string input, out double result)
    {
        result = 0;
        var text = Normalise(input);
        if (text.Length == 0 || !text.Any(char.IsAsciiDigit) || !text.Any(c => "+-*/^%()".Contains(c)) && !text.Contains("sqrt", StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            var parser = new Parser(text);
            result = parser.ParseAll();
            return double.IsFinite(result);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public static string Format(double value) =>
        Math.Abs(value) >= 1e15 || (Math.Abs(value) < 1e-9 && value != 0)
            ? value.ToString("0.#####e+0", CultureInfo.InvariantCulture)
            : Math.Round(value, 10).ToString("#,##0.##########", CultureInfo.InvariantCulture);

    private static string Normalise(string input)
    {
        var t = input.Trim().ToLowerInvariant().Replace('×', '*').Replace('÷', '/').Replace(" ", string.Empty);
        if (t.EndsWith('='))
        {
            t = t[..^1];
        }
        // "15%of80" -> "(15/100)*80"
        var of = t.IndexOf("%of", StringComparison.Ordinal);
        if (of > 0)
        {
            t = $"({t[..of]}/100)*({t[(of + 3)..]})";
        }
        return t;
    }

    private sealed class Parser(string s)
    {
        private int _i;

        public double ParseAll()
        {
            var v = Expression();
            if (_i != s.Length)
            {
                throw new FormatException("Unexpected input.");
            }
            return v;
        }

        private char Peek() => _i < s.Length ? s[_i] : '\0';

        private double Expression()
        {
            var v = Term();
            while (Peek() is '+' or '-')
            {
                var op = s[_i++];
                var r = Term();
                v = op == '+' ? v + r : v - r;
            }
            return v;
        }

        private double Term()
        {
            var v = Power();
            while (Peek() is '*' or '/' or '%')
            {
                var op = s[_i++];
                if (op == '%' && !(char.IsAsciiDigit(Peek()) || Peek() is '(' or '-'))
                {
                    v /= 100;   // trailing percent: "50%" = 0.5
                    continue;
                }
                var r = Power();
                v = op switch
                {
                    '*' => v * r,
                    '/' => r == 0 ? throw new FormatException("Division by zero.") : v / r,
                    _ => r == 0 ? throw new FormatException("Division by zero.") : v % r,
                };
            }
            return v;
        }

        private double Power()
        {
            var b = Unary();
            if (Peek() == '^')
            {
                _i++;
                return Math.Pow(b, Power());   // right-associative
            }
            return b;
        }

        private double Unary()
        {
            if (Peek() == '-')
            {
                _i++;
                return -Unary();
            }
            if (Peek() == '+')
            {
                _i++;
                return Unary();
            }
            return Primary();
        }

        private double Primary()
        {
            if (Peek() == '(')
            {
                _i++;
                var v = Expression();
                Expect(')');
                return v;
            }
            if (char.IsAsciiLetter(Peek()))
            {
                var start = _i;
                while (char.IsAsciiLetter(Peek()))
                {
                    _i++;
                }
                var name = s[start.._i];
                if (name == "pi")
                {
                    return Math.PI;
                }
                if (name == "e")
                {
                    return Math.E;
                }
                Expect('(');
                var arg = Expression();
                Expect(')');
                return name switch
                {
                    "sqrt" => arg < 0 ? throw new FormatException("Negative root.") : Math.Sqrt(arg),
                    "abs" => Math.Abs(arg),
                    "sin" => Math.Sin(arg),
                    "cos" => Math.Cos(arg),
                    "tan" => Math.Tan(arg),
                    "ln" => Math.Log(arg),
                    "log" => Math.Log10(arg),
                    _ => throw new FormatException("Unknown function."),
                };
            }
            var begin = _i;
            while (char.IsAsciiDigit(Peek()) || Peek() == '.')
            {
                _i++;
            }
            if (begin == _i || !double.TryParse(s.AsSpan(begin, _i - begin), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                throw new FormatException("Number expected.");
            }
            return number;
        }

        private void Expect(char c)
        {
            if (Peek() != c)
            {
                throw new FormatException($"'{c}' expected.");
            }
            _i++;
        }
    }
}
