using System.Globalization;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 股票公式解析器（支持通达信/同花顺常用语法子集）
/// 支持函数：MA、REF、CROSS、HHV、LLV、ABS、MAX、MIN
/// 支持变量：C/O/H/L/V（收盘价/开盘价/最高价/最低价/成交量）
/// 支持运算符：+ - * / > < >= <= = != AND OR
/// </summary>
public class StockFormulaParser
{
    /// <summary>
    /// 单只股票的 K 线数据点
    /// </summary>
    public class KlinePoint
    {
        public decimal Open { get; set; }
        public decimal Close { get; set; }
        public decimal High { get; set; }
        public decimal Low { get; set; }
        public decimal Volume { get; set; }
    }

    /// <summary>
    /// 编译公式为可执行委托。解析阶段不会访问或生成任何行情数据。
    /// </summary>
    /// <param name="formula">公式字符串</param>
    /// <returns>评估函数：传入 K 线序列和索引，返回是否满足条件</returns>
    /// <exception cref="FormatException">公式为空、语法错误或包含未知函数时抛出</exception>
    public static Func<List<KlinePoint>, int, bool> Compile(string formula)
    {
        if (string.IsNullOrWhiteSpace(formula))
            throw new FormatException("公式不能为空。");

        var expression = new FormulaParser(Tokenize(formula)).Parse();
        return (data, index) =>
        {
            if (data is null) throw new ArgumentNullException(nameof(data));
            if (index < 0 || index >= data.Count) return false;

            try
            {
                var value = expression.Evaluate(data, index);
                return value.HasValue && value.Value != 0m;
            }
            catch (OverflowException ex)
            {
                throw new FormatException($"公式在 K 线索引 {index} 处发生数值溢出。", ex);
            }
        };
    }

    /// <summary>
    /// 评估公式在指定索引处是否成立
    /// </summary>
    public static bool Evaluate(string formula, List<KlinePoint> data, int idx)
    {
        return Compile(formula)(data, idx);
    }

    /// <summary>
    /// 使用每只股票实际传入的 K 线序列筛选，返回最新点满足条件的股票代码。
    /// </summary>
    public static List<string> SelectByFormula(
        string formula,
        Dictionary<string, List<KlinePoint>> stocks)
    {
        if (stocks is null) throw new ArgumentNullException(nameof(stocks));

        var compiled = Compile(formula);
        var result = new List<string>();
        foreach (var (code, data) in stocks)
        {
            if (data.Count == 0) continue;
            if (compiled(data, data.Count - 1)) result.Add(code);
        }
        return result;
    }

    private enum TokenKind
    {
        Number,
        Identifier,
        Variable,
        And,
        Or,
        Plus,
        Minus,
        Multiply,
        Divide,
        Greater,
        Less,
        GreaterOrEqual,
        LessOrEqual,
        Equal,
        NotEqual,
        LeftParenthesis,
        RightParenthesis,
        Comma
    }

    private readonly record struct Token(
        TokenKind Kind,
        string Text,
        decimal Number,
        int Position);

    private enum UnaryOperation
    {
        Plus,
        Minus
    }

    private enum BinaryOperation
    {
        Add,
        Subtract,
        Multiply,
        Divide,
        Greater,
        Less,
        GreaterOrEqual,
        LessOrEqual,
        Equal,
        NotEqual,
        And,
        Or
    }

    private abstract class Expression
    {
        public abstract decimal? Evaluate(List<KlinePoint> data, int index);
    }

    private sealed class ConstantExpression : Expression
    {
        public ConstantExpression(decimal value) => Value = value;

        public decimal Value { get; }

        public override decimal? Evaluate(List<KlinePoint> data, int index) => Value;
    }

    private sealed class VariableExpression : Expression
    {
        private readonly string _name;

        public VariableExpression(string name) => _name = name.ToUpperInvariant();

        public override decimal? Evaluate(List<KlinePoint> data, int index)
        {
            if (index < 0 || index >= data.Count) return null;
            var point = data[index];
            return _name switch
            {
                "C" => point.Close,
                "O" => point.Open,
                "H" => point.High,
                "L" => point.Low,
                "V" => point.Volume,
                _ => throw new FormatException($"未知行情变量 {_name}。")
            };
        }
    }

    private sealed class UnaryExpression : Expression
    {
        private readonly UnaryOperation _operation;
        private readonly Expression _operand;

        public UnaryExpression(UnaryOperation operation, Expression operand)
        {
            _operation = operation;
            _operand = operand;
        }

        public UnaryOperation Operation => _operation;

        public Expression Operand => _operand;

        public override decimal? Evaluate(List<KlinePoint> data, int index)
        {
            var value = _operand.Evaluate(data, index);
            if (!value.HasValue) return null;
            return _operation == UnaryOperation.Minus ? -value.Value : value.Value;
        }
    }

    private sealed class BinaryExpression : Expression
    {
        private readonly BinaryOperation _operation;
        private readonly Expression _left;
        private readonly Expression _right;

        public BinaryExpression(
            BinaryOperation operation,
            Expression left,
            Expression right)
        {
            _operation = operation;
            _left = left;
            _right = right;
        }

        public override decimal? Evaluate(List<KlinePoint> data, int index)
        {
            var left = _left.Evaluate(data, index);
            var right = _right.Evaluate(data, index);
            if (!left.HasValue || !right.HasValue) return null;
            return Apply(left.Value, right.Value, index);
        }

        private decimal Apply(decimal left, decimal right, int index)
        {
            return _operation switch
            {
                BinaryOperation.Add => left + right,
                BinaryOperation.Subtract => left - right,
                BinaryOperation.Multiply => left * right,
                BinaryOperation.Divide => Divide(left, right, index),
                BinaryOperation.Greater => ToDecimal(left > right),
                BinaryOperation.Less => ToDecimal(left < right),
                BinaryOperation.GreaterOrEqual => ToDecimal(left >= right),
                BinaryOperation.LessOrEqual => ToDecimal(left <= right),
                BinaryOperation.Equal => ToDecimal(left == right),
                BinaryOperation.NotEqual => ToDecimal(left != right),
                BinaryOperation.And => ToDecimal(left != 0m && right != 0m),
                BinaryOperation.Or => ToDecimal(left != 0m || right != 0m),
                _ => throw new FormatException("未知二元运算符。")
            };
        }

        private static decimal Divide(decimal left, decimal right, int index)
        {
            if (right == 0m)
                throw new FormatException($"公式在 K 线索引 {index} 处发生除零。");
            return left / right;
        }

        private static decimal ToDecimal(bool value) => value ? 1m : 0m;
    }

    private sealed class FunctionExpression : Expression
    {
        private readonly string _name;
        private readonly IReadOnlyList<Expression> _arguments;
        private readonly int _period;

        public FunctionExpression(
            string name,
            IReadOnlyList<Expression> arguments,
            int period)
        {
            _name = name;
            _arguments = arguments;
            _period = period;
        }

        public override decimal? Evaluate(List<KlinePoint> data, int index)
        {
            return _name switch
            {
                "MA" => MovingAverage(data, index),
                "REF" => Reference(data, index),
                "CROSS" => Cross(data, index),
                "HHV" => Extreme(data, index, true),
                "LLV" => Extreme(data, index, false),
                "ABS" => Absolute(data, index),
                "MAX" => MaximumOrMinimum(data, index, true),
                "MIN" => MaximumOrMinimum(data, index, false),
                _ => throw new FormatException($"未知函数 {_name}。")
            };
        }

        private decimal? MovingAverage(List<KlinePoint> data, int index)
        {
            if (!HasFullWindow(data, index)) return null;

            decimal sum = 0m;
            var start = index - _period + 1;
            for (var i = start; i <= index; i++)
            {
                var value = _arguments[0].Evaluate(data, i);
                if (!value.HasValue) return null;
                sum += value.Value;
            }
            return sum / _period;
        }

        private decimal? Reference(List<KlinePoint> data, int index)
        {
            var target = (long)index - _period;
            if (target < 0 || target >= data.Count) return null;
            return _arguments[0].Evaluate(data, (int)target);
        }

        private decimal? Cross(List<KlinePoint> data, int index)
        {
            if (index <= 0 || index >= data.Count) return null;

            var currentLeft = _arguments[0].Evaluate(data, index);
            var currentRight = _arguments[1].Evaluate(data, index);
            var previousLeft = _arguments[0].Evaluate(data, index - 1);
            var previousRight = _arguments[1].Evaluate(data, index - 1);
            if (!currentLeft.HasValue || !currentRight.HasValue ||
                !previousLeft.HasValue || !previousRight.HasValue)
                return null;

            var crossed = currentLeft.Value > currentRight.Value &&
                          previousLeft.Value <= previousRight.Value;
            return crossed ? 1m : 0m;
        }

        private decimal? Extreme(List<KlinePoint> data, int index, bool highest)
        {
            if (!HasFullWindow(data, index)) return null;

            decimal? result = null;
            var start = index - _period + 1;
            for (var i = start; i <= index; i++)
            {
                var value = _arguments[0].Evaluate(data, i);
                if (!value.HasValue) return null;
                if (!result.HasValue ||
                    (highest ? value.Value > result.Value : value.Value < result.Value))
                    result = value.Value;
            }
            return result;
        }

        private decimal? Absolute(List<KlinePoint> data, int index)
        {
            var value = _arguments[0].Evaluate(data, index);
            return value.HasValue ? Math.Abs(value.Value) : null;
        }

        private decimal? MaximumOrMinimum(
            List<KlinePoint> data,
            int index,
            bool maximum)
        {
            var left = _arguments[0].Evaluate(data, index);
            var right = _arguments[1].Evaluate(data, index);
            if (!left.HasValue || !right.HasValue) return null;
            return maximum
                ? Math.Max(left.Value, right.Value)
                : Math.Min(left.Value, right.Value);
        }

        private bool HasFullWindow(List<KlinePoint> data, int index)
        {
            return index >= 0 && index < data.Count && index >= _period - 1;
        }
    }

    private sealed class FormulaParser
    {
        private readonly IReadOnlyList<Token> _tokens;
        private int _position;

        public FormulaParser(IReadOnlyList<Token> tokens) => _tokens = tokens;

        private Token? Current => _position < _tokens.Count ? _tokens[_position] : null;

        public Expression Parse()
        {
            var expression = ParseOr();
            if (Current.HasValue)
                throw Error(Current.Value, $"意外的标记“{Current.Value.Text}”。");
            return expression;
        }

        private Expression ParseOr()
        {
            var left = ParseAnd();
            while (Match(TokenKind.Or))
                left = new BinaryExpression(BinaryOperation.Or, left, ParseAnd());
            return left;
        }

        private Expression ParseAnd()
        {
            var left = ParseComparison();
            while (Match(TokenKind.And))
                left = new BinaryExpression(BinaryOperation.And, left, ParseComparison());
            return left;
        }

        private Expression ParseComparison()
        {
            var left = ParseAdditive();
            while (Current.HasValue && TryGetComparison(Current.Value.Kind, out var operation))
            {
                _position++;
                left = new BinaryExpression(operation, left, ParseAdditive());
            }
            return left;
        }

        private Expression ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (Current.HasValue &&
                   (Current.Value.Kind == TokenKind.Plus || Current.Value.Kind == TokenKind.Minus))
            {
                var operation = Current.Value.Kind == TokenKind.Plus
                    ? BinaryOperation.Add
                    : BinaryOperation.Subtract;
                _position++;
                left = new BinaryExpression(operation, left, ParseMultiplicative());
            }
            return left;
        }

        private Expression ParseMultiplicative()
        {
            var left = ParseUnary();
            while (Current.HasValue &&
                   (Current.Value.Kind == TokenKind.Multiply || Current.Value.Kind == TokenKind.Divide))
            {
                var operation = Current.Value.Kind == TokenKind.Multiply
                    ? BinaryOperation.Multiply
                    : BinaryOperation.Divide;
                _position++;
                left = new BinaryExpression(operation, left, ParseUnary());
            }
            return left;
        }

        private Expression ParseUnary()
        {
            if (Match(TokenKind.Plus))
                return new UnaryExpression(UnaryOperation.Plus, ParseUnary());
            if (Match(TokenKind.Minus))
                return new UnaryExpression(UnaryOperation.Minus, ParseUnary());
            return ParsePrimary();
        }

        private Expression ParsePrimary()
        {
            if (!Current.HasValue)
                throw new FormatException("公式意外结束，缺少操作数或右括号。");

            var token = Current.Value;
            if (token.Kind == TokenKind.Number)
            {
                _position++;
                return new ConstantExpression(token.Number);
            }
            if (token.Kind == TokenKind.Variable)
            {
                _position++;
                return new VariableExpression(token.Text);
            }
            if (token.Kind == TokenKind.Identifier)
                return ParseFunction();
            if (token.Kind == TokenKind.LeftParenthesis)
            {
                _position++;
                var expression = ParseOr();
                Expect(TokenKind.RightParenthesis, "缺少右括号“）”。");
                return expression;
            }
            throw Error(token, $"此处应为数字、行情变量、函数或括号，实际为“{token.Text}”。");
        }

        private Expression ParseFunction()
        {
            var nameToken = Current!.Value;
            var name = nameToken.Text.ToUpperInvariant();
            var arity = GetFunctionArity(nameToken);
            _position++;
            Expect(TokenKind.LeftParenthesis, $"函数 {name} 后必须跟左括号“（”。");

            var arguments = new List<Expression>();
            if (!Match(TokenKind.RightParenthesis))
            {
                arguments.Add(ParseOr());
                while (Match(TokenKind.Comma)) arguments.Add(ParseOr());
                Expect(TokenKind.RightParenthesis, $"函数 {name} 缺少右括号“）”。");
            }
            if (arguments.Count != arity)
                throw Error(nameToken, $"函数 {name} 需要 {arity} 个参数，实际为 {arguments.Count} 个。");

            var period = RequiresPeriod(name)
                ? ReadPeriod(arguments[1], nameToken, name == "REF")
                : 0;
            return new FunctionExpression(name, arguments, period);
        }

        private static int ReadPeriod(
            Expression expression,
            Token functionToken,
            bool allowZero)
        {
            var value = GetConstantValue(expression);
            if (!value.HasValue || value.Value != decimal.Truncate(value.Value) ||
                value.Value < int.MinValue || value.Value > int.MaxValue)
                throw Error(functionToken, "周期参数必须是整数常量。");

            var period = (int)value.Value;
            var minimum = allowZero ? 0 : 1;
            if (period < minimum)
                throw Error(functionToken, $"周期参数必须大于或等于 {minimum}。");
            return period;
        }

        private static decimal? GetConstantValue(Expression expression)
        {
            if (expression is ConstantExpression constant) return constant.Value;
            if (expression is not UnaryExpression unary ||
                unary.Operand is not ConstantExpression operand)
                return null;
            return unary.Operation == UnaryOperation.Minus ? -operand.Value : operand.Value;
        }

        private static int GetFunctionArity(Token token)
        {
            return token.Text.ToUpperInvariant() switch
            {
                "ABS" => 1,
                "MA" or "REF" or "CROSS" or "HHV" or "LLV" or "MAX" or "MIN" => 2,
                _ => throw Error(token, $"未知函数“{token.Text}”。")
            };
        }

        private static bool RequiresPeriod(string name)
        {
            return name is "MA" or "REF" or "HHV" or "LLV";
        }

        private static bool TryGetComparison(
            TokenKind kind,
            out BinaryOperation operation)
        {
            operation = kind switch
            {
                TokenKind.Greater => BinaryOperation.Greater,
                TokenKind.Less => BinaryOperation.Less,
                TokenKind.GreaterOrEqual => BinaryOperation.GreaterOrEqual,
                TokenKind.LessOrEqual => BinaryOperation.LessOrEqual,
                TokenKind.Equal => BinaryOperation.Equal,
                TokenKind.NotEqual => BinaryOperation.NotEqual,
                _ => default
            };
            return kind is TokenKind.Greater or TokenKind.Less or TokenKind.GreaterOrEqual
                or TokenKind.LessOrEqual or TokenKind.Equal or TokenKind.NotEqual;
        }

        private bool Match(TokenKind kind)
        {
            if (!Current.HasValue || Current.Value.Kind != kind) return false;
            _position++;
            return true;
        }

        private void Expect(TokenKind kind, string message)
        {
            if (!Current.HasValue) throw new FormatException(message);
            if (Current.Value.Kind != kind) throw Error(Current.Value, message);
            _position++;
        }

        private static FormatException Error(Token token, string message)
        {
            return new FormatException($"公式第 {token.Position + 1} 个字符附近：{message}");
        }
    }

    private static List<Token> Tokenize(string formula)
    {
        var tokens = new List<Token>();
        var position = 0;
        while (position < formula.Length)
        {
            if (char.IsWhiteSpace(formula[position]))
            {
                position++;
                continue;
            }
            if (char.IsLetter(formula[position]))
            {
                tokens.Add(ReadIdentifier(formula, ref position));
                continue;
            }
            if (char.IsDigit(formula[position]) ||
                (formula[position] == '.' && position + 1 < formula.Length &&
                 char.IsDigit(formula[position + 1])))
            {
                tokens.Add(ReadNumber(formula, ref position));
                continue;
            }
            tokens.Add(ReadOperator(formula, ref position));
        }
        return tokens;
    }

    private static Token ReadIdentifier(string formula, ref int position)
    {
        var start = position;
        while (position < formula.Length &&
               (char.IsLetterOrDigit(formula[position]) || formula[position] == '_'))
            position++;

        var text = formula[start..position];
        var upper = text.ToUpperInvariant();
        if (upper == "AND") return new Token(TokenKind.And, text, 0m, start);
        if (upper == "OR") return new Token(TokenKind.Or, text, 0m, start);
        var kind = upper.Length == 1 && "COHLV".Contains(upper)
            ? TokenKind.Variable
            : TokenKind.Identifier;
        return new Token(kind, text, 0m, start);
    }

    private static Token ReadNumber(string formula, ref int position)
    {
        var start = position;
        while (position < formula.Length && char.IsDigit(formula[position])) position++;
        if (position < formula.Length && formula[position] == '.')
        {
            position++;
            while (position < formula.Length && char.IsDigit(formula[position])) position++;
        }

        var text = formula[start..position];
        if (!decimal.TryParse(
                text,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var value))
            throw new FormatException($"公式第 {start + 1} 个字符附近：无效数字“{text}”。");
        return new Token(TokenKind.Number, text, value, start);
    }

    private static Token ReadOperator(string formula, ref int position)
    {
        var start = position;
        var current = formula[position++];
        var hasEqual = position < formula.Length && formula[position] == '=';
        var kind = current switch
        {
            '+' => TokenKind.Plus,
            '-' => TokenKind.Minus,
            '*' => TokenKind.Multiply,
            '/' => TokenKind.Divide,
            '(' => TokenKind.LeftParenthesis,
            ')' => TokenKind.RightParenthesis,
            ',' => TokenKind.Comma,
            '>' => TakeEqual(formula, ref position, TokenKind.GreaterOrEqual, TokenKind.Greater),
            '<' => TakeEqual(formula, ref position, TokenKind.LessOrEqual, TokenKind.Less),
            '=' => TakeEqual(formula, ref position, TokenKind.Equal, TokenKind.Equal),
            '!' when hasEqual => TakeEqual(
                formula,
                ref position,
                TokenKind.NotEqual,
                TokenKind.NotEqual),
            _ => throw new FormatException($"公式第 {start + 1} 个字符：无法识别“{current}”。")
        };
        return new Token(kind, formula[start..position], 0m, start);
    }

    private static TokenKind TakeEqual(
        string formula,
        ref int position,
        TokenKind withEqual,
        TokenKind withoutEqual)
    {
        if (position >= formula.Length || formula[position] != '=') return withoutEqual;
        position++;
        return withEqual;
    }
}
