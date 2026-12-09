package app.retrofit.triage;

import java.time.Instant;
import java.util.List;
import java.util.UUID;

import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Repository;
import org.springframework.transaction.annotation.Transactional;

import app.retrofit.ticket.TicketCategory;
import app.retrofit.ticket.TicketPriority;
import app.retrofit.triage.TriageNumbers.Counted;
import app.retrofit.triage.TriageNumbers.Kind;

/// Counts the proposals the numbers beside the triage modes are made of (triage ADR 0009), on each read, from triage's
/// own tables.
///
/// A proposal counts under the mode on its own row, the one it was made in, so one made in review and decided after its
/// organization moved to automatic counts as review.
///
/// - Made in review mode and decided: approved, corrected or dismissed. The three values the person applied are
///   compared with the proposed ones, so a correction that changed none of them counts as approved, as the review
///   records it (triage ADR 0005).
/// - Made in automatic mode without a review reason: applied automatically or overridden, which the triage state of
///   the ticket's latest proposal says. An earlier proposal of a ticket was replaced by a new analysis, so it has no
///   outcome of its own.
///
/// A proposal that waits for a person, and one that needed a person in automatic mode, is in no count: neither says how
/// the mode it was made in is doing.
///
/// A proposal made in shadow mode is no count here: [#shadowProposals()] lists each with the values it proposes, for the
/// agreement to be worked out against what a person decided, which the audit history of its ticket holds.
@Repository
class TriageTally {

	private final JdbcClient jdbc;

	TriageTally(JdbcClient jdbc) {
		this.jdbc = jdbc;
	}

	/// The counted proposals of every organization, by prompt version and kind, and whether they had a review reason.
	@Transactional(readOnly = true)
	List<Counted> count() {
		return jdbc.sql("""
				SELECT organization_id, prompt_version, kind, without_review_reason, count(*) AS proposals,
				       max(created_at) AS latest
				FROM (
				    SELECT t.organization_id, p.prompt_version, p.created_at,
				           cardinality(p.review_reasons) = 0 AS without_review_reason,
				           CASE
				               WHEN p.mode = 'REVIEW' AND p.decided_by IS NOT NULL THEN
				                   CASE
				                       WHEN p.dismissal_reason IS NOT NULL THEN 'DISMISSED'
				                       WHEN p.final_category = p.category AND p.final_priority = p.priority
				                            AND p.final_team_id = p.team_id THEN 'APPROVED'
				                       ELSE 'CORRECTED'
				                   END
				               WHEN p.mode = 'AUTOMATIC' AND p.decided_by IS NULL AND cardinality(p.review_reasons) = 0
				                    AND s.outcome IN ('APPLIED_AUTOMATICALLY', 'OVERRIDDEN')
				                    AND NOT EXISTS (SELECT 1 FROM triage_proposal later
				                                    WHERE later.ticket_id = p.ticket_id AND later.created_at > p.created_at)
				                   THEN s.outcome
				           END AS kind
				    FROM triage_proposal p
				    JOIN triage_state s ON s.ticket_id = p.ticket_id
				    JOIN ticket t ON t.id = p.ticket_id
				) classified
				WHERE kind IS NOT NULL
				GROUP BY organization_id, prompt_version, kind, without_review_reason
				""")
				.query((rs, rowNum) -> new Counted(rs.getObject("organization_id", UUID.class),
						rs.getString("prompt_version"), Kind.valueOf(rs.getString("kind")),
						rs.getBoolean("without_review_reason"), rs.getLong("proposals"),
						rs.getTimestamp("latest").toInstant()))
				.list();
	}

	/// Every proposal made in shadow mode, of every organization, with the values it proposes and the reference of its
	/// ticket. An earlier proposal of a ticket stays one: each was made by a prompt version, and the agreement is
	/// counted per version.
	@Transactional(readOnly = true)
	List<ShadowProposal> shadowProposals() {
		return jdbc.sql("""
				SELECT t.organization_id, s.ticket_reference, p.prompt_version, p.created_at, p.category, p.priority,
				       team.name AS team_name, cardinality(p.review_reasons) > 0 AS with_review_reason
				FROM triage_proposal p
				JOIN triage_state s ON s.ticket_id = p.ticket_id
				JOIN ticket t ON t.id = p.ticket_id
				JOIN team ON team.id = p.team_id
				WHERE p.mode = 'SHADOW'
				""")
				.query((rs, rowNum) -> new ShadowProposal(rs.getObject("organization_id", UUID.class),
						rs.getString("ticket_reference"), rs.getString("prompt_version"),
						rs.getTimestamp("created_at").toInstant(), TicketCategory.valueOf(rs.getString("category")),
						TicketPriority.valueOf(rs.getString("priority")), rs.getString("team_name"),
						rs.getBoolean("with_review_reason")))
				.list();
	}

	/// A proposal made in shadow mode, with the values it proposes; the team by its name, as the audit history spells it.
	record ShadowProposal(UUID organizationId, String reference, String promptVersion, Instant madeAt,
			TicketCategory category, TicketPriority priority, String team, boolean withReviewReason) {
	}

}
