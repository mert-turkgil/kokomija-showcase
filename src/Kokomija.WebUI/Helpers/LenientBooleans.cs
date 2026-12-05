using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Kokomija
{
    /// <summary>
    /// Yes/no fields (the "Zapamiętaj mnie" tick box) read as people, password managers and bots send them: "true"/"false", as the
    /// shop's own forms do, and also "1"/"0", "on"/"off", "yes"/"no". ASP.NET's own reader refuses "1"; a page drawn again after that
    /// refusal then stopped with an error, because the tick box read the "1" back (2026-12-05: a sign-in post with RememberMe=1 was a
    /// 500 in Błędy strony). Anything else is still a mistake in that field, and the page is drawn again with the box as it was.
    /// </summary>
    public sealed class LenientBooleanBinderProvider : IModelBinderProvider
    {
        public IModelBinder? GetBinder(ModelBinderProviderContext context)
        {
            var type = context.Metadata.ModelType;
            if (type != typeof(bool) && type != typeof(bool?)) return null;

            // Forms, addresses and routes only: a JSON body, a header or a service keep their own readers
            var source = context.BindingInfo.BindingSource;
            if (source != null && source != BindingSource.ModelBinding && source != BindingSource.Form
                && source != BindingSource.Query && source != BindingSource.Path)
                return null;

            return new LenientBooleanBinder();
        }
    }

    public sealed class LenientBooleanBinder : IModelBinder
    {
        /// <summary>The value, or null when it isn't a yes or a no.</summary>
        public static bool? Read(string? value) => value?.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "on" or "yes" => true,
            "false" or "0" or "off" or "no" => false,
            _ => null,
        };

        public Task BindModelAsync(ModelBindingContext context)
        {
            var posted = context.ValueProvider.GetValue(context.ModelName);
            if (posted == ValueProviderResult.None) return Task.CompletedTask;

            // A tick box sends "true" and its hidden "false" together: the first one counts, as with ASP.NET's own reader
            var text = posted.FirstValue;
            var value = Read(text);
            if (value is bool read)
            {
                // Kept as read, so a page drawn again ticks the box from it
                context.ModelState.SetModelValue(context.ModelName, read, text);
                context.Result = ModelBindingResult.Success(read);
                return Task.CompletedTask;
            }

            // Never the raw text: drawing the page again would stop on it
            context.ModelState.SetModelValue(context.ModelName, null, text);
            var messages = context.ModelMetadata.ModelBindingMessageProvider;
            if (string.IsNullOrWhiteSpace(text))
            {
                if (context.ModelMetadata.IsReferenceOrNullableType)
                {
                    context.Result = ModelBindingResult.Success(null);
                    return Task.CompletedTask;
                }
                context.ModelState.TryAddModelError(context.ModelName, messages.ValueMustNotBeNullAccessor(text ?? string.Empty));
            }
            else
            {
                context.ModelState.TryAddModelError(context.ModelName, messages.AttemptedValueIsInvalidAccessor(text, context.ModelMetadata.GetDisplayName()));
            }
            context.Result = ModelBindingResult.Failed();
            return Task.CompletedTask;
        }
    }
}
