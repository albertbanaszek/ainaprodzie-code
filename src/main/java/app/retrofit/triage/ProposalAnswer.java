package app.retrofit.triage;

import java.util.ArrayList;
import java.util.Collection;
import java.util.List;
import java.util.Optional;

import org.jspecify.annotations.Nullable;

import app.retrofit.organization.Team;
import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;
import tools.jackson.core.JacksonException;
import tools.jackson.databind.JsonNode;
import tools.jackson.databind.json.JsonMapper;

/// The model's answer once it passed validation (triage ADR 0004). The answer is untrusted input: the schema lets the
/// provider constrain it, but it cannot know which sources the model was given or which teams exist now, and a
/// provider may not enforce it at all. The doubts are in the order of [ReviewReason], the source ids in the answer's.
record ProposalAnswer(TicketCategory category, TicketPriority priority, Team team, String rationale,
		List<String> sourceIds, List<ReviewReason> doubts) {

	private static final JsonMapper JSON = JsonMapper.builder().build();

	sealed interface Result {
	}

	record Valid(ProposalAnswer answer) implements Result {
	}

	/// What was wrong, one sentence each, as the repair call lists it to the model.
	record Invalid(List<String> errors) implements Result {
	}

	/// Reads `text` as an answer that chooses among `teams` and cites only `givenSourceIds`. Every field is checked,
	/// so one repair call can name everything that was wrong.
	static Result parse(@Nullable String text, List<Team> teams, Collection<String> givenSourceIds) {
		JsonNode answer;
		try {
			answer = JSON.readTree(text == null ? "" : text);
		}
		catch (JacksonException ex) {
			answer = null;
		}
		if (answer == null || !answer.isObject()) {
			return new Invalid(List.of("The answer must be one JSON object of the given schema."));
		}
		var errors = new ArrayList<String>();
		var category = choice(errors, answer, "category", List.of(TicketCategory.values()));
		var priority = choice(errors, answer, "priority", List.of(TicketPriority.values()));
		var teamName = string(answer, "team");
		var team = teams.stream().filter(each -> each.name().equals(teamName)).findFirst();
		if (team.isEmpty()) {
			errors.add("The team must be one of: " + String.join(", ", teams.stream().map(Team::name).toList()) + ".");
		}
		var rationale = Optional.ofNullable(string(answer, "rationale")).map(String::strip).orElse("");
		if (rationale.isEmpty()) {
			errors.add("The rationale must not be blank.");
		}
		else if (rationale.length() > TriagePrompt.RATIONALE_MAX) {
			errors.add("The rationale must be at most " + TriagePrompt.RATIONALE_MAX + " characters; it has "
					+ rationale.length() + ".");
		}
		var sourceIds = strings(answer, "sourceIds");
		if (sourceIds == null || !givenSourceIds.containsAll(sourceIds)) {
			errors.add("The sourceIds must be a list of ids given in the request: "
					+ String.join(", ", givenSourceIds) + ".");
		}
		var doubtNames = strings(answer, "doubts");
		var doubts = ReviewReason.DOUBTS.stream()
				.filter(doubt -> doubtNames != null && doubtNames.contains(doubt.name()))
				.toList();
		if (doubtNames == null || doubts.size() != doubtNames.stream().distinct().count()) {
			errors.add("The doubts must be a list of: " + String.join(", ", TriagePrompt.names(ReviewReason.DOUBTS))
					+ "; an empty list when none applies.");
		}
		if (!errors.isEmpty() || category == null || priority == null || sourceIds == null) {
			return new Invalid(List.copyOf(errors));
		}
		return new Valid(new ProposalAnswer(category, priority, team.orElseThrow(), rationale,
				sourceIds.stream().distinct().toList(), doubts));
	}

	private static <E extends Enum<E>> @Nullable E choice(List<String> errors, JsonNode answer, String field,
			List<E> values) {
		var name = string(answer, field);
		var value = values.stream().filter(each -> each.name().equals(name)).findFirst();
		if (value.isEmpty()) {
			errors.add("The " + field + " must be one of: "
					+ String.join(", ", TriagePrompt.names(values)) + ".");
		}
		return value.orElse(null);
	}

	private static @Nullable String string(JsonNode answer, String field) {
		var value = answer.get(field);
		return value != null && value.isString() ? value.asString() : null;
	}

	/// The field's strings, or `null` when it is no list of strings.
	private static @Nullable List<String> strings(JsonNode answer, String field) {
		var value = answer.get(field);
		if (value == null || !value.isArray() || !value.valueStream().allMatch(JsonNode::isString)) {
			return null;
		}
		return value.valueStream().map(JsonNode::asString).toList();
	}

}
