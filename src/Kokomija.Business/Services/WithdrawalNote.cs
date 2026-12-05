using System.Text;

namespace Kokomija.Services
{
    public record WithdrawalForm(string Name, string OrderNumber, string Email, string? Items);

    /// <summary>What staff read in the ticket a public withdrawal opens: what was sent, and what they must check.</summary>
    public static class WithdrawalNote
    {
        public static string For(WithdrawalForm form, bool orderFound, ReturnChance? window)
        {
            var note = new StringBuilder();
            note.AppendLine("Klient odstępuje od umowy przez formularz na stronie.");
            note.AppendLine($"Imię i nazwisko: {form.Name}");
            note.AppendLine($"Numer zamówienia: {form.OrderNumber}");
            note.AppendLine($"E-mail: {form.Email}");
            note.AppendLine($"Co zwraca: {(string.IsNullOrWhiteSpace(form.Items) ? "całe zamówienie" : form.Items)}");
            note.Append(Check(orderFound, window));
            return note.ToString();
        }

        private static string Check(bool orderFound, ReturnChance? window)
        {
            if (!orderFound) return "Nie znaleźliśmy zamówienia z tym numerem i e-mailem. Sprawdź dane i odpisz klientowi.";
            if (window is not { Open: true } open) return "Zamówienie jest w systemie, ale termin 14 dni minął albo ten zakup nie podlega zwrotowi. Sprawdź to, zanim odpiszesz.";
            return open.DaysLeft is int left
                ? $"Zamówienie jest w systemie i termin trwa (dni do końca: {left})."
                : "Zamówienie jest w systemie. Paczka nie jest oznaczona jako doręczona, więc termin trwa.";
        }
    }
}
