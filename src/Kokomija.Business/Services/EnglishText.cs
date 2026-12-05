using Microsoft.Extensions.Logging;

namespace Kokomija.Services
{
    /// <summary>
    /// The rule for every Polish-first admin form: English the staff typed wins; empty English is translated; when the
    /// translator can't help the Polish text stays, so the shop never shows a blank.
    /// </summary>
    public class EnglishText
    {
        private readonly IAutoTranslationService _translation;
        private readonly ILogger _logger;

        public EnglishText(IAutoTranslationService translation, ILogger logger)
        {
            _translation = translation;
            _logger = logger;
        }

        /// <summary>True once any text had to stay in Polish, so the page can say so.</summary>
        public bool Failed { get; private set; }

        public async Task<string?> FromAsync(string? typed, string? polish)
        {
            if (!string.IsNullOrWhiteSpace(typed)) return typed.Trim();
            if (string.IsNullOrWhiteSpace(polish)) return null;

            try
            {
                var result = await _translation.TranslateAsync(polish, "pl", "en");
                if (result.Success && !string.IsNullOrWhiteSpace(result.TranslatedText))
                    return result.TranslatedText.Trim();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A text could not be translated into English");
            }

            Failed = true;
            return polish;
        }
    }
}
