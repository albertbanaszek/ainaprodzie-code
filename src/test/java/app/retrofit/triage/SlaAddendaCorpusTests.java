package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;

import java.io.IOException;
import java.nio.charset.StandardCharsets;

import org.junit.jupiter.api.Test;
import org.springframework.core.io.Resource;
import org.springframework.core.io.support.PathMatchingResourcePatternResolver;

/// Triage finds an organization's SLA addendum by the name of its collection (triage ADR 0001), which the corpus's
/// articles spell in their front matter. Renamed on one side only, every analysis would read no addendum and no other
/// regular test would notice.
class SlaAddendaCorpusTests {

	@Test
	void theCorpusSlaAddendaStandInTheCollectionTriageReads() throws IOException {
		var addenda = new PathMatchingResourcePatternResolver().getResources("classpath:knowledge/sla-*.md");

		assertThat(addenda).extracting(Resource::getFilename)
				.containsExactlyInAnyOrder("sla-acme-corp.md", "sla-globex.md");
		for (var addendum : addenda) {
			assertThat(addendum.getContentAsString(StandardCharsets.UTF_8)).as(addendum.getFilename())
					.contains("\ncollection: " + TriageConfiguration.SLA_ADDENDA + "\n");
		}
	}

}
