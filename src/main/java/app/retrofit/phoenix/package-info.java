/// Phoenix's REST API, which the features that annotate a trace share. Each of them depends on it, and it depends on
/// none of them, so each can be removed without the others (triage ADR 0002, chat ADR 0001).
@NullMarked
package app.retrofit.phoenix;

import org.jspecify.annotations.NullMarked;
