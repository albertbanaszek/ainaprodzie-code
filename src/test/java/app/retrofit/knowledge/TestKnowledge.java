package app.retrofit.knowledge;

import java.time.Instant;
import java.time.LocalDate;
import java.util.List;
import java.util.UUID;
import java.util.concurrent.CopyOnWriteArrayList;

import org.jspecify.annotations.Nullable;

import app.retrofit.knowledge.KnowledgeChunks.EmbeddedSection;
import app.retrofit.knowledge.KnowledgeChunks.SourceKey;

/// Chunks stored for real under the configured embedding model, one section each unless a test stores an article in
/// full, for the suites of other packages, the chat's among them; public for them. A test places its query with
/// [#query], then each chunk at a distance from it: `away` is the second component of the chunk's vector `(1, away)`
/// against the query's `(1, 0)`, so `0` is the query's own direction, `1` a cosine distance of about 0.29 and `10`
/// far beyond any threshold.
///
/// The regular tests' [StubEmbeddingModel] embeds the query, and [#clear] removes what a test stored.
public final class TestKnowledge {

	/// The day every stored chunk was last updated.
	public static final LocalDate UPDATED_ON = LocalDate.of(2026, 10, 1);

	private final KnowledgeChunks chunks;

	private final StubEmbeddingModel embeddings;

	private final String embeddingModel;

	private final List<SourceKey> stored = new CopyOnWriteArrayList<>();

	TestKnowledge(KnowledgeChunks chunks, StubEmbeddingModel embeddings, String embeddingModel) {
		this.chunks = chunks;
		this.embeddings = embeddings;
		this.embeddingModel = embeddingModel;
	}

	/// Embeds `query` as `(1, 0)` from now on.
	public void query(String query) {
		embeddings.answering(query, StubEmbeddingModel.vector(1, 0));
	}

	/// Stores an article of the collection `FAQ` with one section, under `heading` when there is one, and returns its
	/// chunk's id.
	public UUID article(String id, Visibility visibility, String title, @Nullable String heading, String text,
			float away) {
		return store(new Source(SourceKind.ARTICLE, id, visibility, title, "FAQ", UPDATED_ON,
				List.of(new Source.Section(heading == null ? List.of() : List.of(heading), text))), away);
	}

	/// Stores an article of `collection` in full, cut at its headings as the import cuts it, with every section `away`
	/// from the query.
	public void articleIn(String collection, String id, Visibility visibility, String title, String markdown,
			float away) {
		store(new Source(SourceKind.ARTICLE, id, visibility, title, collection, UPDATED_ON,
				ArticleSections.split(markdown)), away);
	}

	/// Stores the chunk of a resolved ticket of `organizationId`, and returns its id.
	public UUID ticket(String reference, UUID organizationId, String title, String description, String resolution,
			float away) {
		return store(new Source(SourceKind.TICKET, reference, new Visibility.Organization(organizationId), title, null,
				UPDATED_ON, List.of(new Source.Section(List.of(), description, resolution))), away);
	}

	/// Makes every search fail as it does when LiteLLM cannot be reached. The embedding model fails rather than the
	/// masker, which the chat's traces and pseudonyms share, so the rest of a chat's turn works as before.
	public void unavailable(boolean unavailable) {
		embeddings.failing(unavailable);
	}

	/// Removes the chunks stored so far, and forgets the queries and the failure.
	public void clear() {
		chunks.delete(stored);
		stored.clear();
		embeddings.clear();
		embeddings.failing(false);
	}

	private UUID store(Source source, float away) {
		chunks.replace(source, "hash", false,
				source.sections()
						.stream()
						.map(section -> new EmbeddedSection(section, "Embedded.", StubEmbeddingModel.vector(1, away)))
						.toList(),
				embeddingModel, Instant.now());
		var key = new SourceKey(source.kind(), source.id());
		stored.add(key);
		return key.chunkId(0);
	}

}
