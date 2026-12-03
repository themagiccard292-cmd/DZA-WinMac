using DZA.Core.Search;

namespace DZA.Core.Tests;

public class SpotlightTests
{
    [Theory]
    [InlineData("2+2", 4)]
    [InlineData("12*(3+4)", 84)]
    [InlineData("2^10", 1024)]
    [InlineData("2^3^2", 512)]
    [InlineData("-5+8", 3)]
    [InlineData("15% of 80", 12)]
    [InlineData("sqrt(144)", 12)]
    [InlineData("10/4", 2.5)]
    [InlineData("7 % 4", 3)]
    [InlineData("50%", 0.5)]
    public void Calculator_Evaluates(string input, double expected)
    {
        Assert.True(Calculator.TryEvaluate(input, out var v), input);
        Assert.Equal(expected, v, 9);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("")]
    [InlineData("1/0")]
    [InlineData("2+")]
    [InlineData("(3")]
    [InlineData("notepad")]
    [InlineData("42")]
    public void Calculator_RejectsNonMath(string input) => Assert.False(Calculator.TryEvaluate(input, out _));

    [Fact]
    public void Calculator_FormatsNicely()
    {
        Assert.Equal("1,024", Calculator.Format(1024));
        Assert.Equal("2.5", Calculator.Format(2.5));
        Assert.Equal("0.3", Calculator.Format(0.1 + 0.2));
    }

    private static readonly Candidate[] Apps =
    [
        new(ResultKind.Application, "Visual Studio Code", @"C:\vscode.lnk"),
        new(ResultKind.Application, "Notepad", @"C:\notepad.exe"),
        new(ResultKind.Application, "Notepad++", @"C:\npp.exe"),
        new(ResultKind.Application, "Microsoft Edge", @"C:\edge.exe"),
        new(ResultKind.File, "Notes.txt", @"C:\Users\me\Notes.txt"),
        new(ResultKind.Application, "Calculator", @"C:\calc.exe"),
    ];

    [Fact]
    public void Search_PrefixBeatsContains()
    {
        var r = SpotlightEngine.Search("note", Apps);
        Assert.Equal("Notepad", r[0].Title);
        Assert.Contains(r, x => x.Title == "Notes.txt");
    }

    [Fact]
    public void Search_AppOutranksFileWithSameQuality()
    {
        var r = SpotlightEngine.Search("notepad", Apps);
        Assert.Equal("Notepad", r[0].Title);
        Assert.Equal("Notepad++", r[1].Title);
    }

    [Fact]
    public void Search_InitialsFindVsCode()
    {
        var r = SpotlightEngine.Search("vsc", Apps);
        Assert.Equal("Visual Studio Code", r[0].Title);
    }

    [Fact]
    public void Search_AlwaysOffersWeb_AndCapsResults()
    {
        var r = SpotlightEngine.Search("zzzz", Apps);
        Assert.Single(r);
        Assert.Equal(ResultKind.Web, r[0].Kind);
        Assert.StartsWith("https://www.bing.com/search?q=zzzz", r[0].Target);
        var many = Enumerable.Range(0, 50).Select(i => new Candidate(ResultKind.Application, $"App {i}", $"C:\\a{i}.exe")).ToArray();
        Assert.True(SpotlightEngine.Search("app", many).Count <= SpotlightEngine.MaxResults);
        Assert.Equal(ResultKind.Web, SpotlightEngine.Search("app", many)[^1].Kind);
    }

    [Fact]
    public void Search_CalculationComesFirst()
    {
        var r = SpotlightEngine.Search("12*3", Apps);
        Assert.Equal(ResultKind.Calculation, r[0].Kind);
        Assert.Equal("36", r[0].Title);
    }

    [Fact]
    public void Search_RecentTargetsBoost()
    {
        var cands = new[]
        {
            new Candidate(ResultKind.Application, "Calc One", @"C:\a.exe"),
            new Candidate(ResultKind.Application, "Calc Two", @"C:\b.exe"),
        };
        var r = SpotlightEngine.Search("calc", cands, [@"C:\b.exe"]);
        Assert.Equal("Calc Two", r[0].Title);
    }

    [Fact]
    public void Search_EmptyQueryReturnsNothing() => Assert.Empty(SpotlightEngine.Search("  ", Apps));
}

public class CalendarTests
{
    [Fact]
    public void Grid_Has42Cells_StartsOnFirstDay_AndMarksToday()
    {
        var today = new DateOnly(2026, 12, 3);
        var grid = DZA.Core.Calendar.CalendarMonth.Build(2026, 12, today, DayOfWeek.Sunday);
        Assert.Equal(42, grid.Count);
        Assert.Equal(DayOfWeek.Sunday, grid[0].Date.DayOfWeek);
        // 1 Dec 2026 is a Tuesday: two leading days from November.
        Assert.False(grid[0].InMonth);
        Assert.Equal(new DateOnly(2026, 11, 29), grid[0].Date);
        Assert.True(grid[2].InMonth);
        Assert.Equal(new DateOnly(2026, 12, 1), grid[2].Date);
        Assert.Single(grid, d => d.IsToday);
        Assert.Equal(31, grid.Count(d => d.InMonth));
    }

    [Fact]
    public void Grid_MondayStart_AndLeapFebruary()
    {
        var grid = DZA.Core.Calendar.CalendarMonth.Build(2028, 2, new DateOnly(2028, 2, 29), DayOfWeek.Monday);
        Assert.Equal(DayOfWeek.Monday, grid[0].Date.DayOfWeek);
        Assert.Equal(29, grid.Count(d => d.InMonth));
    }

    [Theory]
    [InlineData(2026, 12, 1, 2027, 1)]
    [InlineData(2026, 1, -1, 2025, 12)]
    [InlineData(2026, 6, 0, 2026, 6)]
    public void Shift_WrapsYears(int y, int m, int delta, int ey, int em) =>
        Assert.Equal((ey, em), DZA.Core.Calendar.CalendarMonth.Shift(y, m, delta));
}
