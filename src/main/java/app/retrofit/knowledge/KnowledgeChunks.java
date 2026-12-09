package app.retrofit.knowledge;

import java.nio.charset.StandardCharsets;
import java.sql.ResultSet;
import java.sql.SQLException;
import java.sql.Timestamp;
import java.sql.Types;
import java.time.Instant;
import java.time.LocalDate;
import java.util.Collection;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.Set;
import java.util.UUID;
import java.util.stream.Collectors;

import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Repository;
import org.springframework.transaction.annotation.Transactional;

/// The stored chunks, as the import writes them (knowledge ADR 0003) and the search and the reads of articles read
/// them for an audience (knowledge ADR 0002).
@Repository
class KnowledgeChunks {

	private final JdbcClient jdbc;

	KnowledgeChunks(JdbcClient jdbc) {
		this.jdbc = jdbc;
	}

	/// Each stored source's content hash and visibility.
	Map<SourceKey, StoredSource> storedSources() {
		return jdbc.sql("""
				SELECT DISTINCT source_kind, source_id, content_hash, visibility, organization_id
				FROM knowledge_chunk
				""")
				.query((rs, rowNum) -> Map.entry(
						new SourceKey(SourceKind.valueOf(rs.getString("source_kind")), rs.getString("source_id")),
						new StoredSource(rs.getString("content_hash"), visibility(rs))))
				.list()
				.stream()
				.collect(Collectors.toMap(Map.Entry::getKey, Map.Entry::getValue));
	}

	@Transactional
	void delete(Collection<SourceKey> sources) {
		for (var source : sources) {
			deleteChunks(source);
		}
	}

	/// Deletes the chunks of `deleted` and gives the chunks of each source in `changes` its new visibility and content
	/// hash, in one transaction, so that no search sees some of these changes without the others.
	@Transactional
	void deleteAndChangeVisibility(Collection<SourceKey> deleted, Collection<VisibilityChange> changes, Instant now) {
		delete(deleted);
		for (var change : changes) {
			jdbc.sql("""
					UPDATE knowledge_chunk
					SET visibility = :visibility, organization_id = :organizationId, content_hash = :contentHash,
					    updated_at = :now
					WHERE source_kind = :sourceKind AND source_id = :sourceId
					""")
					.param("visibility", change.visibility().kind().name())
					.param("organizationId", change.visibility().organizationId(), Types.OTHER)
					.param("contentHash", change.contentHash())
					.param("now", Timestamp.from(now))
					.param("sourceKind", change.source().kind().name())
					.param("sourceId", change.source().id())
					.update();
		}
	}

	/// Flags the chunks of the articles with these ids as superseded, and clears the flag on every other article's.
	void markSuperseded(Set<String> articleIds, Instant now) {
		jdbc.sql("""
				UPDATE knowledge_chunk
				SET superseded = NOT superseded, updated_at = :now
				WHERE source_kind = 'ARTICLE' AND superseded <> (source_id = ANY(:articleIds))
				""")
				.param("articleIds", articleIds.toArray(String[]::new))
				.param("now", Timestamp.from(now))
				.update();
	}

	/// Replaces the source's chunks with these, one per section in order.
	@Transactional
	void replace(Source source, String contentHash, boolean superseded, List<EmbeddedSection> sections,
			String embeddingModel, Instant now) {
		var key = new SourceKey(source.kind(), source.id());
		deleteChunks(key);
		for (var ordinal = 0; ordinal < sections.size(); ordinal++) {
			var section = sections.get(ordinal);
			jdbc.sql("""
					INSERT INTO knowledge_chunk (id, source_kind, source_id, ordinal, content_hash, visibility,
					                             organization_id, superseded, title, headings, collection, updated_on,
					                             text, resolution, embedded_text, embedding_model, embedding, created_at,
					                             updated_at)
					VALUES (:id, :sourceKind, :sourceId, :ordinal, :contentHash, :visibility, :organizationId,
					        :superseded, :title, :headings, :collection, :updatedOn, :text, :resolution, :embeddedText,
					        :embeddingModel, CAST(:embedding AS vector), :now, :now)
					""")
					.param("id", key.chunkId(ordinal))
					.param("sourceKind", source.kind().name())
					.param("sourceId", source.id())
					.param("ordinal", ordinal)
					.param("contentHash", contentHash)
					.param("visibility", source.visibility().kind().name())
					.param("organizationId", source.visibility().organizationId(), Types.OTHER)
					.param("superseded", superseded)
					.param("title", source.title())
					.param("headings", section.section().headings().toArray(String[]::new))
					.param("collection", source.collection(), Types.VARCHAR)
					.param("updatedOn", source.updatedOn())
					.param("text", section.section().text())
					.param("resolution", section.section().resolution(), Types.VARCHAR)
					.param("embeddedText", section.embeddedText())
					.param("embeddingModel", embeddingModel)
					.param("embedding", vector(section.embedding()))
					.param("now", Timestamp.from(now))
					.update();
		}
	}

	/// The chunks of `embeddingModel` nearest to `query` that `audience` may read, at most `limit` of them within
	/// `maxDistance`, nearest first, each a close match within `closeDistance`. Superseded articles are never
	/// candidates (knowledge ADR 0006).
	///
	/// The audience is a condition of the same query that ranks, so a chunk the audience may not read never takes a
	/// place among the nearest. With a filter, an HNSW index scan can stop before it found `limit` rows that pass;
	/// pgvector's iterative scan goes on until it has, in an order that is only roughly by distance, so the outer
	/// query sorts again, by `distance + 0`: since PostgreSQL 17 the planner takes the order of a CTE as given and
	/// drops a sort by the same expression. The distance limit applies outside too, as pgvector advises: inside, it
	/// would keep the index from being used.
	@Transactional(readOnly = true)
	List<KnowledgeChunk> nearest(float[] query, Audience audience, String embeddingModel, double maxDistance,
			double closeDistance, int limit) {
		jdbc.sql("SET LOCAL hnsw.iterative_scan = relaxed_order").update();
		var statement = jdbc.sql(nearestSql(audience))
				.param("query", vector(query))
				.param("embeddingModel", embeddingModel)
				.param("limit", limit)
				.param("maxDistance", maxDistance);
		return bindAudience(statement, audience)
				.query((rs, rowNum) -> new KnowledgeChunk(rs.getObject("id", UUID.class),
						SourceKind.valueOf(rs.getString("source_kind")), rs.getString("source_id"),
						rs.getString("title"), headings(rs), rs.getString("collection"),
						rs.getObject("updated_on", LocalDate.class), visibility(rs), rs.getString("text"),
						rs.getString("resolution"), rs.getDouble("distance"),
						rs.getDouble("distance") <= closeDistance ? KnowledgeMatch.CLOSE : KnowledgeMatch.LOOSE))
				.list();
	}

	/// The statement of [#nearest], apart from it so that a test can read its plan.
	static String nearestSql(Audience audience) {
		return """
				WITH nearest AS MATERIALIZED (
				    SELECT id, source_kind, source_id, title, headings, collection, updated_on, visibility,
				           organization_id, text, resolution, embedding <=> CAST(:query AS vector) AS distance
				    FROM knowledge_chunk
				    WHERE embedding_model = :embeddingModel AND NOT superseded AND %s
				    ORDER BY distance
				    LIMIT :limit
				)
				SELECT id, source_kind, source_id, title, headings, collection, updated_on, visibility, organization_id,
				       text, resolution, distance
				FROM nearest
				WHERE distance <= :maxDistance
				ORDER BY distance + 0
				""".formatted(readableBy(audience));
	}

	/// The article with this id, its sections in order, when `audience` may read it; empty both when there is no
	/// such article and when the audience may not read it, which a caller must not tell apart.
	Optional<StoredArticle> article(String id, Audience audience) {
		var statement = jdbc.sql("""
				SELECT source_id, title, headings, collection, updated_on, visibility, organization_id, text
				FROM knowledge_chunk
				WHERE source_kind = 'ARTICLE' AND source_id = :id AND %s
				ORDER BY ordinal
				""".formatted(readableBy(audience)))
				.param("id", id);
		return articles(bindAudience(statement, audience)).stream().findFirst();
	}

	/// The articles of `collection` that `audience` may read, in the order of their ids, each with its sections in
	/// order. Superseded articles are left out, as the search leaves them out (knowledge ADR 0006).
	List<StoredArticle> articles(String collection, Audience audience) {
		var statement = jdbc.sql("""
				SELECT source_id, title, headings, collection, updated_on, visibility, organization_id, text
				FROM knowledge_chunk
				WHERE source_kind = 'ARTICLE' AND collection = :collection AND NOT superseded AND %s
				ORDER BY source_id, ordinal
				""".formatted(readableBy(audience)))
				.param("collection", collection);
		return articles(bindAudience(statement, audience));
	}

	/// The articles of a statement that returns their chunks, each article's together and in order: every chunk is
	/// read as an article of one section, and the chunks of one article are joined.
	private static List<StoredArticle> articles(JdbcClient.StatementSpec chunks) {
		var ofOneSection = chunks
				.query((rs, rowNum) -> new StoredArticle(rs.getString("source_id"), rs.getString("title"),
						rs.getString("collection"), rs.getObject("updated_on", LocalDate.class), visibility(rs),
						List.of(new Source.Section(headings(rs), rs.getString("text")))))
				.list();
		return ofOneSection.stream()
				.collect(Collectors.groupingBy(StoredArticle::id, LinkedHashMap::new, Collectors.toList()))
				.values()
				.stream()
				.map(parts -> {
					var first = parts.getFirst();
					return new StoredArticle(first.id(), first.title(), first.collection(), first.updatedOn(),
							first.visibility(), parts.stream().flatMap(part -> part.sections().stream()).toList());
				})
				.toList();
	}

	/// The one rule of who reads what (knowledge ADR 0002), as a condition on `knowledge_chunk`: support staff read
	/// every chunk, a customer the public ones and those of their organization, and support staff for one organization
	/// those and the internal ones.
	private static String readableBy(Audience audience) {
		return switch (audience) {
			case Audience.Support _ -> "TRUE";
			case Audience.Customer _ ->
				"(visibility = 'PUBLIC' OR (visibility = 'ORGANIZATION' AND organization_id = :organizationId))";
			case Audience.SupportFor _ -> "(visibility IN ('PUBLIC', 'INTERNAL')"
					+ " OR (visibility = 'ORGANIZATION' AND organization_id = :organizationId))";
		};
	}

	/// Binds the parameter that [#readableBy(Audience)]'s condition names.
	private static JdbcClient.StatementSpec bindAudience(JdbcClient.StatementSpec statement, Audience audience) {
		return switch (audience) {
			case Audience.Support _ -> statement;
			case Audience.Customer(var organizationId) -> statement.param("organizationId", organizationId);
			case Audience.SupportFor(var organizationId) -> statement.param("organizationId", organizationId);
		};
	}

	private static Visibility visibility(ResultSet rs) throws SQLException {
		return Visibility.of(KnowledgeVisibility.valueOf(rs.getString("visibility")),
				rs.getObject("organization_id", UUID.class));
	}

	private static List<String> headings(ResultSet rs) throws SQLException {
		return List.of((String[]) rs.getArray("headings").getArray());
	}

	private void deleteChunks(SourceKey source) {
		jdbc.sql("DELETE FROM knowledge_chunk WHERE source_kind = :sourceKind AND source_id = :sourceId")
				.param("sourceKind", source.kind().name())
				.param("sourceId", source.id())
				.update();
	}

	/// pgvector's text form, `[0.1,0.2,...]`, which the insert casts to `vector`.
	private static String vector(float[] embedding) {
		var text = new StringBuilder("[");
		for (var index = 0; index < embedding.length; index++) {
			text.append(index == 0 ? "" : ",").append(embedding[index]);
		}
		return text.append(']').toString();
	}

	/// A source as the stored chunks name it.
	record SourceKey(SourceKind kind, String id) {

		/// The same id for the same chunk on every machine and after every re-import, so an evaluation can name the
		/// chunks it expects.
		UUID chunkId(int ordinal) {
			return UUID.nameUUIDFromBytes((kind + "/" + id + "/" + ordinal).getBytes(StandardCharsets.UTF_8));
		}

	}

	/// What a stored source's chunks carry that tells the import how the source changed.
	record StoredSource(String contentHash, Visibility visibility) {
	}

	/// A source whose text is the stored one, with the visibility and the content hash its chunks get.
	record VisibilityChange(SourceKey source, Visibility visibility, String contentHash) {
	}

	/// An article as its stored chunks give it back, a section per chunk: a section split for its length comes back as
	/// consecutive sections under one heading. Every article chunk has a collection
	/// (`knowledge_chunk_article_collection_check`).
	record StoredArticle(String id, String title, String collection, LocalDate updatedOn, Visibility visibility,
			List<Source.Section> sections) {
	}

	/// A section with the masked text it was embedded as and the vector it got.
	record EmbeddedSection(Source.Section section, String embeddedText, float[] embedding) {
	}

}
