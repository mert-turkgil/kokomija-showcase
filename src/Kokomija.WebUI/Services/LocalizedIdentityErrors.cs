using Microsoft.AspNetCore.Identity;

namespace Kokomija.Services
{
    /// <summary>
    /// What Identity says when it refuses something (sign-up, a new password, linking a Google account), in the shopper's language:
    /// resx <c>Identity_{Code}</c>, Polish and English. A password's length is never written into a message: production's rule
    /// differs from the code's defaults, so the messages point at the live checklist under the password field instead.
    /// </summary>
    public class LocalizedIdentityErrors : IdentityErrorDescriber
    {
        /// <summary>Every code this describer words (the tests check each has its resx key in both languages).</summary>
        public static readonly IReadOnlyList<string> Codes = new[]
        {
            nameof(DefaultError), nameof(ConcurrencyFailure), nameof(PasswordMismatch), nameof(InvalidToken),
            nameof(RecoveryCodeRedemptionFailed), nameof(LoginAlreadyAssociated), nameof(InvalidUserName), nameof(InvalidEmail),
            nameof(DuplicateUserName), nameof(DuplicateEmail), nameof(InvalidRoleName), nameof(DuplicateRoleName),
            nameof(UserAlreadyHasPassword), nameof(UserLockoutNotEnabled), nameof(UserAlreadyInRole), nameof(UserNotInRole),
            nameof(PasswordTooShort), nameof(PasswordRequiresUniqueChars), nameof(PasswordRequiresNonAlphanumeric),
            nameof(PasswordRequiresDigit), nameof(PasswordRequiresLower), nameof(PasswordRequiresUpper),
        };

        private readonly ILocalizationService _l;

        public LocalizedIdentityErrors(ILocalizationService localization) => _l = localization;

        private IdentityError Error(string code) => new() { Code = code, Description = _l.GetString("Identity_" + code) };

        public override IdentityError DefaultError() => Error(nameof(DefaultError));
        public override IdentityError ConcurrencyFailure() => Error(nameof(ConcurrencyFailure));
        public override IdentityError PasswordMismatch() => Error(nameof(PasswordMismatch));
        public override IdentityError InvalidToken() => Error(nameof(InvalidToken));
        public override IdentityError RecoveryCodeRedemptionFailed() => Error(nameof(RecoveryCodeRedemptionFailed));
        public override IdentityError LoginAlreadyAssociated() => Error(nameof(LoginAlreadyAssociated));
        public override IdentityError InvalidUserName(string? userName) => Error(nameof(InvalidUserName));
        public override IdentityError InvalidEmail(string? email) => Error(nameof(InvalidEmail));
        // The user name is the e-mail address here: both say the same
        public override IdentityError DuplicateUserName(string userName) => Error(nameof(DuplicateUserName));
        public override IdentityError DuplicateEmail(string email) => Error(nameof(DuplicateEmail));
        public override IdentityError InvalidRoleName(string? role) => Error(nameof(InvalidRoleName));
        public override IdentityError DuplicateRoleName(string role) => Error(nameof(DuplicateRoleName));
        public override IdentityError UserAlreadyHasPassword() => Error(nameof(UserAlreadyHasPassword));
        public override IdentityError UserLockoutNotEnabled() => Error(nameof(UserLockoutNotEnabled));
        public override IdentityError UserAlreadyInRole(string role) => Error(nameof(UserAlreadyInRole));
        public override IdentityError UserNotInRole(string role) => Error(nameof(UserNotInRole));
        public override IdentityError PasswordTooShort(int length) => Error(nameof(PasswordTooShort));
        public override IdentityError PasswordRequiresUniqueChars(int uniqueChars) => Error(nameof(PasswordRequiresUniqueChars));
        public override IdentityError PasswordRequiresNonAlphanumeric() => Error(nameof(PasswordRequiresNonAlphanumeric));
        public override IdentityError PasswordRequiresDigit() => Error(nameof(PasswordRequiresDigit));
        public override IdentityError PasswordRequiresLower() => Error(nameof(PasswordRequiresLower));
        public override IdentityError PasswordRequiresUpper() => Error(nameof(PasswordRequiresUpper));
    }
}
