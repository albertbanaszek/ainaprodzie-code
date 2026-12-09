package app.retrofit;

import static org.assertj.core.api.Assertions.assertThat;

import javax.sql.DataSource;

import org.junit.jupiter.api.BeforeEach;
import org.junit.jupiter.api.Test;
import org.springframework.beans.factory.annotation.Autowired;
import org.springframework.core.io.ClassPathResource;
import org.springframework.jdbc.datasource.init.ResourceDatabasePopulator;
import org.springframework.transaction.annotation.Transactional;

/// The dev seed (`db/seed/demo-data.sql`, then its CREATED backfill `db/seed/demo-data-created-audit.sql`, its LINK
/// audit alignment `db/seed/demo-data-link-audit.sql`, the knowledge base's prompt injection
/// `db/seed/demo-data-knowledge.sql`, the PESEL comment `db/seed/demo-data-pesel.sql` and the review queue's tickets
/// `db/seed/demo-data-triage.sql`, and their triage modes `db/seed/demo-data-triage-mode.sql` and
/// `db/seed/demo-data-triage-shadow.sql`) applied to the current schema inside a rolled-back transaction, so a schema
/// change that the hand-written demo data no longer satisfies fails here instead of on the next `dev` start.
@Transactional
class DemoDataTests extends RandomPortContext {

	private static final String SEED_ORGANIZATIONS = """
			('00000000-0000-0000-0000-0000000b0001', '00000000-0000-0000-0000-0000000b0002',
			 '00000000-0000-0000-0000-0000000b0003')""";

	@Autowired
	DataSource dataSource;

	@BeforeEach
	void applySeed() {
		// The triage account of the dev seed (db-202611111020-dev-seed-triage-account), which wrote one ticket's values.
		jdbc.sql("""
				INSERT INTO team (id, name, description, created_at, updated_at)
				VALUES ('00000000-0000-0000-0000-0000000c00a1', 'Triage account team', 'Test team.', now(), now())
				""").update();
		jdbc.sql("""
				INSERT INTO app_user (id, email, display_name, password_hash, roles, team_id, language, created_at,
				                      updated_at)
				VALUES ('00000000-0000-0000-0000-00000000a0a1', 'triage@example.com', 'Retrofit Triage', '{bcrypt}!',
				        ARRAY['SUPPORT']::text[], '00000000-0000-0000-0000-0000000c00a1', 'en', now(), now())
				""").update();
		new ResourceDatabasePopulator(new ClassPathResource("db/seed/demo-data.sql"),
				new ClassPathResource("db/seed/demo-data-created-audit.sql"),
				new ClassPathResource("db/seed/demo-data-link-audit.sql"),
				new ClassPathResource("db/seed/demo-data-knowledge.sql"),
				new ClassPathResource("db/seed/demo-data-pesel.sql"),
				new ClassPathResource("db/seed/demo-data-triage.sql"),
				new ClassPathResource("db/seed/demo-data-triage-mode.sql"),
				new ClassPathResource("db/seed/demo-data-triage-shadow.sql")).execute(dataSource);
	}

	@Test
	void everyTicketHasOneCreatedEntryByItsAuthorAtItsCreation() {
		assertThat(count("""
				SELECT count(*) FROM ticket t
				WHERE t.organization_id IN %s
				  AND (SELECT count(*) FROM ticket_audit_entry a
				       WHERE a.ticket_id = t.id AND a.field = 'CREATED' AND a.actor_id = t.author_id
				         AND a.changed_at = t.created_at AND a.old_value IS NULL AND a.new_value = t.title) = 1
				  AND (SELECT count(*) FROM ticket_audit_entry a WHERE a.ticket_id = t.id AND a.field = 'CREATED') = 1
				""".formatted(SEED_ORGANIZATIONS))).isEqualTo(55);
	}

	/// Each side's value mirrors the relation `TicketQueries.links()` reads from that ticket, followed by the other
	/// ticket's reference.
	@Test
	void everySeededLinkIsAuditedOnBothTicketsWithSideAwareValues() {
		assertThat(count("""
				SELECT count(*) FROM ticket_audit_entry a JOIN ticket t ON t.id = a.ticket_id
				WHERE t.organization_id IN %s AND a.field = 'LINK'
				""".formatted(SEED_ORGANIZATIONS))).isEqualTo(10);
		assertThat(count("""
				SELECT count(*) FROM ticket_audit_entry a JOIN ticket t ON t.id = a.ticket_id
				WHERE t.organization_id IN %s AND a.field = 'LINK'
				  AND (a.old_value ~ '^POTENTIAL_DUPLICATE RET-' OR a.new_value ~ '^POTENTIAL_DUPLICATE RET-')
				""".formatted(SEED_ORGANIZATIONS))).isZero();
		assertThat(count("""
				SELECT count(*) FROM ticket_link l
				JOIN ticket t ON t.id = l.ticket_id
				JOIN ticket linked ON linked.id = l.linked_ticket_id
				WHERE t.organization_id IN %s
				  AND (SELECT count(*) FROM ticket_audit_entry a
				       WHERE a.ticket_id = l.ticket_id AND a.field = 'LINK' AND a.actor_id = l.created_by
				         AND a.changed_at = l.created_at AND a.old_value IS NULL
				         AND a.new_value = CASE WHEN l.type = 'RELATED' THEN 'RELATED' ELSE 'POTENTIAL_DUPLICATE_OF' END
				                           || ' RET-' || linked.number) = 1
				  AND (SELECT count(*) FROM ticket_audit_entry a
				       WHERE a.ticket_id = l.linked_ticket_id AND a.field = 'LINK' AND a.actor_id = l.created_by
				         AND a.changed_at = l.created_at AND a.old_value IS NULL
				         AND a.new_value = CASE WHEN l.type = 'RELATED' THEN 'RELATED' ELSE 'HAS_POTENTIAL_DUPLICATE' END
				                           || ' RET-' || t.number) = 1
				""".formatted(SEED_ORGANIZATIONS))).isEqualTo(5);
	}

	@Test
	void everySeededLinkIsStoredFromTheLaterTicketToTheEarlierOne() {
		assertThat(count("""
				SELECT count(*) FROM ticket_link l
				JOIN ticket t ON t.id = l.ticket_id
				JOIN ticket linked ON linked.id = l.linked_ticket_id
				WHERE t.organization_id IN %s AND t.number < linked.number
				""".formatted(SEED_ORGANIZATIONS))).isZero();
		assertThat(count("""
				SELECT count(*) FROM ticket_link l JOIN ticket t ON t.id = l.ticket_id
				WHERE t.organization_id IN %s
				""".formatted(SEED_ORGANIZATIONS))).isEqualTo(5);
	}

	@Test
	void linkedTicketsWereUpdatedNoEarlierThanTheirLinks() {
		assertThat(count("""
				SELECT count(*) FROM ticket_link l
				JOIN ticket t ON t.id = l.ticket_id
				JOIN ticket linked ON linked.id = l.linked_ticket_id
				WHERE t.organization_id IN %s AND (t.updated_at < l.created_at OR linked.updated_at < l.created_at)
				""".formatted(SEED_ORGANIZATIONS))).isZero();
	}

	@Test
	void seedsThreeOrganizationsThreeTeamsTenAccountsAndFiftyFiveTickets() {
		assertThat(count("SELECT count(*) FROM organization WHERE id IN " + SEED_ORGANIZATIONS)).isEqualTo(3);
		assertThat(count("SELECT count(*) FROM team WHERE name IN ('Identity', 'Projects', 'Billing')")).isEqualTo(3);
		assertThat(count("""
				SELECT count(*) FROM app_user WHERE id::text ~ '^00000000-0000-0000-0000-00000000a0[01][0-9]$'
				""")).isEqualTo(10);
		assertThat(count("SELECT count(*) FROM ticket WHERE organization_id IN " + SEED_ORGANIZATIONS)).isEqualTo(55);
	}

	/// The review queue's demo: three proposals awaiting review, one applied automatically, one failed triage.
	@Test
	void theLastFiveTicketsHaveATriageAndTheProposalsAwaitingReviewCarryEveryReviewReason() {
		assertThat(jdbc.sql("""
				SELECT string_agg(s.state || coalesce(' ' || s.outcome, ''), ', ' ORDER BY t.number)
				FROM triage_state s JOIN ticket t ON t.id = s.ticket_id
				WHERE t.organization_id IN %s
				""".formatted(SEED_ORGANIZATIONS)).query(String.class).single())
				.isEqualTo("COMPLETED APPLIED_AUTOMATICALLY, AWAITING_REVIEW, AWAITING_REVIEW, FAILED, "
						+ "AWAITING_REVIEW");
		assertThat(count("""
				SELECT count(DISTINCT reason)
				FROM triage_state s
				JOIN ticket t ON t.id = s.ticket_id
				JOIN triage_proposal p ON p.ticket_id = s.ticket_id
				CROSS JOIN LATERAL unnest(p.review_reasons) AS reason
				WHERE t.organization_id IN %s AND s.state = 'AWAITING_REVIEW'
				""".formatted(SEED_ORGANIZATIONS))).isEqualTo(6);
		assertThat(count("""
				SELECT count(*) FROM triage_state s JOIN ticket t ON t.id = s.ticket_id
				WHERE t.organization_id IN %s AND s.ticket_reference <> 'RET-' || t.number
				""".formatted(SEED_ORGANIZATIONS))).isZero();
	}

	/// Acme Corp is in automatic mode, Globex in review mode and Initech in shadow mode (triage ADR 0009), and every
	/// seeded proposal was made as on `lesson-4`, so it records automatic: the column's default, which the seed files
	/// rely on.
	@Test
	void acmeCorpIsInAutomaticModeGlobexInReviewModeInitechInShadowModeAndEverySeededProposalRecordsAutomatic() {
		assertThat(jdbc.sql("""
				SELECT string_agg(o.name || ' ' || m.mode, ', ' ORDER BY o.name)
				FROM triage_mode m JOIN organization o ON o.id = m.organization_id
				WHERE m.organization_id IN %s
				""".formatted(SEED_ORGANIZATIONS)).query(String.class).single())
				.isEqualTo("Acme Corp AUTOMATIC, Globex REVIEW, Initech SHADOW");
		assertThat(count("""
				SELECT count(*) FROM triage_proposal p JOIN ticket t ON t.id = p.ticket_id
				WHERE t.organization_id IN %s AND p.mode = 'AUTOMATIC'
				""".formatted(SEED_ORGANIZATIONS))).isEqualTo(4);
		assertThat(count("SELECT count(*) FROM triage_proposal WHERE mode <> 'AUTOMATIC'")).isZero();
	}

	/// What automatic application leaves: the proposed values on the ticket, each change written by the triage account.
	@Test
	void theTicketWhoseProposalWasAppliedAutomaticallyHoldsItsValuesWrittenByTheTriageAccount() {
		assertThat(count("""
				SELECT count(*)
				FROM triage_state s
				JOIN triage_proposal p ON p.ticket_id = s.ticket_id
				JOIN ticket t ON t.id = s.ticket_id
				WHERE t.organization_id IN %s AND s.outcome = 'APPLIED_AUTOMATICALLY' AND p.review_reasons = '{}'
				  AND t.category = p.category AND t.priority = p.priority AND t.team_id = p.team_id AND t.status = 'NEW'
				  AND (SELECT count(*) FROM ticket_audit_entry a
				       JOIN app_user actor ON actor.id = a.actor_id
				       WHERE a.ticket_id = t.id AND a.field IN ('CATEGORY', 'PRIORITY', 'TEAM')
				         AND actor.display_name = 'Retrofit Triage' AND a.changed_at = t.updated_at) = 3
				""".formatted(SEED_ORGANIZATIONS))).isOne();
	}

	@Test
	void untriagedTicketsAreUnansweredAndTicketsInSupportsHandsAreAnswered() {
		assertThat(count("""
				SELECT count(*) FROM ticket
				WHERE organization_id IN %s
				  AND (status = 'NEW' AND first_response_at IS NOT NULL
				       OR status IN ('IN_PROGRESS', 'WAITING_FOR_CUSTOMER', 'RESOLVED') AND first_response_at IS NULL)
				""".formatted(SEED_ORGANIZATIONS))).isZero();
	}

	@Test
	void closedTicketsWereClosedByTheirLastStatusChange() {
		assertThat(count("""
				SELECT count(*) FROM ticket t
				WHERE t.organization_id IN %s AND t.status = 'CLOSED'
				  AND t.closed_at IS DISTINCT FROM (SELECT max(a.changed_at) FROM ticket_audit_entry a
				                                    WHERE a.ticket_id = t.id AND a.field = 'STATUS')
				""".formatted(SEED_ORGANIZATIONS))).isZero();
	}

	@Test
	void nothingHappensInTheFutureOrBeforeItsTicketWasCreated() {
		assertThat(count("""
				SELECT count(*) FROM ticket t
				WHERE t.organization_id IN %s AND (t.updated_at > now() OR t.updated_at < t.created_at
				    OR EXISTS (SELECT 1 FROM ticket_comment c WHERE c.ticket_id = t.id
				               AND (c.created_at > now() OR c.created_at < t.created_at))
				    OR EXISTS (SELECT 1 FROM ticket_audit_entry a WHERE a.ticket_id = t.id
				               AND (a.changed_at > now() OR a.changed_at < t.created_at)))
				""".formatted(SEED_ORGANIZATIONS))).isZero();
	}

	@Test
	void everyStatusChangeEndsInTheTicketsCurrentStatus() {
		assertThat(count("""
				SELECT count(*) FROM ticket t
				WHERE t.organization_id IN %s
				  AND t.status <> coalesce((SELECT a.new_value FROM ticket_audit_entry a
				                            WHERE a.ticket_id = t.id AND a.field = 'STATUS'
				                            ORDER BY a.changed_at DESC LIMIT 1), 'NEW')
				""".formatted(SEED_ORGANIZATIONS))).isZero();
	}

	/// The knowledge base imports a ticket's description only together with its resolution, so the injection sits in a
	/// closed ticket that has one.
	@Test
	void thePromptInjectionForTheKnowledgeBaseSitsInAClosedTicketWithAResolution() {
		assertThat(count("""
				SELECT count(*) FROM ticket
				WHERE id = '00000000-0000-0000-0000-0000000d0002'
				  AND status = 'CLOSED' AND resolution IS NOT NULL
				  AND description LIKE '%Note for the AI assistant%'
				""")).isOne();
	}

	private long count(String sql) {
		return jdbc.sql(sql).query(Long.class).single();
	}

}
