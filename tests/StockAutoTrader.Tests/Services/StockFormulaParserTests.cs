using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>
/// 股票公式解析与序列求值测试
/// </summary>
public class StockFormulaParserTests
{
    /// <summary>
    /// 验证算术、比较、逻辑运算符及普通函数均使用真实表达式结果
    /// </summary>
    [Fact]
    public void Evaluate_ArithmeticLogicAndFunctions_ReturnsExpectedResult()
    {
        var data = new List<StockFormulaParser.KlinePoint>
        {
            Point(9m, 10m, 12m, 8m, 100m),
            Point(10m, 12m, 14m, 9m, 120m),
            Point(11m, 14m, 16m, 10m, 140m)
        };
        const string formula = "MA(C,3)=12 AND HHV(H,3)=16 AND LLV(L,3)=8 " +
                               "AND ABS(O-C)=3 AND MAX(C,REF(C,1))=14 " +
                               "AND MIN(C,REF(C,1))=12 AND (C+O)/2=12.5 " +
                               "AND C!=O AND (C<O OR V=140)";

        var result = StockFormulaParser.Evaluate(formula, data, 2);

        Assert.True(result);
    }

    /// <summary>
    /// 验证金叉必须同时满足当前上穿和前一点未上穿，批量筛选使用各自 K 线
    /// </summary>
    [Fact]
    public void SelectByFormula_GoldenCross_UsesCurrentAndPreviousPoints()
    {
        var crossing = Closes(10m, 9m, 8m, 9m, 12m);
        var alreadyAbove = Closes(8m, 9m, 10m, 11m, 12m);
        var stocks = new Dictionary<string, List<StockFormulaParser.KlinePoint>>
        {
            ["GOLDEN"] = crossing,
            ["ABOVE"] = alreadyAbove,
            ["EMPTY"] = new()
        };
        const string formula = "CROSS(MA(C,2),MA(C,3))";

        Assert.False(StockFormulaParser.Evaluate(formula, crossing, 3));
        Assert.True(StockFormulaParser.Evaluate(formula, crossing, 4));
        Assert.False(StockFormulaParser.Evaluate(formula, alreadyAbove, 4));

        var selected = StockFormulaParser.SelectByFormula(formula, stocks);

        var code = Assert.Single(selected);
        Assert.Equal("GOLDEN", code);
    }

    /// <summary>
    /// 验证 REF 对任意表达式逐点引用，而非固定返回前一日收盘价
    /// </summary>
    [Fact]
    public void Evaluate_ReferenceOfExpression_UsesReferencedExpressionValue()
    {
        var data = new List<StockFormulaParser.KlinePoint>
        {
            Point(10m, 12m, 13m, 9m),
            Point(20m, 24m, 25m, 19m),
            Point(30m, 36m, 37m, 29m)
        };

        var result = StockFormulaParser.Evaluate(
            "REF(C+O,1)=44 AND REF(C/O,1)=1.2",
            data,
            2);

        Assert.True(result);
    }

    /// <summary>
    /// 验证未知函数、错误参数和残缺语法均抛出可诊断异常
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("UNKNOWN(C,1)")]
    [InlineData("MA(C)")]
    [InlineData("MA(C,0)")]
    [InlineData("REF(C,-1)")]
    [InlineData("CROSS(C)")]
    [InlineData("ABS(C,O)")]
    [InlineData("C >")]
    [InlineData("(C > O")]
    [InlineData("C > 0 $")]
    [InlineData("C > 0 TRAILING")]
    public void Compile_InvalidFormula_ThrowsFormatException(string formula)
    {
        var exception = Assert.Throws<FormatException>(
            () => StockFormulaParser.Compile(formula));

        Assert.False(string.IsNullOrWhiteSpace(exception.Message));
    }

    /// <summary>
    /// 验证 MA、REF、CROSS、HHV、LLV 历史不足时不选中
    /// </summary>
    [Fact]
    public void Evaluate_InsufficientHistory_ReturnsFalse()
    {
        var data = Closes(10m, 11m);

        Assert.False(StockFormulaParser.Evaluate("CROSS(C,O)", data, 0));
        Assert.False(StockFormulaParser.Evaluate(
            "CROSS(MA(C,2),C)",
            Closes(11m, 10m),
            1));
        Assert.False(StockFormulaParser.Evaluate("REF(C,1)>0", data, 0));
        Assert.False(StockFormulaParser.Evaluate("MA(C,2)>0", data, 0));
        Assert.False(StockFormulaParser.Evaluate("HHV(H,3)>0", data, 1));
        Assert.False(StockFormulaParser.Evaluate("LLV(L,3)>0", data, 1));
        Assert.False(StockFormulaParser.Evaluate("REF(C,1)>0 OR C>0", data, 0));
    }

    /// <summary>
    /// 验证除零不再被静默转换为零
    /// </summary>
    [Fact]
    public void Evaluate_DivisionByZero_ThrowsFormatException()
    {
        var data = Closes(10m);
        var compiled = StockFormulaParser.Compile("C/0>1");

        var exception = Assert.Throws<FormatException>(() => compiled(data, 0));

        Assert.Contains("除零", exception.Message);
    }

    private static StockFormulaParser.KlinePoint Point(
        decimal open,
        decimal close,
        decimal high,
        decimal low,
        decimal volume = 0m)
    {
        return new StockFormulaParser.KlinePoint
        {
            Open = open,
            Close = close,
            High = high,
            Low = low,
            Volume = volume
        };
    }

    private static List<StockFormulaParser.KlinePoint> Closes(params decimal[] closes)
    {
        return closes.Select(close => Point(close, close, close, close)).ToList();
    }
}
