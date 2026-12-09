package app.retrofit.knowledge;

import static app.retrofit.knowledge.StubEmbeddingModel.vector;
import static org.assertj.core.api.Assertions.assertThat;
import static org.assertj.core.api.Assertions.assertThatThrownBy;
import static org.assertj.core.api.Assertions.tuple;
import static org.assertj.core.api.Assertions.within;

import java.time.Instant;
import java.time.LocalDate;
import java.util.Arrays;
import java.util.List;
import java.util.UUID;

import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.transaction.annotation.Transactional;

import app.retrofit.RandomPortContext;
import app.retrofit.TestOrganizations;
import app.retrofit.knowledge.KnowledgeChunks.EmbeddedSection;
import app.retrofit.personaldata.StubPersonalDataMasker;
import tools.jackson.databind.json.JsonMapper;

/// The search for an audience (knowledge ADR 0001 and 0002), with stubbed vectors that put the chunks an audience may
/// not read nearest to its query: isolation is a property of the query, so it is a regular test (knowledge ADR 0007).
/// Each test stores its chunks under an embedding model of its own, in a transaction that is rolled back, so no other
/// suite's chunks are ever candidates.
@Transactional
class KnowledgeSearchTests extends RandomPortContext {

	private static final String QUERY = "How do I change the plan?";

	private static final float[] QUERY_VECTOR = vector(1, 0);

	private static final JsonMapper JSON = JsonMapper.builder().build();

	@Autowired
	KnowledgeChunks chunks;

	final StubEmbeddingModel embeddings = new StubEmbeddingModel();

	final StubPersonalDataMasker masker = new StubPersonalDataMasker();

	final String model = "search-test-" + UUID.randomUUID();

	UUID ownOrganization;

	UUID otherOrganization;

	@BeforeEach
	void setUp() {
		var organizations = new TestOrganizations(jdbc);
		ownOrganization = organizations.createOrganization("Own-", 240);
		otherOrganization = organizations.createOrganization("Other-", 240);
		embeddings.answering(QUERY, QUERY_VECTOR);
	}

	@Test
	void aCustomerNeverGetsAnotherOrganizationsOrAnInternalChunkHoweverNearTheyAre() {
		store("other-sla", new Visibility.Organization(otherOrganization), vector(1, 0.01f));
		store("escalation-rules", new Visibility.Internal(), vector(1, 0.02f));
		store("own-sla", new Visibility.Organization(ownOrganization), vector(1, 0.1f));
		store("billing", new Visibility.Public(), vector(1, 0.3f));

		var found = search(new Audience.Customer(ownOrganization));

		assertThat(found).extracting(KnowledgeChunk::sourceId).containsExactly("own-sla", "billing");
	}

	/// A filter after the ranking takes the five nearest chunks, none of which this customer may read, and returns
	/// nothing (knowledge ADR 0002).
	@Test
	void aCustomerGetsTheirOwnChunkWhenNearerChunksTheyMayNotReadWouldFillTheLimit() {
		for (var index = 1; index <= 3; index++) {
			store("other-sla-" + index, new Visibility.Organization(otherOrganization), vector(1, index / 100f));
		}
		store("escalation-rules", new Visibility.Internal(), vector(1, 0.04f));
		store("on-call-rota", new Visibility.Internal(), vector(1, 0.05f));
		store("own-sla", new Visibility.Organization(ownOrganization), vector(1, 0.1f));

		var found = new KnowledgeSearch(chunks, embedding(model), 2, 2, 5).search(QUERY,
				new Audience.Customer(ownOrganization));

		assertThat(found).extracting(KnowledgeChunk::sourceId).containsExactly("own-sla");
	}

	/// No fixture is known to make the index return a chunk out of its place, so this test reads the search's plan
	/// instead of its result. Sequential scans are off, as if the table were large enough for the index: the scan of
	/// the vector index returns the chunks only roughly by distance, and a sort must stand above it.
	@Test
	void theSearchSortsByDistanceAgainAboveTheScanOfTheVectorIndex() {
		jdbc.sql("SET LOCAL enable_seqscan = off").update();

		var explained = jdbc
				.sql("EXPLAIN (FORMAT JSON) " + KnowledgeChunks.nearestSql(new Audience.Customer(ownOrganization)))
				.param("query", Arrays.toString(QUERY_VECTOR))
				.param("embeddingModel", model)
				.param("limit", 5)
				.param("maxDistance", 2)
				.param("organizationId", ownOrganization)
				.query(String.class)
				.single();

		var plan = JSON.readTree(explained).path(0).path("Plan");
		var ranking = plan.path("Plans").path(0);
		assertThat(ranking.path("Subplan Name").asString()).as("in %s", explained).isEqualTo("CTE nearest");
		assertThat(ranking.findValuesAsString("Index Name")).as("in %s", explained)
				.containsExactly("knowledge_chunk_embedding_ix");
		assertThat(plan.path("Node Type").asString()).as("in %s", explained).isEqualTo("Sort");
		var sorted = plan.path("Plans").path(1);
		assertThat(List.of(sorted.path("Node Type").asString(), sorted.path("CTE Name").asString()))
				.as("in %s", explained)
				.containsExactly("CTE Scan", "nearest");
	}

	@Test
	void supportStaffGetEveryVisibility() {
		store("other-sla", new Visibility.Organization(otherOrganization), vector(1, 0.01f));
		store("escalation-rules", new Visibility.Internal(), vector(1, 0.02f));
		store("own-sla", new Visibility.Organization(ownOrganization), vector(1, 0.1f));

		var found = search(new Audience.Support());

		assertThat(found).extracting(KnowledgeChunk::sourceId)
				.containsExactly("other-sla", "escalation-rules", "own-sla");
	}

	@Test
	void supportStaffForOneOrganizationNeverGetAnotherOrganizationsOrASupersededChunkAndDoGetInternalOnes() {
		store("other-sla", new Visibility.Organization(otherOrganization), vector(1, 0.01f));
		store("old-rules", new Visibility.Internal(), vector(1, 0.02f), true);
		store("escalation-rules", new Visibility.Internal(), vector(1, 0.05f));
		store("own-sla", new Visibility.Organization(ownOrganization), vector(1, 0.1f));
		store("billing", new Visibility.Public(), vector(1, 0.3f));

		var found = search(new Audience.SupportFor(ownOrganization));

		assertThat(found).extracting(KnowledgeChunk::sourceId)
				.containsExactly("escalation-rules", "own-sla", "billing");
	}

	@Test
	void aSupersededArticleNeverComesBack() {
		store("api-limits-2025", new Visibility.Public(), vector(1, 0.01f), true);
		store("api-limits", new Visibility.Public(), vector(1, 0.2f));

		assertThat(search(new Audience.Support())).extracting(KnowledgeChunk::sourceId)
				.containsExactly("api-limits");
		assertThat(search(new Audience.Customer(ownOrganization))).extracting(KnowledgeChunk::sourceId)
				.containsExactly("api-limits");
	}

	@Test
	void eachChunkComesWithItsSourceAndItsDistanceToTheQuery() {
		store("billing", new Visibility.Public(), vector(1, 1));

		var chunk = search(new Audience.Support()).getFirst();

		assertThat(chunk.id()).isEqualTo(new KnowledgeChunks.SourceKey(SourceKind.ARTICLE, "billing").chunkId(0));
		assertThat(chunk.sourceKind()).isEqualTo(SourceKind.ARTICLE);
		assertThat(chunk.title()).isEqualTo("Title of billing");
		assertThat(chunk.headings()).containsExactly("Changing the plan");
		assertThat(chunk.collection()).isEqualTo("FAQ");
		assertThat(chunk.updatedOn()).isEqualTo(LocalDate.of(2026, 10, 1));
		assertThat(chunk.visibility()).isEqualTo(new Visibility.Public());
		assertThat(chunk.text()).isEqualTo("Text of billing.");
		// The cosine distance of (1, 1) to (1, 0) is 1 - 1/sqrt(2).
		assertThat(chunk.distance()).isCloseTo(0.2929, within(0.0001));
	}

	@Test
	void onlyChunksWithinTheMaximumDistanceComeBackAndAtMostTheLimit() {
		for (var index = 1; index <= 7; index++) {
			store("near-" + index, new Visibility.Public(), vector(1, index / 100f));
		}
		store("far", new Visibility.Public(), vector(0, 1));

		var found = new KnowledgeSearch(chunks, embedding(model), 0.5, 0.5, 5).search(QUERY, new Audience.Support());

		assertThat(found).extracting(KnowledgeChunk::sourceId)
				.containsExactly("near-1", "near-2", "near-3", "near-4", "near-5");
		assertThat(new KnowledgeSearch(chunks, embedding(model), 0.5, 0.5, 10).search(QUERY, new Audience.Support()))
				.extracting(KnowledgeChunk::sourceId).doesNotContain("far");
	}

	@Test
	void aChunkFartherThanTheCloseDistanceIsALooseMatch() {
		store("near", new Visibility.Public(), vector(1, 0.1f));
		store("far", new Visibility.Public(), vector(1, 1.5f));

		var found = new KnowledgeSearch(chunks, embedding(model), 2, 0.3, 5).search(QUERY, new Audience.Support());

		assertThat(found).extracting(KnowledgeChunk::sourceId, KnowledgeChunk::match)
				.containsExactly(tuple("near", KnowledgeMatch.CLOSE), tuple("far", KnowledgeMatch.LOOSE));
	}

	/// Presidio's English model takes a word it does not know for a name, so a query of nonsense masks to `<PERSON>`,
	/// whose vector lies near every chunk that mentions a masked person.
	@Test
	void aQueryThatMasksToNothingButPersonalDataFindsNothing() {
		store("billing", new Visibility.Public(), vector(1, 0));
		masker.masking("xqzv purple");

		assertThat(new KnowledgeSearch(chunks, embedding(model), 2, 2, 5).search("xqzv purple?",
				new Audience.Support())).isEmpty();
		assertThat(new KnowledgeSearch(chunks, embedding(model), 2, 2, 5).search("Who is xqzv purple?",
				new Audience.Support())).extracting(KnowledgeChunk::sourceId).containsExactly("billing");
	}

	@Test
	void aChunkOfAnotherEmbeddingModelIsNeverCompared() {
		store("billing", new Visibility.Public(), vector(1, 0));

		assertThat(new KnowledgeSearch(chunks, embedding("another-model"), 2, 2, 5).search(QUERY, new Audience.Support()))
				.isEmpty();
	}

	/// A search has no other text to go on with, so a query the model refuses is as unavailable as the model.
	@Test
	void aQueryTheModelRefusesMakesTheSearchUnavailable() {
		embeddings.rejecting(QUERY);

		assertThatThrownBy(() -> search(new Audience.Support())).isInstanceOf(KnowledgeUnavailable.class)
				.hasMessage("LiteLLM answered 400 (com.openai.errors.BadRequestException)");
	}

	/// Every stored chunk is within the maximum distance of 2, the largest a cosine distance can be, and a close match.
	private List<KnowledgeChunk> search(Audience audience) {
		return new KnowledgeSearch(chunks, embedding(model), 2, 2, 5).search(QUERY, audience);
	}

	private MaskedEmbedding embedding(String model) {
		return new MaskedEmbedding(masker, embeddings, model);
	}

	private void store(String id, Visibility visibility, float[] embedding) {
		store(id, visibility, embedding, false);
	}

	private void store(String id, Visibility visibility, float[] embedding, boolean superseded) {
		var section = new Source.Section(List.of("Changing the plan"), "Text of " + id + ".");
		var source = new Source(SourceKind.ARTICLE, id, visibility, "Title of " + id, "FAQ", LocalDate.of(2026, 10, 1),
				List.of(section));
		chunks.replace(source, "hash", superseded, List.of(new EmbeddedSection(section, "Embedded.", embedding)), model,
				Instant.now());
	}

}
