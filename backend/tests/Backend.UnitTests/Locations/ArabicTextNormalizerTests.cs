using Backend.Application.Locations;

namespace Backend.UnitTests.Locations;

public class ArabicTextNormalizerTests
{
    [Theory]
    [InlineData("الإسكندرية", "الاسكندريه")]
    [InlineData("أسوان", "اسوان")]
    [InlineData("آسيا", "اسيا")]
    [InlineData("الجيزة", "الجيزه")]
    [InlineData("مستشفى", "مستشفي")]
    [InlineData("الإِسْكَنْدَرِيَّة", "الاسكندريه")]
    public void Normalize_ShouldNormalizeAlefTehMarbutaAlefMaksuraAndDiacritics(string input, string expected)
    {
        Assert.Equal(expected, ArabicTextNormalizer.Normalize(input));
    }
}
