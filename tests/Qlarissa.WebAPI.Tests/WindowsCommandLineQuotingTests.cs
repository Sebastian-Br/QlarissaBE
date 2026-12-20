using System.Runtime.Versioning;
using Qlarissa.WebAPI.PythonServices;

namespace Qlarissa.WebAPI.Tests;

// The quoting is pure string logic, so it is tested on every platform even though its class is Windows-only.
[SupportedOSPlatform("windows")]
public class WindowsCommandLineQuotingTests
{
    [Theory]
    [InlineData("python", "python")]
    [InlineData("-u", "-u")]
    [InlineData(@"C:\envs\Qlarissa_yfinance\python.exe", @"C:\envs\Qlarissa_yfinance\python.exe")]
    [InlineData(@"C:\scripts\", @"C:\scripts\")]
    [InlineData("line\nbreak", "line\nbreak")]
    public void ArgumentWithoutWhitespaceOrQuotes_IsLeftAsIs(string argument, string expected) =>
        Assert.Equal(expected, WindowsSuspendedProcess.QuoteArgument(argument));

    [Theory]
    [InlineData("", "\"\"")]
    [InlineData("a b", "\"a b\"")]
    [InlineData("a\tb", "\"a\tb\"")]
    [InlineData(@"C:\my scripts\search_api.py", "\"C:\\my scripts\\search_api.py\"")]
    public void EmptyArgumentOrArgumentWithWhitespace_IsWrappedInQuotes(string argument, string expected) =>
        Assert.Equal(expected, WindowsSuspendedProcess.QuoteArgument(argument));

    [Theory]
    [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [InlineData("a\"b", "\"a\\\"b\"")]
    public void EmbeddedQuotes_AreEscapedWithABackslash(string argument, string expected) =>
        Assert.Equal(expected, WindowsSuspendedProcess.QuoteArgument(argument));

    // Pins current behavior: backslashes are never doubled, not even before an escaped quote or the closing quote.
    [Theory]
    [InlineData("a\\\"b", "\"a\\\\\"b\"")]
    [InlineData(@"C:\my dir\", "\"C:\\my dir\\\"")]
    public void Backslashes_AreNeverDoubled(string argument, string expected) =>
        Assert.Equal(expected, WindowsSuspendedProcess.QuoteArgument(argument));
}
