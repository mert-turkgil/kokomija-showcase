using Kokomija.Services;
using Xunit;

namespace Kokomija.Tests;

public class WithdrawalNoteTests
{
    private static readonly WithdrawalForm Form = new("Anna Nowak", "ORD-1", "anna@example.test", null);

    [Fact]
    public void Staff_read_everything_the_buyer_sent()
    {
        var note = WithdrawalNote.For(Form with { Items = "2 szt. czarne" }, true, new ReturnChance(true, 5));
        Assert.Contains("Anna Nowak", note);
        Assert.Contains("ORD-1", note);
        Assert.Contains("anna@example.test", note);
        Assert.Contains("2 szt. czarne", note);
    }

    [Fact]
    public void Nothing_named_means_the_whole_order() =>
        Assert.Contains("całe zamówienie", WithdrawalNote.For(Form, true, new ReturnChance(true, 5)));

    [Fact]
    public void An_order_that_can_not_be_found_still_reaches_staff_marked_to_check() =>
        Assert.Contains("Nie znaleźliśmy zamówienia", WithdrawalNote.For(Form, false, null));

    [Fact]
    public void Staff_see_the_days_left() =>
        Assert.Contains("dni do końca: 5", WithdrawalNote.For(Form, true, new ReturnChance(true, 5)));

    [Fact]
    public void A_parcel_not_marked_delivered_keeps_the_right_open() =>
        Assert.Contains("termin trwa", WithdrawalNote.For(Form, true, new ReturnChance(true, null)));

    [Fact]
    public void A_late_one_is_flagged_but_still_recorded() =>
        Assert.Contains("minął", WithdrawalNote.For(Form, true, new ReturnChance(false, null)));
}
