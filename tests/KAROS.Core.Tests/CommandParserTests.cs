using KAROS.Core.Commands;

namespace KAROS.Core.Tests;

public class CommandParserTests
{
    [Fact]
    public void Parse_TrimsAndNormalizesVerbCaseInsensitively()
    {
        var parsed = CommandParser.Parse("   CoLoR   desktop-bg   #FFFFFF ");
        Assert.NotNull(parsed);
        Assert.Equal("color", parsed.Verb);
        Assert.Equal(["desktop-bg", "#FFFFFF"], parsed.Args);
    }

    [Fact]
    public void Parse_SupportsQuotedPathsWithSpaces()
    {
        var parsed = CommandParser.Parse("cd \"D:\\Kartik\\My Projects\"");
        Assert.NotNull(parsed);
        Assert.Equal("cd", parsed.Verb);
        Assert.Equal(["D:\\Kartik\\My Projects"], parsed.Args);
    }

    [Fact]
    public void Parse_PreservesRawRemainderForTodoText()
    {
        var parsed = CommandParser.Parse("TODO add Finish project documentation & tests");
        Assert.NotNull(parsed);
        Assert.Equal("todo", parsed.Verb);
        Assert.Equal("add Finish project documentation & tests", parsed.Remainder);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Parse_BlankInputReturnsNull(string? input)
    {
        Assert.Null(CommandParser.Parse(input));
    }
}
