package app.retrofit.knowledge;

import static org.assertj.core.api.Assertions.assertThat;

import java.time.Instant;
import java.time.LocalDate;
import java.util.List;
import java.util.UUID;

import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.transaction.annotation.Transactional;

import app.retrofit.RandomPortContext;
import app.retrofit.TestOrganizations;
import app.retrofit.knowledge.KnowledgeArticles.Article;
import app.retrofit.knowledge.KnowledgeChunks.EmbeddedSection;

/// The articles of a collection read for an audience (knowledge ADR 0001 and 0002). Each test stores its articles in a
/// collection of its own, in a transaction that is rolled back, so no other suite's articles are ever read.
@Transactional
class KnowledgeArticlesTests extends RandomPortContext {

	private static final LocalDate UPDATED_ON = LocalDate.of(2026, 10, 1);

	@Autowired
	KnowledgeChunks chunks;

	@Autowired
	KnowledgeArticles articles;

	final String collection = "SLA addenda " + UUID.randomUUID();

	UUID ownOrganization;

	UUID otherOrganization;

	@BeforeEach
	void setUp() {
		var organizations = new TestOrganizations(jdbc);
		ownOrganization = organizations.createOrganization("Own-", 240);
		otherOrganization = organizations.createOrganization("Other-", 240);
	}

	@Test
	void supportStaffForOneOrganizationReadTheCollectionsArticlesNeverAnotherOrganizationsOrASupersededOne() {
		store("sla-other", new Visibility.Organization(otherOrganization), collection, false);
		store("sla-own-2025", new Visibility.Organization(ownOrganization), collection, true);
		store("sla-own", new Visibility.Organization(ownOrganization), collection, false);
		store("sla-standard", new Visibility.Internal(), collection, false);
		store("own-faq", new Visibility.Organization(ownOrganization), "Another " + collection, false);

		var read = articles.inCollection(collection, new Audience.SupportFor(ownOrganization));

		assertThat(read).containsExactly(
				new Article("sla-own", "Title of sla-own", UPDATED_ON, "Text of sla-own."),
				new Article("sla-standard", "Title of sla-standard", UPDATED_ON, "Text of sla-standard."));
	}

	@Test
	void aCustomerReadsThePublicArticlesAndTheirOrganizationsButNoInternalOne() {
		store("sla-other", new Visibility.Organization(otherOrganization), collection, false);
		store("sla-own", new Visibility.Organization(ownOrganization), collection, false);
		store("sla-public", new Visibility.Public(), collection, false);
		store("sla-standard", new Visibility.Internal(), collection, false);

		assertThat(articles.inCollection(collection, new Audience.Customer(ownOrganization))).extracting(Article::id)
				.containsExactly("sla-own", "sla-public");
		assertThat(articles.inCollection(collection, new Audience.Support())).extracting(Article::id)
				.containsExactly("sla-other", "sla-own", "sla-public", "sla-standard");
	}

	/// The second and third sections are one section of the file, cut for its length, and "Reviews" follows a
	/// subsection as its parent's sibling.
	@Test
	void anArticleComesBackWholeAsOneMarkdownTextWithEachSectionUnderItsHeadings() {
		store("sla-own", List.of(new Source.Section(List.of(), "This addendum sets the terms."),
				new Source.Section(List.of("Critical incidents"), "An update every 4 hours."),
				new Source.Section(List.of("Critical incidents"), "Sign-in problems are critical."),
				new Source.Section(List.of("Critical incidents", "Escalation contact"), "Greta Lind."),
				new Source.Section(List.of("Reviews"), "A call each quarter.")));

		var read = articles.inCollection(collection, new Audience.SupportFor(ownOrganization));

		assertThat(read).extracting(Article::markdown).containsExactly("""
				This addendum sets the terms.

				## Critical incidents

				An update every 4 hours.

				Sign-in problems are critical.

				### Escalation contact

				Greta Lind.

				## Reviews

				A call each quarter.""");
	}

	@Test
	void aCollectionWithoutAnArticleTheAudienceMayReadIsEmpty() {
		store("sla-other", new Visibility.Organization(otherOrganization), collection, false);

		assertThat(articles.inCollection(collection, new Audience.SupportFor(ownOrganization))).isEmpty();
	}

	private void store(String id, Visibility visibility, String inCollection, boolean superseded) {
		store(id, visibility, inCollection, superseded, List.of(new Source.Section(List.of(), "Text of " + id + ".")));
	}

	private void store(String id, List<Source.Section> sections) {
		store(id, new Visibility.Organization(ownOrganization), collection, false, sections);
	}

	private void store(String id, Visibility visibility, String inCollection, boolean superseded,
			List<Source.Section> sections) {
		var source = new Source(SourceKind.ARTICLE, id, visibility, "Title of " + id, inCollection, UPDATED_ON, sections);
		chunks.replace(source, "hash", superseded,
				sections.stream()
						.map(section -> new EmbeddedSection(section, "Embedded.", StubEmbeddingModel.vector(1, 0)))
						.toList(),
				"articles-test", Instant.now());
	}

}
