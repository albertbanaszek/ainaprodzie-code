package app.retrofit.knowledge;

import java.util.List;
import java.util.regex.Pattern;

/// The knowledge base's entry point for searching (knowledge ADR 0001): the chunks nearest to a query that an
/// audience may read. It never reads the session, so what it returns depends only on the query and the audience.
/// [KnowledgeArticles] is the other read, of a collection's articles in full.
///
/// The query is embedded through [MaskedEmbedding], which masks it first (knowledge ADR 0004), and one SQL query
/// filters by visibility, organization, superseded articles and embedding model before it orders by distance
/// (knowledge ADR 0002 and 0006). It returns at most `limit` chunks within `maxDistance`, nearest first, each a close
/// or a loose match (knowledge ADR 0011), so an empty list means nothing relevant was found. A query that masks to
/// nothing but personal data finds nothing too (knowledge ADR 0010). Public because the chat's tool and triage
/// call it.
public class KnowledgeSearch {

	/// What the masker leaves of a text that held only personal data: placeholders such as `<PERSON>`, with the
	/// spaces and punctuation between them.
	private static final Pattern ONLY_PERSONAL_DATA = Pattern.compile("(?:<[A-Z_]+>|[\\s\\p{P}])*");

	private final KnowledgeChunks chunks;

	private final MaskedEmbedding embedding;

	private final double maxDistance;

	private final double closeDistance;

	private final int limit;

	/// `maxDistance` and `closeDistance` are cosine distances from 0 to 2.
	KnowledgeSearch(KnowledgeChunks chunks, MaskedEmbedding embedding, double maxDistance, double closeDistance,
			int limit) {
		this.chunks = chunks;
		this.embedding = embedding;
		this.maxDistance = maxDistance;
		this.closeDistance = closeDistance;
		this.limit = limit;
	}

	/// The chunks nearest to `query` that `audience` may read, nearest first; [KnowledgeUnavailable] when
	/// Presidio or the embedding model cannot be reached, or when the model refuses the query.
	public List<KnowledgeChunk> search(String query, Audience audience) {
		var embedded = switch (embedding.embed(List.of(query))) {
			case MaskedEmbedding.Embedded result -> result;
			case MaskedEmbedding.Refused refused -> throw refused.unavailable();
		};
		if (ONLY_PERSONAL_DATA.matcher(embedded.maskedTexts().getFirst()).matches()) {
			return List.of();
		}
		return chunks.nearest(embedded.vectors().getFirst(), audience, embedding.model(), maxDistance, closeDistance,
				limit);
	}

}
