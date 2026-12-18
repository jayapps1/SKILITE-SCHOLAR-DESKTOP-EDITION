using SkiliteScholar.Application.Settings;
using SkiliteScholar.Domain.Settings;

namespace SkiliteScholar.Tests.Settings;

public sealed class PreferencesValidatorTests
{
    [Fact]
    public void Validate_DefaultPreferences_IsValid()
    {
        var result = PreferencesValidator.Validate(UserPreferences.Default);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Validate_NullPreferences_Fails()
    {
        var result = PreferencesValidator.Validate(null);

        Assert.False(result.IsValid);
        Assert.NotEmpty(result.Errors);
    }

    [Theory]
    [InlineData(7.9)]
    [InlineData(28.1)]
    [InlineData(double.NaN)]
    public void Validate_InvalidDocumentFontSize_Fails(double fontSize)
    {
        var prefs = UserPreferences.Default with { DocumentFontSize = fontSize };
        var result = PreferencesValidator.Validate(prefs);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("font size", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(0.9)]
    [InlineData(3.1)]
    [InlineData(double.NaN)]
    public void Validate_InvalidLineSpacing_Fails(double spacing)
    {
        var prefs = UserPreferences.Default with { DocumentLineSpacing = spacing };
        var result = PreferencesValidator.Validate(prefs);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Line spacing", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Segoe\nUI")]
    public void Validate_InvalidFontFamily_Fails(string fontFamily)
    {
        var prefs = UserPreferences.Default with { InterfaceFontFamily = fontFamily };
        var result = PreferencesValidator.Validate(prefs);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("Interface font", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validate_InvalidEnumValues_Fail()
    {
        var prefs = UserPreferences.Default with
        {
            Theme = (ThemePreference)99,
            InterfaceTextSize = (InterfaceTextSize)99
        };

        var result = PreferencesValidator.Validate(prefs);

        Assert.False(result.IsValid);
        Assert.Equal(2, result.Errors.Count);
    }
}
