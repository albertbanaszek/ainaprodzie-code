package app.retrofit.triage;

import static app.retrofit.chat.ScriptedChatModel.answer;
import static org.assertj.core.api.Assertions.assertThat;

import java.time.Duration;
import java.time.Instant;
import java.util.List;
import java.util.Map;

import org.junit.jupiter.api.Test;
import org.springframework.http.HttpHeaders;
import org.springframework.http.HttpStatus;
import org.springframework.http.ResponseEntity;

import app.retrofit.TestOrganizations;
import tools.jackson.databind.JsonNode;

/// The review queue as support staff read it: the proposals awaiting review, the failed triages, and how many there
/// are of each.
class TriageQueueTests extends TriageServerContext {

	private static final String PROBLEMS = "https://retrofit.app/problems/";

	@Test
	void theQueueListsTheProposalsAwaitingReviewLongestWaitingFirstWithTheirTicketsAndReviewers() {
		var first = raise("Cannot sign in", "Nobody can sign in.", "QUESTION");
		analyse(proposal("BUG", "HIGH", "Sign-in is down.", "[\"prioritization-rules\"]", "[\"AMBIGUOUS_CATEGORY\"]"));
		clock.shift(Duration.ofMinutes(5));
		var second = raise("Typo on the billing page", "The word invoice is misspelled.");
		analyse(proposal("BUG", "LOW", "A typo.", "[]", "[]"));
		var decided = raise("Export fails", "The export ends with an error.");
		analyse(proposal("BUG", "NORMAL", "The export fails.", "[]", "[]"));
		review(supportSession, decided, "dismiss",
				Map.of("proposalId", triage(decided).get("proposal").get("id").asString(), "reason", "A duplicate."));
		review(supportSession, second, "take", Map.of());

		var response = get(supportSession, "/api/triage/review-queue");

		assertThat(response.getStatusCode()).isEqualTo(HttpStatus.OK);
		var queue = response.getBody();
		assertThat(queue.get("total").asLong()).isEqualTo(2);
		var items = queue.get("items");
		assertThat(items.valueStream().map(item -> item.get("ticket").get("reference").asString()))
				.containsExactly(first, second);
		var entry = items.get(0);
		assertThat(entry.get("ticket").get("title").asString()).isEqualTo("Cannot sign in");
		assertThat(entry.get("ticket").get("category").asString()).isEqualTo("QUESTION");
		assertThat(entry.get("ticket").get("priority").asString()).isEqualTo("NORMAL");
		assertThat(entry.get("ticket").get("team").isNull()).isTrue();
		assertThat(entry.get("proposal")).isEqualTo(triage(first).get("proposal"));
		assertThat(entry.get("proposal").get("sources").get(0).get("id").asString()).isEqualTo("prioritization-rules");
		assertThat(entry.get("reviewer").isNull()).isTrue();
		assertThat(items.get(1).get("reviewer").get("id").asString()).isEqualTo(support.id().toString());
		assertThat(items.get(1).get("proposal").get("sources").isEmpty()).isTrue();
	}

	@Test
	void theQueueIsFilteredByTheProposedTeamAndPaged() {
		var billing = new TestOrganizations(jdbc).createTeam("Billing-");
		var billingName = jdbc.sql("SELECT name FROM team WHERE id = :id").param("id", billing).query(String.class)
				.single();
		var mine = raise("Cannot sign in", "Nobody can sign in.");
		analyse(proposal("BUG", "HIGH", "Sign-in is down.", "[]", "[]"));
		clock.shift(Duration.ofMinutes(1));
		var theirs = raise("Charged twice", "We were charged twice in May.");
		analyse(proposal("BUG", "HIGH", "A double charge.", "[]", "[]").replace(TEAM, billingName));
		clock.shift(Duration.ofMinutes(1));
		var alsoMine = raise("Typo on the billing page", "The word invoice is misspelled.");
		analyse(proposal("BUG", "LOW", "A typo.", "[]", "[]"));

		var ofBilling = get(supportSession, "/api/triage/review-queue?teamId=" + billing).getBody();
		var ofMine = get(supportSession, "/api/triage/review-queue?teamId=" + teamId + "&size=1&page=1").getBody();

		assertThat(references(ofBilling)).containsExactly(theirs);
		assertThat(ofBilling.get("total").asLong()).isEqualTo(1);
		assertThat(references(ofMine)).containsExactly(alsoMine);
		assertThat(ofMine.get("total").asLong()).isEqualTo(2);
		assertThat(references(get(supportSession, "/api/triage/review-queue").getBody()))
				.containsExactly(mine, theirs, alsoMine);
	}

	@Test
	void theFailedTriagesAreListedWithTheirReasonLatestFirstAndCountedBesideTheProposalsAwaitingReview() {
		var invalid = answer(proposal("BUG", "HIGH", "Sign-in is down.", "[\"invented-source\"]", "[]"));
		var failed = raise("Cannot sign in", "Nobody can sign in.");
		model.script(invalid, invalid, invalid, invalid, invalid, invalid);
		worker.processDue();
		clock.shift(Duration.ofSeconds(31));
		worker.processDue();
		clock.shift(Duration.ofSeconds(31));
		var before = clock.instant();
		worker.processDue();
		var after = clock.instant();
		clock.shift(Duration.ofMinutes(1));
		raise("Typo on the billing page", "The word invoice is misspelled.");
		analyse(proposal("BUG", "LOW", "A typo.", "[]", "[]"));

		var list = get(supportSession, "/api/triage/failed").getBody();
		var counts = get(supportSession, "/api/triage/counts").getBody();

		assertThat(list.get("total").asLong()).isEqualTo(1);
		var entry = list.get("items").get(0);
		assertThat(entry.get("ticket").get("reference").asString()).isEqualTo(failed);
		assertThat(entry.get("ticket").get("title").asString()).isEqualTo("Cannot sign in");
		assertThat(entry.get("failureReason").asString()).startsWith("The answer was still invalid after its repair.");
		assertThat(Instant.parse(entry.get("failedAt").asString())).isBetween(before, after);
		assertThat(counts.get("awaitingReview").asLong()).isEqualTo(1);
		assertThat(counts.get("failed").asLong()).isEqualTo(1);
	}

	@Test
	void aPageOrSizeOutOfRangeIsRefusedByField() {
		for (var path : List.of("/api/triage/review-queue", "/api/triage/failed")) {
			var response = get(supportSession, path + "?page=-1&size=101");

			assertThat(response.getStatusCode()).as(path).isEqualTo(HttpStatus.UNPROCESSABLE_CONTENT);
			assertThat(response.getBody().get("errors").valueStream().map(error -> error.get("code").asString()))
					.containsExactly("page.invalid", "size.invalid");
		}
	}

	@Test
	void aCustomerGetsNotFoundFromTheQueueTheFailedTriagesAndTheCounts() {
		for (var path : List.of("/api/triage/review-queue", "/api/triage/failed", "/api/triage/counts")) {
			var response = get(customerSession, path);

			assertThat(response.getStatusCode()).as(path).isEqualTo(HttpStatus.NOT_FOUND);
			assertThat(response.getBody().get("type").asString()).isEqualTo(PROBLEMS + "triage/not-found");
		}
	}

	private void analyse(String answer) {
		model.script(answer(answer));
		worker.processDue();
	}

	private ResponseEntity<JsonNode> get(String session, String uri) {
		return http().get().uri(uri).header(HttpHeaders.COOKIE, "SESSION=" + session).retrieve()
				.toEntity(JsonNode.class);
	}

	private static List<String> references(JsonNode page) {
		return page.get("items").valueStream().map(item -> item.get("ticket").get("reference").asString()).toList();
	}

}
