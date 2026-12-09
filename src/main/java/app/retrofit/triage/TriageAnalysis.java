package app.retrofit.triage;

import java.math.BigDecimal;
import java.time.LocalDate;
import java.util.ArrayList;
import java.util.EnumSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.UUID;
import java.util.function.Supplier;
import java.util.regex.Pattern;
import java.util.stream.Stream;

import org.jspecify.annotations.Nullable;
import org.springframework.ai.chat.messages.AssistantMessage;
import org.springframework.ai.chat.messages.Message;
import org.springframework.ai.chat.messages.SystemMessage;
import org.springframework.ai.chat.messages.UserMessage;
import org.springframework.ai.chat.model.ChatModel;
import org.springframework.ai.chat.prompt.Prompt;
import org.springframework.ai.openai.OpenAiChatOptions;
import org.springframework.stereotype.Service;

import com.openai.errors.OpenAIIoException;
import com.openai.errors.OpenAIRetryableException;
import com.openai.errors.OpenAIServiceException;

import app.retrofit.knowledge.Audience;
import app.retrofit.knowledge.KnowledgeArticles;
import app.retrofit.knowledge.KnowledgeChunk;
import app.retrofit.knowledge.KnowledgeMatch;
import app.retrofit.knowledge.KnowledgeSearch;
import app.retrofit.knowledge.KnowledgeUnavailable;
import app.retrofit.knowledge.SourceKind;
import app.retrofit.organization.Caller;
import app.retrofit.organization.OrganizationAccess;
import app.retrofit.organization.Team;
import app.retrofit.personaldata.PersonalDataMasker;
import app.retrofit.personaldata.PersonalDataMasker.MaskingUnavailable;
import app.retrofit.ticket.TicketDetails;
import app.retrofit.ticket.TicketPriority;
import app.retrofit.ticket.TicketQueries;
import app.retrofit.triage.TriageConfiguration.TriageProperties;
import app.retrofit.triage.TriageStates.Analyzed;
import app.retrofit.triage.TriageStates.NewProposal;
import io.micrometer.common.KeyValue;
import io.micrometer.observation.Observation;
import io.micrometer.observation.ObservationRegistry;

/// The analysis of one ticket, a fixed workflow (triage ADR 0001): mask the ticket, search the knowledge base once for
/// the ticket's organization, read that organization's SLA addenda and the teams, ask the model once, validate its
/// answer with at most one repair call (triage ADR 0004), and name the review reasons the answer and the search show
/// (triage ADR 0005). The model chooses no step and calls no tool. It writes nothing: the caller stores the
/// [Outcome], and names the review reason that depends on the ticket's assignee then.
@Service
class TriageAnalysis {

	/// What the model reads in place of close matches when the search found none.
	static final String NO_CLOSE_MATCH = "No close match was found in the knowledge base.";

	/// The most characters of the masked ticket the search is asked with. An embedding model takes a few thousand
	/// tokens, and a ticket's subject is in its title and the start of its description.
	private static final int QUERY_MAX = 2_000;

	/// A `<` that does not open a mask such as `<PERSON>`, the only tag a customer's text may hold.
	private static final Pattern FOREIGN_TAG = Pattern.compile("<(?![A-Z_]+>)");

	/// Bad request, content too large and unprocessable content: what LiteLLM answers for a request it refuses for
	/// what it holds, such as its guardrail's 400 for a card number.
	private static final Set<Integer> REFUSED_REQUEST = Set.of(400, 413, 422);

	private final TicketQueries tickets;

	private final OrganizationAccess organizations;

	private final PersonalDataMasker masker;

	private final KnowledgeSearch knowledge;

	private final KnowledgeArticles articles;

	private final ChatModel model;

	private final ResponseCosts costs;

	private final TriagePrompt prompt;

	private final String modelAlias;

	private final ObservationRegistry observations;

	TriageAnalysis(TicketQueries tickets, OrganizationAccess organizations, PersonalDataMasker masker,
			KnowledgeSearch knowledge, KnowledgeArticles articles, ChatModel model, ResponseCosts costs,
			TriagePrompt prompt, TriageProperties properties, ObservationRegistry observations) {
		this.tickets = tickets;
		this.organizations = organizations;
		this.masker = masker;
		this.knowledge = knowledge;
		this.articles = articles;
		this.model = model;
		this.costs = costs;
		this.prompt = prompt;
		this.modelAlias = properties.model();
		this.observations = observations;
	}

	sealed interface Outcome {
	}

	record Proposed(NewProposal proposal) implements Outcome {
	}

	/// A transient failure: Presidio or LiteLLM cannot be reached or cannot serve any request now, a timeout, a rate
	/// limit. The analysis is tried again later and no attempt is used (triage ADR 0003).
	record Delayed(String reason) implements Outcome {
	}

	/// The analysis ended without a proposal for a reason that waiting does not cure, such as an answer still invalid
	/// after its repair. It uses an attempt.
	record Refused(String reason) implements Outcome {
	}

	/// Analyses the ticket `reference`, read as the triage `account`. The reasons name a service and what it
	/// answered, never a text of the ticket.
	Outcome analyze(Caller account, String reference) {
		var ticket = tickets.find(account, reference)
				.orElseThrow(() -> new IllegalStateException("The triage account cannot read ticket " + reference));
		var summary = ticket.summary();
		Masked masked;
		try {
			masked = observe(TriageTracing.MASKING, "triage masking", () -> new Masked(masker.mask(summary.title()),
					masker.mask(ticket.description())));
		}
		catch (MaskingUnavailable ex) {
			return new Delayed(ex.getMessage());
		}
		var audience = new Audience.SupportFor(summary.organization().id());
		List<KnowledgeChunk> closeMatches;
		try {
			closeMatches = closeMatches(masked, audience);
		}
		catch (KnowledgeUnavailable ex) {
			return new Delayed(ex.getMessage());
		}
		var addenda = articles.inCollection(TriageConfiguration.SLA_ADDENDA, audience);
		var sources = new LinkedHashMap<String, TriageProposal.Source>();
		prompt.rules().forEach(rule -> sources.put(rule.id(), rule));
		addenda.forEach(addendum -> sources.put(addendum.id(),
				new TriageProposal.Source(SourceKind.ARTICLE, addendum.id(), addendum.title())));
		// A close match that is a section of a rule or of an addendum adds nothing to what the model is given in full,
		// so a ticket near nothing else has no close match.
		var beyondTheGiven = closeMatches.stream().filter(chunk -> !sources.containsKey(chunk.sourceId())).toList();
		beyondTheGiven.forEach(chunk -> sources.putIfAbsent(chunk.sourceId(),
				new TriageProposal.Source(chunk.sourceKind(), chunk.sourceId(), chunk.title())));
		List<MaskedSource> given;
		try {
			given = addenda.isEmpty() && beyondTheGiven.isEmpty() ? List.of()
					: observe(TriageTracing.MASKING, "triage masking",
							() -> Stream.concat(addenda.stream().map(this::maskedSource),
									beyondTheGiven.stream().map(this::maskedSource)).toList());
		}
		catch (MaskingUnavailable ex) {
			return new Delayed(ex.getMessage());
		}
		var noCloseMatch = beyondTheGiven.isEmpty();
		var teams = organizations.teamsVisibleTo(account);
		var messages = new ArrayList<Message>(List.of(new SystemMessage(prompt.system()),
				new UserMessage(request(teams, given, noCloseMatch, ticket, masked))));
		var schema = TriagePrompt.schema(teams.stream().map(Team::name).toList());
		var usage = new Usage();
		try {
			var answer = ask(messages, schema, reference, usage);
			var result = validated(answer, teams, sources);
			if (result instanceof ProposalAnswer.Invalid(var errors)) {
				messages.add(new AssistantMessage(answer));
				messages.add(new UserMessage(repair(errors)));
				result = validated(ask(messages, schema, reference, usage), teams, sources);
			}
			return switch (result) {
				case ProposalAnswer.Valid(var valid) ->
					new Proposed(proposal(valid, sources, noCloseMatch, ticket, usage));
				case ProposalAnswer.Invalid(var errors) ->
					new Refused("The answer was still invalid after its repair. " + String.join(" ", errors));
			};
		}
		catch (RuntimeException ex) {
			return isTransient(ex) ? new Delayed(failureLine(ex)) : new Refused(failureLine(ex));
		}
	}

	private record Masked(String title, String description) {
	}

	/// A source as the model reads it, an SLA addendum in full or a close match, with its title and its text masked
	/// like the ticket under analysis: a resolved ticket's text is a customer's too, and an addendum names the
	/// organization's escalation contact.
	///
	/// @param section the headings a close match stands under in its article, `null` when it stands under none, as a
	///                resolved ticket does, and for an addendum, which is given whole
	private record MaskedSource(String id, SourceKind kind, String title, @Nullable String section, LocalDate updatedOn,
			String markdown) {
	}

	private MaskedSource maskedSource(KnowledgeArticles.Article addendum) {
		return new MaskedSource(addendum.id(), SourceKind.ARTICLE, masker.mask(addendum.title()), null,
				addendum.updatedOn(), masker.mask(addendum.markdown()));
	}

	private MaskedSource maskedSource(KnowledgeChunk chunk) {
		return new MaskedSource(chunk.sourceId(), chunk.sourceKind(), masker.mask(chunk.title()), chunk.headingPath(),
				chunk.updatedOn(), masker.mask(chunk.markdown()));
	}

	/// The tokens and the cost of the analysis's model calls so far.
	private static final class Usage {

		private int inputTokens;

		private int outputTokens;

		private @Nullable BigDecimal costUsd;

		/// The provider model that answered the last call, `null` when it named none.
		private @Nullable String providerModel;

	}

	/// The close matches of one search for the ticket's organization (knowledge ADR 0011): public and internal chunks
	/// and that organization's, never another's.
	private List<KnowledgeChunk> closeMatches(Masked masked, Audience audience) {
		var text = masked.title() + "\n\n" + masked.description();
		var query = text.length() <= QUERY_MAX ? text : text.substring(0, queryEnd(text));
		var context = new TriageTracing.Retrieval(query);
		return Observation.createNotStarted(TriageTracing.RETRIEVAL, () -> context, observations)
				.contextualName("triage retrieval")
				.observe(() -> {
					var found = knowledge.search(query, audience);
					context.found(found);
					return found.stream().filter(chunk -> chunk.match() == KnowledgeMatch.CLOSE).toList();
				});
	}

	/// Where the query ends: at its limit, or one earlier rather than between the two halves of a surrogate pair, a
	/// lone half of which is no text an embedding model can read.
	private static int queryEnd(String text) {
		return Character.isHighSurrogate(text.charAt(QUERY_MAX - 1)) ? QUERY_MAX - 1 : QUERY_MAX;
	}

	/// The request the model reads after the system prompt: the teams, the sources and the masked ticket. The sources
	/// are the SLA addenda of the ticket's organization, then its close matches or the sentence that there is none. A
	/// ticket's and a source's text cannot close its block or open another: its `<` reaches the model as `&lt;`, and
	/// its `"` inside an attribute as `&quot;`.
	private static String request(List<Team> teams, List<MaskedSource> given, boolean noCloseMatch, TicketDetails ticket,
			Masked masked) {
		var text = new StringBuilder("<teams>\n");
		teams.forEach(team -> text.append("- ").append(team.name()).append(": ").append(team.description())
				.append('\n'));
		text.append("</teams>\n\n<sources>\n");
		for (var source : given) {
			text.append("<source id=\"").append(source.id()).append("\" kind=\"")
					.append(source.kind() == SourceKind.ARTICLE ? "article" : "resolved ticket")
					.append("\" title=\"").append(attribute(source.title())).append('"');
			if (source.section() != null) {
				text.append(" section=\"").append(attribute(source.section())).append('"');
			}
			text.append(" updated=\"").append(source.updatedOn()).append("\">\n").append(text(source.markdown()))
					.append("\n</source>\n");
		}
		if (noCloseMatch) {
			text.append(NO_CLOSE_MATCH).append('\n');
		}
		var category = ticket.summary().category();
		return text.append("</sources>\n\n<ticket>\nOrganization: ").append(ticket.summary().organization().name())
				.append("\nCategory picked by the customer: ").append(category == null ? "none" : category.name())
				.append("\nTitle: ").append(text(masked.title()))
				.append("\nDescription:\n").append(text(masked.description()))
				.append("\n</ticket>")
				.toString();
	}

	private static String text(String masked) {
		return FOREIGN_TAG.matcher(masked).replaceAll("&lt;");
	}

	private static String attribute(String masked) {
		return text(masked).replace("\"", "&quot;");
	}

	/// What the model reads after an invalid answer, once.
	private static String repair(List<String> errors) {
		return "Your answer was refused:\n- " + String.join("\n- ", errors)
				+ "\nAnswer again with the whole corrected JSON object and nothing else.";
	}

	/// One model call on triage's alias, without streaming. The metadata finds the call in LiteLLM's own traces.
	private String ask(List<Message> messages, String schema, String reference, Usage usage) {
		var call = UUID.randomUUID().toString();
		var options = OpenAiChatOptions.builder()
				.model(modelAlias)
				.outputSchema(schema)
				.metadata(Map.of("prompt_name", TriagePrompt.NAME, "prompt_version", prompt.version(), "ticket",
						reference))
				.customHeaders(Map.of(ResponseCosts.CALL_HEADER, call))
				.build();
		try {
			var response = model.call(new Prompt(List.copyOf(messages), options));
			var tokens = response.getMetadata().getUsage();
			usage.inputTokens += tokens.getPromptTokens();
			usage.outputTokens += tokens.getCompletionTokens();
			var text = response.getResult().getOutput().getText();
			return text == null ? "" : text;
		}
		finally {
			usage.providerModel = costs.takeProviderModel(call);
			var cost = costs.take(call);
			if (cost != null) {
				usage.costUsd = usage.costUsd == null ? cost : usage.costUsd.add(cost);
			}
		}
	}

	private ProposalAnswer.Result validated(String answer, List<Team> teams, Map<String, TriageProposal.Source> sources) {
		var observation = Observation.createNotStarted(TriageTracing.VALIDATION, observations)
				.contextualName("triage validation");
		return observation.observe(() -> {
			var result = ProposalAnswer.parse(answer, teams, sources.keySet());
			observation.highCardinalityKeyValue(KeyValue.of("retrofit.triage.answer.valid",
					Boolean.toString(result instanceof ProposalAnswer.Valid)));
			return result;
		});
	}

	private NewProposal proposal(ProposalAnswer answer, Map<String, TriageProposal.Source> sources, boolean noCloseMatch,
			TicketDetails ticket, Usage usage) {
		var reasons = EnumSet.noneOf(ReviewReason.class);
		reasons.addAll(answer.doubts());
		if (answer.priority() == TicketPriority.CRITICAL) {
			reasons.add(ReviewReason.CRITICAL_PRIORITY);
		}
		if (noCloseMatch) {
			reasons.add(ReviewReason.NO_CLOSE_MATCH);
		}
		var summary = ticket.summary();
		return new NewProposal(answer.category(), answer.priority(), answer.team().id(), answer.rationale(),
				answer.sourceIds().stream().map(sources::get).toList(), List.copyOf(reasons),
				new Analyzed(summary.title(), ticket.description(), summary.category(), summary.priority(),
						summary.team() == null ? null : summary.team().id()),
				prompt.version(), modelAlias, usage.providerModel, usage.inputTokens, usage.outputTokens,
				usage.costUsd);
	}

	private <T> T observe(String name, String contextualName, Supplier<T> step) {
		return Observation.createNotStarted(name, observations).contextualName(contextualName).observe(step);
	}

	/// LiteLLM cannot be reached, or answered something that is not about this request: its provider is down or
	/// limits the rate, its key is refused. Every ticket would meet the same, and waiting cures it. A request LiteLLM
	/// refuses for what it holds would be refused again a minute later.
	private static boolean isTransient(RuntimeException ex) {
		return switch (ex) {
			case OpenAIServiceException service -> !REFUSED_REQUEST.contains(service.statusCode());
			case OpenAIIoException _, OpenAIRetryableException _ -> true;
			default -> false;
		};
	}

	/// The failure without its message, which can echo the request.
	private static String failureLine(RuntimeException ex) {
		var kind = ex.getClass().getName();
		return ex instanceof OpenAIServiceException service
				? "LiteLLM answered " + service.statusCode() + " (" + kind + ")"
				: "The model call failed (" + kind + ")";
	}

}
