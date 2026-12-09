/// The knowledge base: articles and the resolutions of resolved and closed tickets, split into chunks and searched by
/// meaning for an explicit audience (knowledge ADR 0001). It embeds through Spring AI's `EmbeddingModel` on the
/// LiteLLM alias `embedding` (knowledge ADR 0004) and stores the chunks in pgvector (knowledge ADR 0002).
/// The chat and triage call it, it reads tickets, and nothing else depends on it.
@NullMarked
package app.retrofit.knowledge;

import org.jspecify.annotations.NullMarked;
