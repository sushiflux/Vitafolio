using System.Globalization;

namespace Cv.Desktop.Tests;

/// <summary>The program's first language follows the system language: German (any region) gives German, everything else English.</summary>
public sealed class TextsLanguageTests
{
    [Theory]
    [InlineData("de", false)]
    [InlineData("DE", false)]
    [InlineData("en", true)]
    [InlineData("fr", true)]
    [InlineData("es", true)]
    [InlineData("pt", true)]
    [InlineData("ja", true)]
    public void Only_german_gives_german(string iso, bool english) => Assert.Equal(english, Texts.IsEnglishFor(iso));

    [Theory]
    [InlineData("de-AT", false)]
    [InlineData("de-CH", false)]
    [InlineData("de-DE", false)]
    [InlineData("fr-FR", true)]
    [InlineData("es-MX", true)]
    [InlineData("pt-BR", true)]
    [InlineData("en-GB", true)]
    public void The_two_letter_code_of_a_regional_culture_decides(string culture, bool english) =>
        Assert.Equal(english, Texts.IsEnglishFor(CultureInfo.GetCultureInfo(culture).TwoLetterISOLanguageName));
}
