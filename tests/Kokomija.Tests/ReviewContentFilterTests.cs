using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class ReviewContentFilterTests
{
    [Theory]
    // Negative opinions are the whole point of reviews: never touched
    [InlineData("Tragiczna jakość, nie polecam. Szew puścił po tygodniu.")]
    [InlineData("Beznadziejne, strata pieniędzy, najgorszy zakup w tym roku.")]
    [InlineData("Terrible quality, a complete waste of money.")]
    // Innocent words that contain or resemble vulgar ones
    [InlineData("Piękna sukienka, a sukces mojej ciotki to kupno trzech.")]
    [InlineData("Bardzo dobra szmatka i ładny duplikat wzoru.")]
    [InlineData("Dobry produkt, szybka dostawa. Rozmiar XL 40 pasuje.")]
    [InlineData("Świetny materiał, polecam każdemu!")]
    [InlineData("Great shirt, and the account page works.")]
    [InlineData("Kupiłam 3 pary, a mąż 5.")]
    [InlineData("Zupa z grzybów shiitake? Nie, koszulka.")]
    public void Honest_reviews_pass(string text) => Assert.Null(ReviewContentFilter.Check(text));

    [Theory]
    [InlineData("to jest kurwa zart")]
    [InlineData("Ale CHUJOWA jakość")]
    [InlineData("zajebisty towar")]
    [InlineData("wypierdalam to do kosza")]
    [InlineData("jakiś skurwiel to szył")]
    [InlineData("this is fucking bad")]
    [InlineData("complete shit")]
    public void Vulgar_words_are_stopped_in_any_form(string text) =>
        Assert.Equal(ReviewProblem.Profanity, ReviewContentFilter.Check(text));

    [Theory]
    [InlineData("k u r w a")]
    [InlineData("k.u.r.w.a")]
    [InlineData("k-u-r-w-a")]
    [InlineData("kuuuurwa")]
    [InlineData("kurrrwa")]
    [InlineData("k*rwa")]
    [InlineData("ch#j")]
    [InlineData("kurw@")]
    [InlineData("j3bany")]
    [InlineData("KuRwA")]
    [InlineData("pierd0lony")]
    [InlineData("kurwą")]
    [InlineData("f*ck you, this shirt is awful, so f u c k this")]
    public void Disguises_do_not_work(string text) =>
        Assert.Equal(ReviewProblem.Profanity, ReviewContentFilter.Check(text));

    [Theory]
    [InlineData("kup taniej na https://inny-sklep.example")]
    [InlineData("zajrzyj na www.tanio.example")]
    [InlineData("lepsze na tanieubrania.pl")]
    public void Links_are_stopped(string text) => Assert.Equal(ReviewProblem.Link, ReviewContentFilter.Check(text));

    [Theory]
    [InlineData("pisz na jan@example.com")]
    [InlineData("zadzwoń 600 700 800")]
    [InlineData("tel +48 600-700-800")]
    public void Contact_details_are_stopped(string text) =>
        Assert.Equal(ReviewProblem.ContactDetails, ReviewContentFilter.Check(text));

    [Fact]
    public void Staff_can_add_words()
    {
        Assert.Null(ReviewContentFilter.Check("to jest brzydkiewyrazy"));
        Assert.Equal(ReviewProblem.Profanity, ReviewContentFilter.Check("to jest brzydkiewyrazy", new[] { "brzydkiewyrazy" }));
    }

    [Fact]
    public void A_very_short_extra_word_can_not_block_everything() =>
        Assert.Null(ReviewContentFilter.Check("dobry produkt", new[] { "o", "do" }));

    [Fact]
    public void Being_negative_is_not_a_reason_to_reject() =>
        Assert.DoesNotContain(ReviewRules.RejectReasons, reason => reason.Contains("negative"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_text_has_no_problem(string? text) => Assert.Null(ReviewContentFilter.Check(text));
}
