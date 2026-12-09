package app.retrofit.triage;

import static app.retrofit.organization.CallerLookup.callerId;
import static io.swagger.v3.oas.annotations.media.Schema.RequiredMode.REQUIRED;

import java.util.ArrayList;
import java.util.Arrays;
import java.util.List;
import java.util.UUID;

import org.jspecify.annotations.Nullable;
import org.springframework.http.MediaType;
import org.springframework.http.ProblemDetail;
import org.springframework.security.core.Authentication;
import org.springframework.web.bind.annotation.GetMapping;
import org.springframework.web.bind.annotation.PathVariable;
import org.springframework.web.bind.annotation.PostMapping;
import org.springframework.web.bind.annotation.PutMapping;
import org.springframework.web.bind.annotation.RequestBody;
import org.springframework.web.bind.annotation.RequestParam;
import org.springframework.web.bind.annotation.RestController;

import app.retrofit.platform.FieldError;
import app.retrofit.platform.Validations;
import io.swagger.v3.oas.annotations.Operation;
import io.swagger.v3.oas.annotations.Parameter;
import io.swagger.v3.oas.annotations.media.Content;
import io.swagger.v3.oas.annotations.media.Schema;
import io.swagger.v3.oas.annotations.responses.ApiResponse;
import io.swagger.v3.oas.annotations.tags.Tag;

/// A ticket's triage over HTTP; [TriageQueries] says who reads it and [TriageReview] who reviews it.
@RestController
@Tag(name = "triage", description = "The automated triage of newly raised tickets: its state and the category, "
		+ "priority and team it proposes. Support staff only.")
class TriageController {

	// Open Strings rather than enums: the review owns the vocabulary and answers 422, not a 400.
	record ApproveProposalRequest(@Schema(requiredMode = REQUIRED, description = "The proposal the reviewer read, "
			+ "which must be the ticket's latest") @Nullable UUID proposalId) {
	}

	record CorrectProposalRequest(@Schema(requiredMode = REQUIRED, description = "The proposal the reviewer read, "
			+ "which must be the ticket's latest") @Nullable UUID proposalId,
			@Schema(description = "BUG, QUESTION or FEATURE_REQUEST; the proposed category when absent")
			@Nullable String category,
			@Schema(description = "LOW, NORMAL, HIGH or CRITICAL; the proposed priority when absent")
			@Nullable String priority,
			@Schema(description = "The proposed team when absent") @Nullable UUID teamId) {
	}

	record DismissProposalRequest(@Schema(requiredMode = REQUIRED, description = "The proposal the reviewer read, "
			+ "which must be the ticket's latest") @Nullable UUID proposalId,
			@Schema(requiredMode = REQUIRED, description = "1 to 500 characters after trimming")
			@Nullable String reason) {
	}

	// An open String as well: an unknown mode is a 422 with the field's code, like the chat's settings.
	record ChangeModeRequest(@Schema(requiredMode = REQUIRED, description = "STOPPED, SHADOW, REVIEW or AUTOMATIC")
			@Nullable String mode) {
	}

	private static final List<String> MODES = Arrays.stream(TriageMode.values()).map(TriageMode::name).toList();

	private final TriageQueries triage;

	private final TriageReview review;

	private final TriageModeCommands modes;

	TriageController(TriageQueries triage, TriageReview review, TriageModeCommands modes) {
		this.triage = triage;
		this.review = review;
		this.modes = modes;
	}

	@Operation(summary = "A ticket's triage state with the proposal of its latest analysis, unless it is kept in "
			+ "shadow")
	@ApiResponse(responseCode = "200", description = "The triage; every field null and shadowProposal false for a "
			+ "ticket raised before triage existed. A proposal made in shadow mode is not returned: proposal is null "
			+ "and shadowProposal true")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: ticket/not-found (no such ticket, or the "
			+ "signed-in user is a customer, who sees no triage)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@GetMapping("/api/tickets/{reference}/triage")
	TicketTriage getTriage(Authentication authentication, @PathVariable String reference) {
		return triage.find(callerId(authentication), reference)
				.orElseThrow(() -> TriageProblems.notFound(reference));
	}

	@Operation(summary = "One page of the review queue: the proposals awaiting review, the one that has waited "
			+ "longest first")
	@ApiResponse(responseCode = "200", description = "The page and the number of proposals awaiting review")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: triage/not-found (the signed-in user is a "
			+ "customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "422", description = "Problem type slug: validation (errors[].code page.invalid or "
			+ "size.invalid)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@GetMapping("/api/triage/review-queue")
	ReviewQueuePage reviewQueue(Authentication authentication,
			@Parameter(description = "Only the proposals for this team")
			@RequestParam(required = false) @Nullable UUID teamId,
			@Parameter(description = "Counts from 0") @RequestParam(defaultValue = "0") int page,
			@Parameter(description = "1 to 100") @RequestParam(defaultValue = "20") int size) {
		return triage.reviewQueue(callerId(authentication), teamId, page, size);
	}

	@Operation(summary = "One page of the failed triages, the one that failed last first")
	@ApiResponse(responseCode = "200", description = "The page and the number of failed triages")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: triage/not-found (the signed-in user is a "
			+ "customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "422", description = "Problem type slug: validation (errors[].code page.invalid or "
			+ "size.invalid)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@GetMapping("/api/triage/failed")
	FailedTriagePage failed(Authentication authentication,
			@Parameter(description = "Counts from 0") @RequestParam(defaultValue = "0") int page,
			@Parameter(description = "1 to 100") @RequestParam(defaultValue = "20") int size) {
		return triage.failed(callerId(authentication), page, size);
	}

	@Operation(summary = "How many proposals await review and how many triages have failed")
	@ApiResponse(responseCode = "200", description = "The counts")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: triage/not-found (the signed-in user is a "
			+ "customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@GetMapping("/api/triage/counts")
	TriageCounts counts(Authentication authentication) {
		return triage.counts(callerId(authentication));
	}

	@Operation(summary = "Every organization with its triage mode, by organization name")
	@ApiResponse(responseCode = "200", description = "The organizations and their modes")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: triage/not-found (the signed-in user is a "
			+ "customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@GetMapping("/api/triage/modes")
	OrganizationModes modes(Authentication authentication) {
		return triage.modes(callerId(authentication));
	}

	@Operation(summary = "How the proposals of every organization are doing, by organization name and prompt version: "
			+ "the decisions of those made in review mode and the applications of those made in automatic mode")
	@ApiResponse(responseCode = "200", description = "The numbers, read from the database on each request; an "
			+ "organization with no decided or applied proposal has no version")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: triage/not-found (the signed-in user is a "
			+ "customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@GetMapping("/api/triage/numbers")
	TriageNumbers numbers(Authentication authentication) {
		return triage.numbers(callerId(authentication));
	}

	@Operation(summary = "Set the triage mode of an organization. The last write wins, and a change is added to the "
			+ "history of mode changes")
	@ApiResponse(responseCode = "200", description = "The organization with the mode it is in now")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: triage/not-found (the signed-in user is a "
			+ "customer), or organization/not-found",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "422", description = "Problem type slug: validation (errors[].code field.required "
			+ "for a blank mode, mode.unknown)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@PutMapping("/api/triage/modes/{organizationId}")
	OrganizationModes.Entry changeMode(Authentication authentication, @PathVariable UUID organizationId,
			@RequestBody ChangeModeRequest request) {
		var errors = new ArrayList<FieldError>();
		var mode = Validations.requireAllowed(errors, "mode", request.mode(), MODES);
		Validations.throwIfInvalid(errors);
		return modes.change(callerId(authentication), organizationId, TriageMode.valueOf(mode));
	}

	@Operation(summary = "Set the ceiling over every organization's triage mode: the mode that applies to an "
			+ "organization is the lower of its own and the ceiling. The last write wins, and a change is added to the "
			+ "history of mode changes")
	@ApiResponse(responseCode = "200", description = "The ceiling")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: triage/not-found (the signed-in user is a "
			+ "customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "422", description = "Problem type slug: validation (errors[].code field.required "
			+ "for a blank mode, mode.unknown)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@PutMapping("/api/triage/ceiling")
	TriageCeiling changeCeiling(Authentication authentication, @RequestBody ChangeModeRequest request) {
		var errors = new ArrayList<FieldError>();
		var mode = Validations.requireAllowed(errors, "mode", request.mode(), MODES);
		Validations.throwIfInvalid(errors);
		return new TriageCeiling(modes.changeCeiling(callerId(authentication), TriageMode.valueOf(mode)));
	}

	@Operation(summary = "One page of the history of triage mode changes, the latest first")
	@ApiResponse(responseCode = "200", description = "The page and the number of changes")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: triage/not-found (the signed-in user is a "
			+ "customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "422", description = "Problem type slug: validation (errors[].code page.invalid or "
			+ "size.invalid)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@GetMapping("/api/triage/mode-changes")
	TriageModeChanges modeChanges(Authentication authentication,
			@Parameter(description = "Counts from 0") @RequestParam(defaultValue = "0") int page,
			@Parameter(description = "1 to 100") @RequestParam(defaultValue = "20") int size) {
		return triage.modeChanges(callerId(authentication), page, size);
	}

	@Operation(summary = "Take the ticket's proposal awaiting review: everyone sees the caller as its reviewer, "
			+ "and nobody is kept from deciding it")
	@ApiResponse(responseCode = "200", description = "The triage, with the caller as the reviewer")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: ticket/not-found (no such ticket, or the "
			+ "signed-in user is a customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "409", description = "Problem type slug: triage/not-awaiting-review",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@PostMapping("/api/tickets/{reference}/triage/take")
	TicketTriage take(Authentication authentication, @PathVariable String reference) {
		return review.take(callerId(authentication), reference);
	}

	@Operation(summary = "Approve the proposal: its category, priority and team are applied to the ticket as the "
			+ "caller")
	@ApiResponse(responseCode = "200", description = "The triage, completed as approved; also for an approval "
			+ "that already stands")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: ticket/not-found (no such ticket, or the "
			+ "signed-in user is a customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "409", description = "Problem type slug: triage/not-awaiting-review (decided "
			+ "already, or not the ticket's latest proposal), triage/overridden (a person changed the ticket's "
			+ "category, priority or team, or resolved or closed it, since the analysis: nothing is applied and the "
			+ "triage is completed) or triage/needs-analysis-again (the title or description changed since the "
			+ "analysis: nothing is applied and the triage returns to pending analysis)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "422", description = "Problem type slug: validation (errors[].code field.required)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@PostMapping("/api/tickets/{reference}/triage/approve")
	TicketTriage approve(Authentication authentication, @PathVariable String reference,
			@RequestBody ApproveProposalRequest request) {
		return review.approve(callerId(authentication), reference, request.proposalId());
	}

	@Operation(summary = "Correct the proposal: its category, priority and team are applied to the ticket as the "
			+ "caller, each one the request gives in place of the proposed one")
	@ApiResponse(responseCode = "200", description = "The triage, completed as corrected, or as approved when the "
			+ "request changes none of the proposed values; also for a correction that already stands")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: ticket/not-found (no such ticket, or the "
			+ "signed-in user is a customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "409", description = "Problem type slug: triage/not-awaiting-review, "
			+ "triage/overridden or triage/needs-analysis-again, as for an approval",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "422", description = "Problem type slug: validation (errors[].code field.required, "
			+ "category.unknown, priority.unknown or teamId.unknown)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@PostMapping("/api/tickets/{reference}/triage/correct")
	TicketTriage correct(Authentication authentication, @PathVariable String reference,
			@RequestBody CorrectProposalRequest request) {
		return review.correct(callerId(authentication), reference, request.proposalId(), request.category(),
				request.priority(), request.teamId());
	}

	@Operation(summary = "Dismiss the proposal: the ticket stays as it is and the reason is recorded")
	@ApiResponse(responseCode = "200", description = "The triage, completed as dismissed; also for a dismissal "
			+ "with this reason that already stands")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: ticket/not-found (no such ticket, or the "
			+ "signed-in user is a customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "409", description = "Problem type slug: triage/not-awaiting-review (decided "
			+ "already, or not the ticket's latest proposal)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "422", description = "Problem type slug: validation (errors[].code field.required, "
			+ "field.too-long or field.invalid)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@PostMapping("/api/tickets/{reference}/triage/dismiss")
	TicketTriage dismiss(Authentication authentication, @PathVariable String reference,
			@RequestBody DismissProposalRequest request) {
		return review.dismiss(callerId(authentication), reference, request.proposalId(), request.reason());
	}

	@Operation(summary = "Retry a failed triage: it returns to pending analysis with every attempt ahead of it")
	@ApiResponse(responseCode = "200", description = "The triage, pending analysis")
	@ApiResponse(responseCode = "401", description = "Problem type slug: auth/unauthenticated",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "404", description = "Problem type slug: ticket/not-found (no such ticket, or the "
			+ "signed-in user is a customer)",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@ApiResponse(responseCode = "409", description = "Problem type slug: triage/not-failed",
			content = @Content(mediaType = MediaType.APPLICATION_PROBLEM_JSON_VALUE,
					schema = @Schema(implementation = ProblemDetail.class)))
	@PostMapping("/api/tickets/{reference}/triage/retry")
	TicketTriage retry(Authentication authentication, @PathVariable String reference) {
		return review.retry(callerId(authentication), reference);
	}

}
