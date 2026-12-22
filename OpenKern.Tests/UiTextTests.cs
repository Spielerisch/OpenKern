using System.Globalization;
using OpenKern.Client.Configuration;
using Xunit;

namespace OpenKern.Tests;

public sealed class UiTextTests
{
    [Theory]
    [InlineData("en-US", "Record", "record", "text", "Archive", "en")]
    [InlineData("fr-FR", "Record", "record", "text", "Archive", "en")]
    [InlineData("de-CH", "Datensatz", "Datensatz", "Text", "Archiv", "de")]
    public void LabelsRespectTranslationCasingAndEnglishFallback(string culture, string heading, string noun,
        string fieldType, string archive, string language)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal(heading, UiText.Get("Record"));
            Assert.Equal(noun, UiText.Get("record"));
            Assert.Equal(fieldType, UiText.Get("text"));
            Assert.Equal(archive, UiText.Get("Archive section"));
            Assert.Equal(language, UiText.Get("Interface language code"));
            Assert.Equal("Unknown LABEL", UiText.Get("Unknown LABEL"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
