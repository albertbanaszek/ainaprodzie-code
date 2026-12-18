## Error Handling

### Refusals Are problem+json With a Stable Slug
A refusal is a `ProblemException` carrying its own problem+json body, type `https://retrofit.app/problems/<slug>`; `ProblemPipeline` turns every exception, and every bodiless 400, 404, 405 or 415 the framework produces, into that shape, so features throw rather than catch. The pipeline is a `try`/`catch` middleware and not `UseExceptionHandler`, which strips the `ETag` from a `412` when the response starts. A middleware that answers itself writes its problem with `ProblemException.WriteAsync`. The slug is the contract the SPA switches on; the title and detail are English text that may be reworded, and a problem body never names an internal cause or echoes a request value.

### Clear User Messages
The SPA names the cause the reader can act on, in the domain's words; it never shows a stack trace, an internal identifier or anything security-sensitive. Every login failure is the same 401, so a response never tells which accounts exist.

### Graceful Degradation
When a part that is not needed for the task fails, the rest keeps working: a failed refetch keeps the loaded view ([spa-architecture.md](../frontend/spa-architecture.md)), and the offline notice says what still works.
