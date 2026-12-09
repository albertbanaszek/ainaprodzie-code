package app.retrofit.triage;

import java.math.BigDecimal;
import java.sql.ResultSet;
import java.sql.SQLException;
import java.sql.Timestamp;
import java.sql.Types;
import java.time.Instant;
import java.util.Arrays;
import java.util.Collection;
import java.util.List;
import java.util.Map;
import java.util.Optional;
import java.util.UUID;
import java.util.function.Function;
import java.util.function.Supplier;
import java.util.stream.Collectors;
import java.util.stream.Stream;

import org.jspecify.annotations.Nullable;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Repository;
import org.springframework.transaction.annotation.Propagation;
import org.springframework.transaction.annotation.Transactional;

import app.retrofit.knowledge.SourceKind;
import app.retrofit.ticket.NamedRef;
import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;

/// The triage states, which are also the worker's jobs (triage ADR 0003), and the proposals of their analyses.
///
/// A worker holds a state through its lease: [#claim] hands a due state to one worker only, and each write of an
/// analysis's result applies only while the state is still analyzing under that worker's lease. A result that comes
/// after the lease ran out and another worker claimed the state changes nothing and answers `false`.
///
/// The writes that record a review and settle a proposal ([#take], [#complete], [#analyzeAgain]) do not check the
/// state they change. They run in the transaction of a caller that holds the state's row and has read or just written
/// its state: a review through [#lock], the worker through [#awaitReview].
@Repository
class TriageStates {

	/// Each state with its latest proposal, the one a review decides on and the review queue is ordered by.
	private static final String WITH_LATEST_PROPOSAL = """
			FROM triage_state s
			JOIN LATERAL (
			    SELECT p.id, p.team_id, p.created_at
			    FROM triage_proposal p
			    WHERE p.ticket_id = s.ticket_id
			    ORDER BY p.created_at DESC
			    LIMIT 1
			) latest ON true
			""";

	private static final String UNDER_LEASE = """
			WHERE ticket_id = :ticketId AND state = 'ANALYZING' AND lease_expires_at = :leaseExpiresAt
			""";

	private final JdbcClient jdbc;

	TriageStates(JdbcClient jdbc) {
		this.jdbc = jdbc;
	}

	/// A newly raised ticket's state: pending analysis, due at once.
	void create(UUID ticketId, String reference, Instant now) {
		jdbc.sql("""
				INSERT INTO triage_state (ticket_id, ticket_reference, state, next_attempt_at, created_at, updated_at)
				VALUES (:ticketId, :reference, 'PENDING_ANALYSIS', :now, :now, :now)
				""")
				.param("ticketId", ticketId)
				.param("reference", reference)
				.param("now", Timestamp.from(now))
				.update();
	}

	/// Claims the state that has been due longest at `dueAt`, if one is, until `leaseExpiresAt`. Due is a state pending
	/// analysis whose next attempt has come, and one whose analysis outlived its lease, because the app stopped in the
	/// middle of it: that is resuming after a restart. The analysis that outlived its lease counts as an attempt, so a
	/// ticket whose analysis never ends does not come back for ever. The row lock skips the rows another worker is
	/// claiming, so two workers never claim the same state. A state whose ticket's organization has the applying mode
	/// stopped is not due (triage ADR 0009): it waits, with no attempt used, until the mode is raised.
	Optional<Claim> claim(Instant dueAt, Instant leaseExpiresAt, Instant now) {
		return jdbc.sql("""
				UPDATE triage_state
				SET state = 'ANALYZING', lease_expires_at = :leaseExpiresAt, next_attempt_at = NULL, updated_at = :now,
				    attempts = attempts + CASE WHEN state = 'ANALYZING' THEN 1 ELSE 0 END
				WHERE ticket_id = (
				    SELECT s.ticket_id
				    FROM triage_state s
				    JOIN ticket t ON t.id = s.ticket_id
				    WHERE ((s.state = 'PENDING_ANALYSIS' AND s.next_attempt_at <= :dueAt)
				        OR (s.state = 'ANALYZING' AND s.lease_expires_at <= :dueAt))
				      AND\s""" + TriageModes.NOT_STOPPED + """
				    ORDER BY coalesce(s.next_attempt_at, s.lease_expires_at), s.ticket_id
				    LIMIT 1
				    FOR UPDATE OF s SKIP LOCKED
				)
				RETURNING ticket_id, ticket_reference, attempts, delays
				""")
				.param("dueAt", Timestamp.from(dueAt))
				.param("now", Timestamp.from(now))
				.param("leaseExpiresAt", Timestamp.from(leaseExpiresAt))
				.query((rs, rowNum) -> new Claim(rs.getObject("ticket_id", UUID.class), rs.getString("ticket_reference"),
						rs.getInt("attempts"), rs.getInt("delays"), leaseExpiresAt))
				.optional();
	}

	/// Ends the claimed analysis with a proposal: the state awaits review from now on, unless its caller applies the
	/// proposal in the same transaction. The caller stores the proposal with [#store] when this answers `true`.
	@Transactional(propagation = Propagation.MANDATORY)
	boolean awaitReview(Claim claim, Instant now) {
		return jdbc.sql("""
				UPDATE triage_state
				SET state = 'AWAITING_REVIEW', lease_expires_at = NULL, delays = 0, failure_reason = NULL,
				    updated_at = :now
				""" + UNDER_LEASE)
				.param("now", Timestamp.from(now))
				.param("ticketId", claim.ticketId())
				.param("leaseExpiresAt", Timestamp.from(claim.leaseExpiresAt()))
				.update() == 1;
	}

	/// Stores the proposal of the ticket's latest analysis, with the triage `mode` it was made in.
	@Transactional(propagation = Propagation.MANDATORY)
	void store(UUID ticketId, NewProposal proposal, TriageMode mode, @Nullable String traceId, Instant now) {
		var id = UUID.randomUUID();
		var analyzed = proposal.analyzed();
		jdbc.sql("""
				INSERT INTO triage_proposal (id, ticket_id, category, priority, team_id, rationale, review_reasons,
				                             analyzed_title, analyzed_description, analyzed_category,
				                             analyzed_priority, analyzed_team_id, prompt_version, model_alias,
				                             provider_model, input_tokens, output_tokens, cost_usd, trace_id, mode,
				                             created_at)
				VALUES (:id, :ticketId, :category, :priority, :teamId, :rationale, :reviewReasons, :analyzedTitle,
				        :analyzedDescription, :analyzedCategory, :analyzedPriority, :analyzedTeamId, :promptVersion,
				        :modelAlias, :providerModel, :inputTokens, :outputTokens, :costUsd, :traceId, :mode, :now)
				""")
				.param("id", id)
				.param("ticketId", ticketId)
				.param("category", proposal.category().name())
				.param("priority", proposal.priority().name())
				.param("teamId", proposal.teamId())
				.param("rationale", proposal.rationale())
				.param("reviewReasons", proposal.reviewReasons().stream().map(Enum::name).toArray(String[]::new))
				.param("analyzedTitle", analyzed.title())
				.param("analyzedDescription", analyzed.description())
				.param("analyzedCategory", analyzed.category() == null ? null : analyzed.category().name(),
						Types.VARCHAR)
				.param("analyzedPriority", analyzed.priority().name())
				.param("analyzedTeamId", analyzed.teamId(), Types.OTHER)
				.param("promptVersion", proposal.promptVersion())
				.param("modelAlias", proposal.modelAlias())
				.param("providerModel", proposal.providerModel(), Types.VARCHAR)
				.param("inputTokens", proposal.inputTokens())
				.param("outputTokens", proposal.outputTokens())
				.param("costUsd", proposal.costUsd(), Types.NUMERIC)
				.param("traceId", traceId, Types.VARCHAR)
				.param("mode", mode.name())
				.param("now", Timestamp.from(now))
				.update();
		var sources = proposal.sources();
		for (var ordinal = 0; ordinal < sources.size(); ordinal++) {
			var source = sources.get(ordinal);
			jdbc.sql("""
					INSERT INTO triage_proposal_source (proposal_id, ordinal, source_kind, source_id, title)
					VALUES (:proposalId, :ordinal, :kind, :sourceId, :title)
					""")
					.param("proposalId", id)
					.param("ordinal", ordinal)
					.param("kind", source.kind().name())
					.param("sourceId", source.id())
					.param("title", source.title())
					.update();
		}
	}

	/// The ticket's latest proposal when it was made for this text, the title and description a proposal records it
	/// was made for; empty when the latest proposal was made for another text or the ticket has none. An analysis of
	/// a text that the latest proposal covers buys nothing.
	Optional<StoredProposal> latestProposalFor(UUID ticketId, String title, String description) {
		return jdbc.sql("""
				SELECT mode, category, priority, team_id, cardinality(review_reasons) = 0 AS clear_cut,
				       CASE WHEN decided_at IS NULL THEN NULL
				            WHEN final_category IS NULL THEN 'DISMISSED'
				            WHEN (final_category, final_priority, final_team_id) IS NOT DISTINCT FROM
				                 (category, priority, team_id) THEN 'APPROVED'
				            ELSE 'CORRECTED' END AS decision,
				       analyzed_title = :title AND analyzed_description = :description AS for_this_text
				FROM triage_proposal
				WHERE ticket_id = :ticketId
				ORDER BY created_at DESC
				LIMIT 1
				""")
				.param("ticketId", ticketId)
				.param("title", title)
				.param("description", description)
				.query((rs, rowNum) -> new Latest(rs.getBoolean("for_this_text"),
						new StoredProposal(TriageMode.valueOf(rs.getString("mode")),
								new Applied(TicketCategory.valueOf(rs.getString("category")),
										TicketPriority.valueOf(rs.getString("priority")), rs.getObject("team_id", UUID.class)),
								rs.getBoolean("clear_cut"),
								rs.getString("decision") == null ? null : TriageOutcome.valueOf(rs.getString("decision")))))
				.optional()
				.filter(Latest::forThisText)
				.map(Latest::proposal);
	}

	/// Returns the state to pending analysis after a transient failure, due again at `nextAttemptAt`. It uses no
	/// attempt, and counts the delay so that the next one can be longer.
	boolean delay(Claim claim, String reason, Instant nextAttemptAt, Instant now) {
		return jdbc.sql("""
				UPDATE triage_state
				SET state = 'PENDING_ANALYSIS', lease_expires_at = NULL, next_attempt_at = :nextAttemptAt,
				    delays = delays + 1, failure_reason = :reason, updated_at = :now
				""" + UNDER_LEASE)
				.param("nextAttemptAt", Timestamp.from(nextAttemptAt))
				.param("reason", reason)
				.param("now", Timestamp.from(now))
				.param("ticketId", claim.ticketId())
				.param("leaseExpiresAt", Timestamp.from(claim.leaseExpiresAt()))
				.update() == 1;
	}

	/// Returns a state whose analysis ended while triage was stopped to pending analysis, due at once. Unlike
	/// [#analyzeAgain] it keeps the attempts the state has used: the analysis was thrown away by the stop, not by the
	/// ticket. It runs after [#awaitReview] in the transaction that holds the ticket's row, so no lease is left to check.
	/// Due at once is no loop: a stopped organization's states are not claimed.
	@Transactional(propagation = Propagation.MANDATORY)
	void discard(UUID ticketId, Instant now) {
		jdbc.sql("""
				UPDATE triage_state
				SET state = 'PENDING_ANALYSIS', next_attempt_at = :now, updated_at = :now
				WHERE ticket_id = :ticketId
				""")
				.param("now", Timestamp.from(now))
				.param("ticketId", ticketId)
				.update();
	}

	/// Counts an attempt that ended without a proposal. With `nextAttemptAt` the state returns to pending analysis;
	/// without one it is failed, and stays so until support staff retry it.
	boolean useAttempt(Claim claim, String reason, @Nullable Instant nextAttemptAt, Instant now) {
		return jdbc.sql("""
				UPDATE triage_state
				SET state = :state, lease_expires_at = NULL, next_attempt_at = :nextAttemptAt, attempts = attempts + 1,
				    delays = 0, failure_reason = :reason, updated_at = :now
				""" + UNDER_LEASE)
				.param("state", (nextAttemptAt == null ? TriageState.FAILED : TriageState.PENDING_ANALYSIS).name())
				.param("nextAttemptAt", nextAttemptAt == null ? null : Timestamp.from(nextAttemptAt), Types.TIMESTAMP)
				.param("reason", reason)
				.param("now", Timestamp.from(now))
				.param("ticketId", claim.ticketId())
				.param("leaseExpiresAt", Timestamp.from(claim.leaseExpiresAt()))
				.update() == 1;
	}

	/// Fails a state claimed with its attempts already used, before another analysis starts.
	boolean fail(Claim claim, String reason, Instant now) {
		return jdbc.sql("""
				UPDATE triage_state
				SET state = 'FAILED', lease_expires_at = NULL, delays = 0, failure_reason = :reason, updated_at = :now
				""" + UNDER_LEASE)
				.param("reason", reason)
				.param("now", Timestamp.from(now))
				.param("ticketId", claim.ticketId())
				.param("leaseExpiresAt", Timestamp.from(claim.leaseExpiresAt()))
				.update() == 1;
	}

	/// Locks the state of the ticket with this reference until the transaction ends and answers its ticket's id, or
	/// empty when the ticket has no triage. Every decision of a review takes this lock first, so two decisions on one
	/// proposal follow each other and the second finds the first one's result.
	@Transactional(propagation = Propagation.MANDATORY)
	Optional<UUID> lock(String reference) {
		return jdbc.sql("SELECT ticket_id FROM triage_state WHERE ticket_reference = :reference FOR UPDATE")
				.param("reference", reference)
				.query(UUID.class)
				.optional();
	}

	/// What the ticket held when this proposal was made.
	Analyzed analyzed(UUID proposalId) {
		return jdbc.sql("""
				SELECT analyzed_title, analyzed_description, analyzed_category, analyzed_priority, analyzed_team_id
				FROM triage_proposal
				WHERE id = :proposalId
				""")
				.param("proposalId", proposalId)
				.query((rs, rowNum) -> new Analyzed(rs.getString("analyzed_title"), rs.getString("analyzed_description"),
						category(rs, "analyzed_category"), TicketPriority.valueOf(rs.getString("analyzed_priority")),
						rs.getObject("analyzed_team_id", UUID.class)))
				.single();
	}

	/// Records the reviewer who took the proposal awaiting review, and when.
	@Transactional(propagation = Propagation.MANDATORY)
	void take(UUID ticketId, UUID reviewerId, Instant now) {
		jdbc.sql("""
				UPDATE triage_state
				SET reviewer_id = :reviewerId, taken_at = :now, updated_at = :now
				WHERE ticket_id = :ticketId
				""")
				.param("reviewerId", reviewerId)
				.param("now", Timestamp.from(now))
				.param("ticketId", ticketId)
				.update();
	}

	/// When `reviewerId` took the proposal awaiting review: `null` when nobody or another reviewer holds it, and for
	/// a proposal taken before that time was recorded.
	@Transactional(propagation = Propagation.MANDATORY)
	@Nullable Instant takenAt(UUID ticketId, UUID reviewerId) {
		return jdbc.sql("SELECT taken_at FROM triage_state WHERE ticket_id = :ticketId AND reviewer_id = :reviewerId")
				.param("ticketId", ticketId)
				.param("reviewerId", reviewerId)
				.query((rs, rowNum) -> rs.getTimestamp("taken_at"))
				.optional()
				.map(Timestamp::toInstant)
				.orElse(null);
	}

	/// Completes the triage with a person's decision on its proposal: the values that were applied, or the reason of
	/// a dismissal.
	@Transactional(propagation = Propagation.MANDATORY)
	void decide(UUID ticketId, UUID proposalId, TriageOutcome outcome, UUID decidedBy, @Nullable Applied applied,
			@Nullable String dismissalReason, Instant now) {
		complete(ticketId, outcome, now);
		jdbc.sql("""
				UPDATE triage_proposal
				SET decided_by = :decidedBy, decided_at = :now, final_category = :category, final_priority = :priority,
				    final_team_id = :teamId, dismissal_reason = :dismissalReason
				WHERE id = :proposalId
				""")
				.param("decidedBy", decidedBy)
				.param("now", Timestamp.from(now))
				.param("category", applied == null ? null : applied.category().name(), Types.VARCHAR)
				.param("priority", applied == null ? null : applied.priority().name(), Types.VARCHAR)
				.param("teamId", applied == null ? null : applied.teamId(), Types.OTHER)
				.param("dismissalReason", dismissalReason, Types.VARCHAR)
				.param("proposalId", proposalId)
				.update();
	}

	/// Completes the triage of a proposal awaiting review, which no reviewer holds any longer.
	@Transactional(propagation = Propagation.MANDATORY)
	void complete(UUID ticketId, TriageOutcome outcome, Instant now) {
		jdbc.sql("""
				UPDATE triage_state
				SET state = 'COMPLETED', outcome = :outcome, reviewer_id = NULL, taken_at = NULL, updated_at = :now
				WHERE ticket_id = :ticketId
				""")
				.param("outcome", outcome.name())
				.param("now", Timestamp.from(now))
				.param("ticketId", ticketId)
				.update();
	}

	/// Returns the triage to pending analysis, due at once and with every attempt ahead of it: a failed one that
	/// support staff retry, and one whose proposal was made for a text the ticket no longer has. The reason the
	/// earlier attempts failed with goes with them, or the state would read as delayed by it.
	@Transactional(propagation = Propagation.MANDATORY)
	void analyzeAgain(UUID ticketId, Instant now) {
		jdbc.sql("""
				UPDATE triage_state
				SET state = 'PENDING_ANALYSIS', next_attempt_at = :now, attempts = 0, delays = 0, reviewer_id = NULL,
				    taken_at = NULL, failure_reason = NULL, updated_at = :now
				WHERE ticket_id = :ticketId
				""")
				.param("now", Timestamp.from(now))
				.param("ticketId", ticketId)
				.update();
	}

	/// The triage of the ticket with this reference with its latest proposal, or empty when the ticket has none. A
	/// proposal made in shadow mode is not returned, only that there is one, until a person has given the ticket a
	/// team (triage ADR 0010): the hiding is here, in the one read that gives a proposal to the ticket page, so no
	/// caller can forget it.
	@Transactional(readOnly = true)
	Optional<TicketTriage> find(String reference) {
		return find(reference, Optional::empty);
	}

	/// As [#find(String)], giving a shadow proposal along with the person's values once `compared` has them.
	/// `compared` is asked only for a shadow proposal.
	@Transactional(readOnly = true)
	Optional<TicketTriage> find(String reference, Supplier<Optional<PersonsValues>> compared) {
		return jdbc.sql("""
				SELECT s.ticket_id, s.state, s.outcome, s.failure_reason, s.reviewer_id,
				       reviewer.display_name AS reviewer_name
				FROM triage_state s
				LEFT JOIN app_user reviewer ON reviewer.id = s.reviewer_id
				WHERE s.ticket_reference = :reference
				""")
				.param("reference", reference)
				.query((rs, rowNum) -> {
					var outcome = rs.getString("outcome");
					var latest = latestProposal(rs.getObject("ticket_id", UUID.class));
					var shadow = latest != null && latest.mode() == TriageMode.SHADOW;
					var persons = shadow ? compared.get().orElse(null) : null;
					return new TicketTriage(TriageState.valueOf(rs.getString("state")),
							outcome == null ? null : TriageOutcome.valueOf(outcome), rs.getString("failure_reason"),
							optionalRef(rs, "reviewer_id", "reviewer_name"), shadow && persons == null ? null : latest,
							shadow, persons);
				})
				.optional();
	}

	/// One page of the states awaiting review with their proposals, the one that has waited longest first, and how
	/// many there are on all pages. With a `teamId`, only the proposals for that team.
	@Transactional(readOnly = true)
	Page<Awaiting> awaitingReview(@Nullable UUID teamId, int page, int size) {
		var from = WITH_LATEST_PROPOSAL + """
				LEFT JOIN app_user reviewer ON reviewer.id = s.reviewer_id
				WHERE s.state = 'AWAITING_REVIEW'
				""" + (teamId == null ? "" : "AND latest.team_id = :teamId\n");
		var count = jdbc.sql("SELECT count(*)\n" + from);
		var rows = jdbc.sql("""
				SELECT s.ticket_reference, s.reviewer_id, reviewer.display_name AS reviewer_name,
				       latest.id AS proposal_id
				""" + from + """
				ORDER BY latest.created_at, s.ticket_reference
				LIMIT :limit OFFSET :offset
				""");
		if (teamId != null) {
			count = count.param("teamId", teamId);
			rows = rows.param("teamId", teamId);
		}
		record Row(String reference, @Nullable NamedRef reviewer, UUID proposalId) {
		}
		var found = rows.param("limit", size)
				.param("offset", (long) page * size)
				.query((rs, rowNum) -> new Row(rs.getString("ticket_reference"),
						optionalRef(rs, "reviewer_id", "reviewer_name"), rs.getObject("proposal_id", UUID.class)))
				.list();
		var proposals = proposals(found.stream().map(Row::proposalId).toList());
		return new Page<>(found.stream()
				.map(row -> new Awaiting(row.reference(), row.reviewer(), proposals.get(row.proposalId())))
				.toList(), count.query(Long.class).single());
	}

	/// One page of the failed states, the one that failed last first, and how many there are on all pages.
	@Transactional(readOnly = true)
	Page<Failed> failed(int page, int size) {
		var items = jdbc.sql("""
				SELECT ticket_reference, failure_reason, updated_at
				FROM triage_state
				WHERE state = 'FAILED'
				ORDER BY updated_at DESC, ticket_reference
				LIMIT :limit OFFSET :offset
				""")
				.param("limit", size)
				.param("offset", (long) page * size)
				.query((rs, rowNum) -> new Failed(rs.getString("ticket_reference"), rs.getString("failure_reason"),
						rs.getTimestamp("updated_at").toInstant()))
				.list();
		return new Page<>(items, jdbc.sql("SELECT count(*) FROM triage_state WHERE state = 'FAILED'")
				.query(Long.class).single());
	}

	TriageCounts counts() {
		return jdbc.sql("""
				SELECT count(*) FILTER (WHERE state = 'AWAITING_REVIEW') AS awaiting_review,
				       count(*) FILTER (WHERE state = 'FAILED') AS failed
				FROM triage_state
				WHERE state IN ('AWAITING_REVIEW', 'FAILED')
				""")
				.query((rs, rowNum) -> new TriageCounts(rs.getLong("awaiting_review"), rs.getLong("failed")))
				.single();
	}

	/// How many completed triages ended with this triage outcome.
	long completed(TriageOutcome outcome) {
		return jdbc.sql("SELECT count(*) FROM triage_state WHERE state = 'COMPLETED' AND outcome = :outcome")
				.param("outcome", outcome.name())
				.query(Long.class)
				.single();
	}

	/// How many triages are not yet through their analysis, pending analysis or analyzing, and how many of them are
	/// being retried: an attempt or a delay is behind them.
	Unanalyzed unanalyzed() {
		return jdbc.sql("""
				SELECT count(*) AS total, count(*) FILTER (WHERE attempts > 0 OR delays > 0) AS retried
				FROM triage_state
				WHERE state IN ('PENDING_ANALYSIS', 'ANALYZING')
				""")
				.query((rs, rowNum) -> new Unanalyzed(rs.getLong("total"), rs.getLong("retried")))
				.single();
	}

	/// When the proposal that has awaited review longest was made, the first of the review queue; empty while the
	/// queue is.
	Optional<Instant> oldestAwaitingReview() {
		return jdbc.sql("SELECT min(latest.created_at) AS created_at\n" + WITH_LATEST_PROPOSAL
				+ "WHERE s.state = 'AWAITING_REVIEW'\n")
				.query((rs, rowNum) -> rs.getTimestamp("created_at"))
				.optional()
				.map(Timestamp::toInstant);
	}

	private static final String PROPOSALS = """
			SELECT p.id, p.category, p.priority, p.team_id, team.name AS team_name, p.rationale, p.review_reasons,
			       p.analyzed_category, p.analyzed_priority, p.analyzed_team_id, analyzed_team.name AS analyzed_team_name,
			       p.prompt_version, p.model_alias, p.provider_model, p.input_tokens, p.output_tokens, p.cost_usd, p.trace_id,
			       p.created_at, p.mode, p.decided_by, decider.display_name AS decided_by_name, p.decided_at, p.final_category,
			       p.final_priority, p.final_team_id, final_team.name AS final_team_name, p.dismissal_reason
			FROM triage_proposal p
			JOIN team ON team.id = p.team_id
			LEFT JOIN team analyzed_team ON analyzed_team.id = p.analyzed_team_id
			LEFT JOIN app_user decider ON decider.id = p.decided_by
			LEFT JOIN team final_team ON final_team.id = p.final_team_id
			""";

	private @Nullable TriageProposal latestProposal(UUID ticketId) {
		return jdbc.sql(PROPOSALS + """
				WHERE p.ticket_id = :ticketId
				ORDER BY p.created_at DESC
				LIMIT 1
				""")
				.param("ticketId", ticketId)
				.query((rs, rowNum) -> proposal(rs, id -> sources(List.of(id)).getOrDefault(id, List.of())))
				.optional()
				.orElse(null);
	}

	private Map<UUID, TriageProposal> proposals(List<UUID> ids) {
		if (ids.isEmpty()) {
			return Map.of();
		}
		var sources = sources(ids);
		return jdbc.sql(PROPOSALS + "WHERE p.id IN (:ids)\n")
				.param("ids", ids)
				.query((rs, rowNum) -> proposal(rs, id -> sources.getOrDefault(id, List.of())))
				.stream()
				.collect(Collectors.toMap(TriageProposal::id, Function.identity()));
	}

	private static TriageProposal proposal(ResultSet rs, Function<UUID, List<TriageProposal.Source>> sources)
			throws SQLException {
		var id = rs.getObject("id", UUID.class);
		var decidedBy = optionalRef(rs, "decided_by", "decided_by_name");
		var finalPriority = rs.getString("final_priority");
		return new TriageProposal(id, TicketCategory.valueOf(rs.getString("category")),
				TicketPriority.valueOf(rs.getString("priority")),
				new NamedRef(rs.getObject("team_id", UUID.class), rs.getString("team_name")), rs.getString("rationale"),
				sources.apply(id), reviewReasons(rs), category(rs, "analyzed_category"),
				TicketPriority.valueOf(rs.getString("analyzed_priority")),
				optionalRef(rs, "analyzed_team_id", "analyzed_team_name"), rs.getString("prompt_version"),
				rs.getString("model_alias"), rs.getString("provider_model"), rs.getInt("input_tokens"), rs.getInt("output_tokens"),
				rs.getBigDecimal("cost_usd"), rs.getString("trace_id"), rs.getTimestamp("created_at").toInstant(),
				TriageMode.valueOf(rs.getString("mode")),
				decidedBy == null ? null
						: new TriageProposal.Decision(decidedBy, rs.getTimestamp("decided_at").toInstant(),
								category(rs, "final_category"),
								finalPriority == null ? null : TicketPriority.valueOf(finalPriority),
								optionalRef(rs, "final_team_id", "final_team_name"), rs.getString("dismissal_reason")));
	}

	/// The sources of these proposals, each proposal's in the order its rationale names them.
	private Map<UUID, List<TriageProposal.Source>> sources(Collection<UUID> proposalIds) {
		record Row(UUID proposalId, TriageProposal.Source source) {
		}
		return jdbc.sql("""
				SELECT proposal_id, source_kind, source_id, title
				FROM triage_proposal_source
				WHERE proposal_id IN (:proposalIds)
				ORDER BY proposal_id, ordinal
				""")
				.param("proposalIds", proposalIds)
				.query((rs, rowNum) -> new Row(rs.getObject("proposal_id", UUID.class),
						new TriageProposal.Source(SourceKind.valueOf(rs.getString("source_kind")),
								rs.getString("source_id"), rs.getString("title"))))
				.stream()
				.collect(Collectors.groupingBy(Row::proposalId, Collectors.mapping(Row::source, Collectors.toList())));
	}

	private static List<ReviewReason> reviewReasons(ResultSet rs) throws SQLException {
		return Arrays.stream((String[]) rs.getArray("review_reasons").getArray()).map(ReviewReason::valueOf).toList();
	}

	private static @Nullable TicketCategory category(ResultSet rs, String column) throws SQLException {
		var category = rs.getString(column);
		return category == null ? null : TicketCategory.valueOf(category);
	}

	private static @Nullable NamedRef optionalRef(ResultSet rs, String idColumn, String nameColumn)
			throws SQLException {
		var id = rs.getObject(idColumn, UUID.class);
		return id == null ? null : new NamedRef(id, rs.getString(nameColumn));
	}

	/// Some of a list's items with the number of items on all its pages.
	record Page<T>(List<T> items, long total) {
	}

	/// A proposal awaiting review, with the reviewer who took it.
	record Awaiting(String reference, @Nullable NamedRef reviewer, TriageProposal proposal) {
	}

	/// A failed triage: why its last analysis ended without a proposal, and when.
	record Failed(String reference, @Nullable String failureReason, Instant failedAt) {
	}

	/// The triages not yet through their analysis, and those of them being retried.
	record Unanalyzed(long total, long retried) {
	}

	/// A state one worker holds until its lease runs out. The lease's end names the claim: a later claim of the same
	/// state has a later one.
	record Claim(UUID ticketId, String reference, int attempts, int delays, Instant leaseExpiresAt) {
	}

	/// What an analysis proposes, before it is stored. The review reasons are in the order of [ReviewReason]: those
	/// the analysis named, and after [#heldFor] the one that only the ticket as it is when the proposal is stored
	/// can show.
	record NewProposal(TicketCategory category, TicketPriority priority, UUID teamId, String rationale,
			List<TriageProposal.Source> sources, List<ReviewReason> reviewReasons, Analyzed analyzed,
			String promptVersion, String modelAlias, @Nullable String providerModel, int inputTokens, int outputTokens,
			@Nullable BigDecimal costUsd) {

		/// This proposal with one more review reason, the last of its reasons in the order of [ReviewReason].
		NewProposal heldFor(ReviewReason reason) {
			return new NewProposal(category, priority, teamId, rationale, sources,
					Stream.concat(reviewReasons.stream(), Stream.of(reason)).toList(), analyzed, promptVersion,
					modelAlias, providerModel, inputTokens, outputTokens, costUsd);
		}

	}

	/// What the ticket held when it was analysed, which a proposal is checked against before it is applied (triage
	/// ADR 0005).
	record Analyzed(String title, String description, @Nullable TicketCategory category, TicketPriority priority,
			@Nullable UUID teamId) {
	}

	/// What the latest proposal of a ticket records of its own fate: the mode it was made in, its values, whether it
	/// has no review reason, and the outcome of the decision a person made on it, `null` while none was made.
	record StoredProposal(TriageMode mode, Applied values, boolean clearCut, @Nullable TriageOutcome decision) {
	}

	private record Latest(boolean forThisText, StoredProposal proposal) {
	}

	/// The category, priority and team a decision applied to the ticket.
	record Applied(TicketCategory category, TicketPriority priority, UUID teamId) {
	}

}
