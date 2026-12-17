namespace Retrofit.Platform;

/// One entry of the `errors[]` array in a 422 validation problem. `Code` is the stable, machine-readable contract
/// clients branch on; `Message` is English developer-facing text that may be reworded and is never pattern-matched.
internal sealed record FieldError(string Field, string Code, string Message);
