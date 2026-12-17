namespace Retrofit.Platform;

/// Field-level validation helpers. Collecting `FieldError`s into a list before throwing lets one request report
/// every problem at once. The codes are a contract the frontend translates and must not drift.
internal static class Validations
{
    /// Allowlist check; blank or absent is `field.required`, anything else unknown is `<field>.unknown`. Returns the
    /// value when it is allowed and `null` when an error was added.
    public static string? RequireAllowed(List<FieldError> errors, string field, string? value, IReadOnlyList<string> allowed)
    {
        if (value is null || JavaText.IsBlank(value))
        {
            errors.Add(new FieldError(field, "field.required", "Must not be blank."));
            return null;
        }

        if (!allowed.Contains(value))
        {
            errors.Add(new FieldError(field, field + ".unknown", "Must be one of " + string.Join(", ", allowed) + "."));
            return null;
        }

        return value;
    }

    public static void ThrowIfInvalid(IReadOnlyList<FieldError> errors)
    {
        if (errors.Count > 0)
        {
            throw ProblemException.Validation(errors);
        }
    }
}
