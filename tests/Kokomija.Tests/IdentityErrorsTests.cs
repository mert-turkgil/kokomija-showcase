using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Kokomija.Services;
using Microsoft.AspNetCore.Identity;
using Xunit;

namespace Kokomija.Tests;

/// <summary>Identity's refusals in the shopper's language (LocalizedIdentityErrors), never with a password length in them.</summary>
public class IdentityErrorsTests
{
    private static readonly LocalizedIdentityErrors Errors = new(DispatchProxy.Create<ILocalizationService, WardrobeTests.FakeWords>());

    [Fact]
    public void Every_refusal_reads_its_own_resx_key()
    {
        var made = new[]
        {
            Errors.DefaultError(), Errors.ConcurrencyFailure(), Errors.PasswordMismatch(), Errors.InvalidToken(),
            Errors.RecoveryCodeRedemptionFailed(), Errors.LoginAlreadyAssociated(), Errors.InvalidUserName("x y"), Errors.InvalidEmail("x"),
            Errors.DuplicateUserName("a@b.pl"), Errors.DuplicateEmail("a@b.pl"), Errors.InvalidRoleName("r"), Errors.DuplicateRoleName("r"),
            Errors.UserAlreadyHasPassword(), Errors.UserLockoutNotEnabled(), Errors.UserAlreadyInRole("r"), Errors.UserNotInRole("r"),
            Errors.PasswordTooShort(12), Errors.PasswordRequiresUniqueChars(4), Errors.PasswordRequiresNonAlphanumeric(),
            Errors.PasswordRequiresDigit(), Errors.PasswordRequiresLower(), Errors.PasswordRequiresUpper(),
        };
        Assert.Equal(LocalizedIdentityErrors.Codes.Count, made.Length);
        foreach (var error in made)
        {
            Assert.Contains(error.Code, LocalizedIdentityErrors.Codes);
            Assert.Equal("Identity_" + error.Code, error.Description);   // the fake words give back the key
        }
    }

    // Identity's own codes: a new one in a later Identity version would fall back to English until worded here
    [Fact]
    public void Every_message_identity_can_give_is_worded()
    {
        var overridable = typeof(IdentityErrorDescriber).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.IsVirtual && m.ReturnType == typeof(IdentityError)).Select(m => m.Name).ToHashSet();
        Assert.Empty(overridable.Except(LocalizedIdentityErrors.Codes));
    }

    [Theory]
    [InlineData("pl-PL")]
    [InlineData("en-US")]
    public void Both_languages_have_every_message_and_no_password_length(string culture)
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !Directory.Exists(Path.Combine(dir, "src", "Kokomija.WebUI", "Resources", "SharedResources")))
            dir = Path.GetDirectoryName(dir);
        var resx = XDocument.Load(Path.Combine(dir!, "src", "Kokomija.WebUI", "Resources", "SharedResources", $"SharedResources.{culture}.resx"));
        var words = resx.Root!.Elements("data").ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");

        foreach (var code in LocalizedIdentityErrors.Codes)
        {
            Assert.True(words.TryGetValue("Identity_" + code, out var text) && text.Length > 0, $"Identity_{code} missing in {culture}");
            if (code.StartsWith("Password")) Assert.False(Regex.IsMatch(text!, @"\d"), $"Identity_{code} names a number: {text}");
        }
    }
}
