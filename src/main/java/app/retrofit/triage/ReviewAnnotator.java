package app.retrofit.triage;

import java.io.IOException;
import java.time.Duration;
import java.util.Locale;
import java.util.function.Function;

import org.jspecify.annotations.Nullable;
import org.slf4j.Logger;
import org.slf4j.LoggerFactory;
import org.springframework.scheduling.annotation.Async;
import org.springframework.stereotype.Component;
import org.springframework.transaction.event.TransactionPhase;
import org.springframework.transaction.event.TransactionalEventListener;

import app.retrofit.personaldata.PersonalDataMasker;
import app.retrofit.personaldata.PersonalDataMasker.MaskingUnavailable;
import app.retrofit.ticket.NamedRef;
import app.retrofit.triage.Phoenix.Answer;
import app.retrofit.triage.Phoenix.TraceAnnotation;
import tools.jackson.databind.json.JsonMapper;
import tools.jackson.databind.node.ObjectNode;

/// Records each review decision in Phoenix, as a `review` annotation on the trace of the analysis that made the
/// proposal (triage ADR 0007), so Phoenix shows how often reviewers accepted a prompt version's proposals and which
/// ones they corrected.
///
/// It runs after the decision is committed and off the thread of the review, and it is best effort: a Phoenix that
/// is down never fails or delays a review. An annotation that was not recorded is logged and not sent again.
@Component
class ReviewAnnotator {

	/// The name of the executor bean the annotations are sent on.
	static final String EXECUTOR = "reviewAnnotations";

	private static final Logger log = LoggerFactory.getLogger(ReviewAnnotator.class);

	/// What a dismissal's reason leaves as when it cannot be masked: the placeholder a text of the chat's traces
	/// leaves as then (chat ADR 0007).
	private static final String WITHHELD = "[withheld: masking unavailable]";

	private final Phoenix phoenix;

	private final PersonalDataMasker masker;

	private final JsonMapper json;

	ReviewAnnotator(Phoenix phoenix, PersonalDataMasker masker, JsonMapper json) {
		this.phoenix = phoenix;
		this.masker = masker;
		this.json = json;
	}

	@Async(EXECUTOR)
	@TransactionalEventListener(phase = TransactionPhase.AFTER_COMMIT)
	void decided(ReviewDecided decided) {
		var proposal = decided.proposal();
		var traceId = proposal.traceId();
		if (traceId == null) {
			log.debug("The review of proposal {} is not recorded in Phoenix: its analysis was not traced",
					proposal.id());
			return;
		}
		var approved = decided.outcome() == TriageOutcome.APPROVED;
		var annotation = new TraceAnnotation(traceId, "review", proposal.id().toString(),
				decided.outcome().name().toLowerCase(Locale.ROOT), approved ? 1 : 0, explanation(decided), metadata(decided));
		try {
			switch (phoenix.annotate(annotation)) {
				case Answer.Recorded _ -> {
				}
				case Answer.UnknownTrace _ -> log.info(
						"The review of proposal {} is not recorded in Phoenix: it does not know the trace {}",
						proposal.id(), traceId);
				case Answer.Refused(var status) -> log.warn(
						"The review of proposal {} is not recorded in Phoenix: it answered {}", proposal.id(), status);
			}
		}
		catch (IOException ex) {
			log.warn("The review of proposal {} is not recorded in Phoenix: {}", proposal.id(), ex.toString());
		}
	}

	/// The reason of a dismissal, which support staff type freely, with its personal data masked; `null` for a
	/// proposal that was applied.
	private @Nullable String explanation(ReviewDecided decided) {
		var reason = decided.decision().dismissalReason();
		if (reason == null) {
			return null;
		}
		try {
			return masker.mask(reason);
		}
		catch (MaskingUnavailable ex) {
			log.warn("The reason proposal {} was dismissed with is withheld from Phoenix: {}",
					decided.proposal().id(), ex.toString());
			return WITHHELD;
		}
	}

	/// What Phoenix shows beside the annotation and cannot filter on. The prompt version and the model alias are
	/// here for reading; the spans of the trace carry them for filtering ([TriageTracing]).
	private ObjectNode metadata(ReviewDecided decided) {
		var proposal = decided.proposal();
		var decision = decided.decision();
		var metadata = json.createObjectNode().put("reviewer_id", decision.decidedBy().id().toString());
		var reviewReasons = metadata.putArray("review_reasons");
		proposal.reviewReasons().forEach(reason -> reviewReasons.add(reason.name()));
		if (decided.outcome() == TriageOutcome.CORRECTED) {
			var changes = metadata.putObject("changes");
			change(changes, "category", proposal.category(), decision.category(), Enum::name);
			change(changes, "priority", proposal.priority(), decision.priority(), Enum::name);
			change(changes, "team", proposal.team(), decision.team(), NamedRef::name);
		}
		metadata.put("seconds_awaiting_review",
				Duration.between(proposal.createdAt(), decision.decidedAt()).toSeconds());
		if (decided.takenAt() != null) {
			metadata.put("seconds_since_taken", Duration.between(decided.takenAt(), decision.decidedAt()).toSeconds());
		}
		return metadata.put("prompt_version", proposal.promptVersion()).put("model_alias", proposal.modelAlias());
	}

	/// Adds `field` to the changes of a correction when the reviewer applied another value than the proposed one.
	private static <T> void change(ObjectNode changes, String field, T proposed, @Nullable T applied,
			Function<T, String> name) {
		if (applied != null && !applied.equals(proposed)) {
			changes.putObject(field).put("proposed", name.apply(proposed)).put("final", name.apply(applied));
		}
	}

}
