using MagicMatch.Core;

namespace MagicMatch.Tests;

public class LogMaskTests
{
    [Theory]
    [InlineData("Priscilla", "P.")]
    [InlineData(" mary ", "M.")]
    [InlineData("", "?")]
    [InlineData(null, "?")]
    public void Masks_names_to_an_initial(string? name, string expected) =>
        Assert.Equal(expected, LogMask.Name(name));

    [Fact]
    public void Masks_the_name_inside_a_message() =>
        Assert.Equal("Hi P.! Quick question: beach day or city day?",
            LogMask.Text("Hi Priscilla! Quick question: beach day or city day?", "Priscilla"));

    [Fact]
    public void Masks_only_the_whole_name_even_when_it_is_one_letter()
    {
        Assert.Equal("Hey A.! I'm in Miami for a few days, any recommendations?",
            LogMask.Text("Hey A! I'm in Miami for a few days, any recommendations?", "A"));
    }
}
