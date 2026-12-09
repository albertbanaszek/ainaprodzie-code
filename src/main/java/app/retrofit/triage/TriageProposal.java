package app.retrofit.triage;

import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import java.math.BigDecimal;
import java.time.Instant;
import java.util.List;
import java.util.UUID;

import org.jspecify.annotations.Nullable;

import app.retrofit.knowledge.SourceKind;
import app.retrofit.ticket.NamedRef;
import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;
import io.swagger.v3.oas.annotations.media.Schema;

/// The category, priority and team one analysis proposed for a ticket, with what a reviewer checks it against and what
/// a later prompt version is compared with (triage ADR 0004 to 0006).
record TriageProposal(@Schema(requiredMode = REQUIRED) UUID id,
		@Schema(requiredMode = REQUIRED) TicketCategory category,
		@Schema(requiredMode = REQUIRED) TicketPriority priority,
		@Schema(requiredMode = REQUIRED) NamedRef team,
		@Schema(requiredMode = REQUIRED, description = "Why these values, in English whatever the ticket's language")
		String rationale,
		@Schema(requiredMode = REQUIRED, description = "The articles and resolved tickets the rationale draws on")
		List<Source> sources,
		@Schema(requiredMode = REQUIRED, description = "Why the proposal waits for a person; empty for a clear-cut "
				+ "proposal") List<ReviewReason> reviewReasons,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "The ticket's category when it was analysed")
		@Nullable TicketCategory analyzedCategory,
		@Schema(requiredMode = REQUIRED, description = "The ticket's priority when it was analysed")
		TicketPriority analyzedPriority,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "The ticket's team when it was analysed")
		@Nullable NamedRef analyzedTeam,
		@Schema(requiredMode = REQUIRED, description = "The first 12 hex digits of the SHA-256 of the prompt",
				example = "3f9c2a71b0de") String promptVersion,
		@Schema(requiredMode = REQUIRED, description = "The LiteLLM alias the analysis called", example = "triage")
		String modelAlias,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "The provider model that answered the "
				+ "analysis's last model call, as LiteLLM named it, which differs from the alias's own when a fallback "
				+ "answered; null for a proposal stored before it was recorded, or when LiteLLM named none",
				example = "gemini/gemini-3.5-flash-lite") @Nullable String providerModel,
		@Schema(requiredMode = REQUIRED, description = "Of every model call of the analysis, the repair included")
		int inputTokens,
		@Schema(requiredMode = REQUIRED, description = "Of every model call of the analysis, the repair included")
		int outputTokens,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "What LiteLLM charged for the analysis's model "
				+ "calls, in US dollars; null when it reported no cost") @Nullable BigDecimal costUsd,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "The analysis's trace, 32 lowercase hex "
				+ "characters; null when the analysis was not traced") @Nullable String traceId,
		@Schema(requiredMode = REQUIRED) Instant createdAt,
		@Schema(requiredMode = REQUIRED, description = "The triage mode that applied to the ticket's organization "
				+ "when the proposal was stored, which a later change of the organization's mode does not change; "
				+ "automatic for a proposal stored before modes existed") TriageMode mode,
		@Schema(requiredMode = REQUIRED, nullable = true, description = "The reviewer's decision; null while nobody "
				+ "has decided, and for a proposal applied automatically, overridden or replaced by a later analysis")
		@Nullable Decision decision) {

	/// What a reviewer decided, stored apart from what was proposed (triage ADR 0005): the values applied to the
	/// ticket, which are the proposed ones when the reviewer approved, or the reason of a dismissal.
	@Schema(name = "TriageDecision")
	record Decision(@Schema(requiredMode = REQUIRED) NamedRef decidedBy,
			@Schema(requiredMode = REQUIRED) Instant decidedAt,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "The category applied; null for a "
					+ "dismissal") @Nullable TicketCategory category,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "The priority applied; null for a "
					+ "dismissal") @Nullable TicketPriority priority,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "The team applied; null for a dismissal")
			@Nullable NamedRef team,
			@Schema(requiredMode = REQUIRED, nullable = true, description = "Why the proposal was dismissed; null "
					+ "when it was applied") @Nullable String dismissalReason) {
	}

	/// An article or a resolved ticket of the knowledge base, as it was titled at the analysis.
	@Schema(name = "TriageProposalSource")
	record Source(@Schema(requiredMode = REQUIRED) SourceKind kind,
			@Schema(requiredMode = REQUIRED, description = "An article's id, or a ticket's reference number",
					example = "prioritization-rules") String id,
			@Schema(requiredMode = REQUIRED) String title) {
	}

}
