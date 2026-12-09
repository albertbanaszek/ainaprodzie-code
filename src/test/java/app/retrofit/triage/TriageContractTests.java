package app.retrofit.triage;

import static org.assertj.core.api.Assertions.assertThat;

import java.util.List;

import org.junit.jupiter.api.Test;

import tools.jackson.databind.JsonNode;

/// Triage in the exported contract, which the SPA's types are generated from: the vocabularies it switches on, and
/// which fields may be null.
class TriageContractTests extends TriageServerContext {

	@Test
	void aTicketsTriageNamesItsStatesAndOutcomesAndMayHaveNoStateNoOutcomeNoReasonNoReviewerAndNoProposal() {
		var triage = schemas().get("TicketTriage");

		assertThat(apiDoc().get("paths").get("/api/tickets/{reference}/triage").has("get")).isTrue();
		assertThat(strings(triage.get("required"))).containsExactlyInAnyOrder("state", "outcome", "failureReason",
				"reviewer", "proposal", "shadowProposal", "personsValues");
		assertThat(strings(triage.get("properties").get("outcome").get("enum")))
				.containsExactly("APPLIED_AUTOMATICALLY", "APPROVED", "CORRECTED", "DISMISSED", "OVERRIDDEN", "SHADOW");
		assertThat(strings(triage.get("properties").get("outcome").get("type"))).containsExactly("string", "null");
		assertThat(triage.get("properties").get("reviewer").get("anyOf").valueStream().map(JsonNode::toString))
				.containsExactly("{\"$ref\":\"#/components/schemas/NamedRef\"}", "{\"type\":\"null\"}");
		assertThat(strings(triage.get("properties").get("state").get("enum")))
				.containsExactly("PENDING_ANALYSIS", "ANALYZING", "AWAITING_REVIEW", "COMPLETED", "FAILED");
		assertThat(strings(triage.get("properties").get("state").get("type"))).containsExactly("string", "null");
		assertThat(triage.get("properties").get("proposal").get("anyOf").valueStream().map(JsonNode::toString))
				.containsExactly("{\"$ref\":\"#/components/schemas/TriageProposal\"}", "{\"type\":\"null\"}");
		assertThat(triage.get("properties").get("shadowProposal").get("type").asString()).isEqualTo("boolean");
		assertThat(triage.get("properties").get("personsValues").get("anyOf").valueStream().map(JsonNode::toString))
				.containsExactly("{\"$ref\":\"#/components/schemas/PersonsValues\"}", "{\"type\":\"null\"}");
	}

	@Test
	void aPersonsValuesRequiresEveryFieldAndOnlyItsCategoryMayBeNull() {
		var values = schemas().get("PersonsValues");

		assertThat(strings(values.get("required"))).containsExactlyInAnyOrder("category", "priority", "team");
		assertThat(strings(values.get("properties").get("category").get("type"))).containsExactly("string", "null");
		assertThat(strings(values.get("properties").get("priority").get("enum")))
				.containsExactly("LOW", "NORMAL", "HIGH", "CRITICAL");
		assertThat(values.get("properties").get("team").get("type").asString()).isEqualTo("string");
	}

	@Test
	void aProposalNamesItsReviewReasonsAndRequiresEveryField() {
		var proposal = schemas().get("TriageProposal");

		assertThat(strings(proposal.get("required"))).containsExactlyInAnyOrderElementsOf(
				proposal.get("properties").propertyNames());
		assertThat(strings(proposal.get("properties").get("reviewReasons").get("items").get("enum"))).containsExactly(
				"INCOMPLETE_DESCRIPTION", "AMBIGUOUS_CATEGORY", "SEVERAL_TEAMS_FIT", "SUSPECTED_INJECTION",
				"CRITICAL_PRIORITY", "NO_CLOSE_MATCH", "ASSIGNED_IN_OTHER_TEAM");
		assertThat(strings(proposal.get("properties").get("costUsd").get("type"))).containsExactly("number", "null");
		assertThat(proposal.get("properties").get("analyzedTeam").get("anyOf").valueStream().map(JsonNode::toString))
				.containsExactly("{\"$ref\":\"#/components/schemas/NamedRef\"}", "{\"type\":\"null\"}");
		assertThat(strings(schemas().get("TriageProposalSource").get("properties").get("kind").get("enum")))
				.containsExactly("ARTICLE", "TICKET");
	}

	@Test
	void aProposalMayHaveNoDecisionAndADecisionRequiresEveryFieldWithTheAppliedValuesOrTheReasonNull() {
		var decision = schemas().get("TriageDecision");

		assertThat(schemas().get("TriageProposal").get("properties").get("decision").get("anyOf").valueStream()
				.map(JsonNode::toString))
				.containsExactly("{\"$ref\":\"#/components/schemas/TriageDecision\"}", "{\"type\":\"null\"}");
		assertThat(strings(decision.get("required"))).containsExactlyInAnyOrderElementsOf(
				decision.get("properties").propertyNames());
		assertThat(strings(decision.get("properties").get("priority").get("enum")))
				.containsExactly("LOW", "NORMAL", "HIGH", "CRITICAL");
		assertThat(strings(decision.get("properties").get("priority").get("type"))).containsExactly("string", "null");
		assertThat(strings(decision.get("properties").get("dismissalReason").get("type")))
				.containsExactly("string", "null");
	}

	@Test
	void theReviewHasItsCommandsUnderTheTicketAndTheQueueItsEntriesWithEveryFieldRequired() {
		var paths = apiDoc().get("paths");

		for (var command : List.of("take", "approve", "correct", "dismiss", "retry")) {
			assertThat(paths.get("/api/tickets/{reference}/triage/" + command).has("post")).as(command).isTrue();
		}
		for (var path : List.of("/api/triage/review-queue", "/api/triage/failed", "/api/triage/counts")) {
			assertThat(paths.get(path).has("get")).as(path).isTrue();
		}
		for (var schema : List.of("ReviewQueuePage", "ReviewQueueEntry", "FailedTriagePage", "FailedTriage",
				"TriageCounts")) {
			assertThat(strings(schemas().get(schema).get("required"))).as(schema)
					.containsExactlyInAnyOrderElementsOf(schemas().get(schema).get("properties").propertyNames());
		}
		assertThat(strings(schemas().get("ApproveProposalRequest").get("required"))).containsExactly("proposalId");
		assertThat(strings(schemas().get("CorrectProposalRequest").get("required"))).containsExactly("proposalId");
		assertThat(strings(schemas().get("DismissProposalRequest").get("required")))
				.containsExactlyInAnyOrder("proposalId", "reason");
	}

	@Test
	void theModesAreReadAndSetPerOrganizationAndTheirHistoryIsReadWithEveryFieldRequired() {
		var paths = apiDoc().get("paths");

		assertThat(paths.get("/api/triage/modes").has("get")).isTrue();
		assertThat(paths.get("/api/triage/modes/{organizationId}").has("put")).isTrue();
		assertThat(paths.get("/api/triage/ceiling").has("put")).isTrue();
		assertThat(paths.get("/api/triage/mode-changes").has("get")).isTrue();
		for (var schema : List.of("OrganizationModes", "OrganizationTriageMode", "TriageModeChanges",
				"TriageModeChange", "ChangeModeRequest", "TriageCeiling")) {
			assertThat(strings(schemas().get(schema).get("required"))).as(schema)
					.containsExactlyInAnyOrderElementsOf(schemas().get(schema).get("properties").propertyNames());
		}
		var ladder = List.of("STOPPED", "SHADOW", "REVIEW", "AUTOMATIC");
		assertThat(strings(schemas().get("OrganizationTriageMode").get("properties").get("mode").get("enum")))
				.containsExactlyElementsOf(ladder);
		assertThat(strings(schemas().get("OrganizationTriageMode").get("properties").get("applying").get("enum")))
				.containsExactlyElementsOf(ladder);
		assertThat(strings(schemas().get("OrganizationModes").get("properties").get("ceiling").get("enum")))
				.containsExactlyElementsOf(ladder);
		assertThat(strings(schemas().get("TriageProposal").get("properties").get("mode").get("enum")))
				.containsExactlyElementsOf(ladder);
		for (var field : List.of("before", "after")) {
			assertThat(strings(schemas().get("TriageModeChange").get("properties").get(field).get("enum")))
					.as(field).containsExactlyElementsOf(ladder);
		}
	}

	@Test
	void theNumbersAreReadPerOrganizationAndPromptVersionWithEveryFieldRequiredAndNoShareWhenThereIsNothingToDivideOrToCompare() {
		assertThat(apiDoc().get("paths").get("/api/triage/numbers").has("get")).isTrue();
		for (var schema : List.of("TriageNumbers", "OrganizationTriageNumbers", "PromptVersionNumbers",
				"ReviewNumbers", "AutomaticNumbers", "ShadowNumbers")) {
			assertThat(strings(schemas().get(schema).get("required"))).as(schema)
					.containsExactlyInAnyOrderElementsOf(schemas().get(schema).get("properties").propertyNames());
		}
		assertThat(strings(schemas().get("ReviewNumbers").get("properties").get("correctionShare").get("type")))
				.containsExactly("number", "null");
		assertThat(schemas().get("ReviewNumbers").get("properties").get("approved").get("type").asString())
				.isEqualTo("integer");
		for (var share : List.of("categoryAgreement", "priorityAgreement", "teamAgreement")) {
			assertThat(strings(schemas().get("ShadowNumbers").get("properties").get(share).get("type"))).as(share)
					.containsExactly("number", "null");
		}
	}

	private JsonNode schemas() {
		return apiDoc().get("components").get("schemas");
	}

	private JsonNode apiDoc() {
		return http().get().uri("/v3/api-docs").retrieve().body(JsonNode.class);
	}

	private static List<String> strings(JsonNode array) {
		return array.valueStream().map(JsonNode::asString).toList();
	}

}
