package app.retrofit.knowledge;

import java.time.LocalDate;
import java.util.ArrayList;
import java.util.List;

import org.springframework.stereotype.Service;

import app.retrofit.knowledge.KnowledgeChunks.StoredArticle;

/// The knowledge base's second entry point for reading, beside [KnowledgeSearch] (knowledge ADR 0001): the articles
/// of a collection that an audience may read, each in full. It is for what a reader must be given whatever the query,
/// which a search can miss. One SQL query filters by the audience as the search's does and leaves out superseded
/// articles (knowledge ADR 0002 and 0006). Public because triage reads the SLA addenda of a ticket's organization
/// through it (triage ADR 0001).
@Service
public class KnowledgeArticles {

	private final KnowledgeChunks chunks;

	KnowledgeArticles(KnowledgeChunks chunks) {
		this.chunks = chunks;
	}

	/// An article in full.
	///
	/// @param markdown every section in order as one Markdown text, each under the headings it stands under in the
	///                 article: a top-level heading as `##`, below the title
	public record Article(String id, String title, LocalDate updatedOn, String markdown) {
	}

	/// The articles of `collection` that `audience` may read, in the order of their ids; none when the collection
	/// holds no article for that audience.
	public List<Article> inCollection(String collection, Audience audience) {
		return chunks.articles(collection, audience)
				.stream()
				.map(article -> new Article(article.id(), article.title(), article.updatedOn(), markdown(article)))
				.toList();
	}

	/// A heading is written once, above the first section under it: a section cut for its length comes back as
	/// several under one heading (see [StoredArticle]). The stored chunks do not tell those from two sections in a
	/// row whose headings are the same text under the same parent, which therefore read as one.
	private static String markdown(StoredArticle article) {
		var blocks = new ArrayList<String>();
		List<String> above = List.of();
		for (var section : article.sections()) {
			var headings = section.headings();
			for (var depth = firstNewHeading(above, headings); depth < headings.size(); depth++) {
				blocks.add("#".repeat(depth + 2) + " " + headings.get(depth));
			}
			blocks.add(section.text());
			above = headings;
		}
		return String.join("\n\n", blocks);
	}

	/// The index of the first of `headings` that the section before, under `above`, did not stand under. A section
	/// that returns to a heading above the one before stands under a new heading of the same text.
	private static int firstNewHeading(List<String> above, List<String> headings) {
		if (headings.equals(above)) {
			return headings.size();
		}
		var shared = 0;
		while (shared < Math.min(above.size(), headings.size()) && above.get(shared).equals(headings.get(shared))) {
			shared++;
		}
		return shared == headings.size() ? Math.max(0, shared - 1) : shared;
	}

}
