using LumaBeauty.Application.Files;

namespace LumaBeauty.UnitTests;

public sealed class FileNamesTests
{
    [Theory]
    [InlineData("photo.png", "photo.png")]
    [InlineData("Summer Look.PNG", "Summer Look.PNG")]
    [InlineData(@"..\..\..\evil name.PNG", "evil name.PNG")]
    [InlineData("../../etc/passwd", "passwd")]
    [InlineData(@"C:\Users\someone\Pictures\logo.png", "logo.png")]
    [InlineData("  padded.pdf  ", "padded.pdf")]
    [InlineData("tab\tand\nnewline\u0000.txt", "tabandnewline.txt")]
    [InlineData("قائمة الأسعار.xlsx", "قائمة الأسعار.xlsx")]
    public void A_name_keeps_what_a_person_would_recognise_and_loses_any_path_and_control_characters(
        string typed, string expected)
    {
        Assert.Equal(expected, FileNames.Clean(typed));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("folder/")]
    [InlineData("\u0000\u0001")]
    public void A_name_with_nothing_left_is_called_file(string? typed)
    {
        Assert.Equal("file", FileNames.Clean(typed));
    }

    [Fact]
    public void A_long_name_is_cut_to_the_limit_and_keeps_its_extension()
    {
        var cleaned = FileNames.Clean(new string('a', 400) + ".pdf");

        Assert.Equal(FileNames.MaxLength, cleaned.Length);
        Assert.EndsWith(".pdf", cleaned);
    }

    [Fact]
    public void Cutting_a_long_name_never_splits_a_character_in_two()
    {
        // Each emoji is a surrogate pair; the cut falls between its halves unless it is moved.
        var cleaned = FileNames.Clean(string.Concat(Enumerable.Repeat("\U0001F484", 200)) + ".png");

        Assert.True(cleaned.Length <= FileNames.MaxLength);
        Assert.EndsWith(".png", cleaned);
        Assert.DoesNotContain('\uFFFD', cleaned);
        for (var i = 0; i < cleaned.Length; i++)
        {
            Assert.Equal(char.IsHighSurrogate(cleaned[i]), i + 1 < cleaned.Length && char.IsLowSurrogate(cleaned[i + 1]));
        }
    }
}
