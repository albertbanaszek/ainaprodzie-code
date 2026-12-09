package app.retrofit.triage;

import java.sql.Timestamp;
import java.sql.Types;
import java.time.Instant;
import java.util.Map;
import java.util.UUID;
import java.util.stream.Collectors;

import org.jspecify.annotations.Nullable;
import org.springframework.jdbc.core.simple.JdbcClient;
import org.springframework.stereotype.Repository;
import org.springframework.transaction.annotation.Propagation;
import org.springframework.transaction.annotation.Transactional;

import app.retrofit.ticket.NamedRef;

/// The triage mode of each organization, the ceiling over all of them, and the history of their changes (triage
/// ADR 0009). [#applying] is the one place that answers which mode applies to an organization now, the lower of its own
/// mode and the ceiling: the worker's decision reads it where it stores a proposal. The worker's claim asks the same
/// question in SQL, through [#NOT_STOPPED].
@Repository
class TriageModes {

	/// The mode of an organization nobody has set: a new customer is never automated by default (triage ADR 0009).
	static final TriageMode UNSET = TriageMode.SHADOW;

	/// The ceiling when nobody has set one.
	static final TriageMode DEFAULT_CEILING = TriageMode.AUTOMATIC;

	/// A condition of the worker's claim on a triage state joined with its ticket `t`: the applying mode of the ticket's
	/// organization is above stopped. It is [#applying] for the one question the claim asks, and stopped is the lowest
	/// value, so the ceiling or the organization's own mode being stopped is all there is to read. It relies on
	/// [#UNSET] not being stopped.
	static final String NOT_STOPPED = """
			NOT EXISTS (SELECT 1 FROM triage_ceiling WHERE mode = 'STOPPED')
			AND NOT EXISTS (SELECT 1 FROM triage_mode WHERE organization_id = t.organization_id AND mode = 'STOPPED')
			""";

	private final JdbcClient jdbc;

	TriageModes(JdbcClient jdbc) {
		this.jdbc = jdbc;
	}

	/// The mode that applies to the organization now: the lower of its own mode and the ceiling. It is read from the
	/// database inside the transaction that decides what a proposal does, so a change made during the analysis counts.
	@Transactional(propagation = Propagation.MANDATORY)
	TriageMode applying(UUID organizationId) {
		var own = jdbc.sql("SELECT mode FROM triage_mode WHERE organization_id = :organizationId")
				.param("organizationId", organizationId)
				.query((rs, rowNum) -> TriageMode.valueOf(rs.getString("mode")))
				.optional()
				.orElse(UNSET);
		return applying(own, ceiling());
	}

	/// The lower of an organization's own mode and the ceiling: the ladder is declared from the lowest value up.
	static TriageMode applying(TriageMode own, TriageMode ceiling) {
		return own.compareTo(ceiling) <= 0 ? own : ceiling;
	}

	/// The ceiling over every organization's mode.
	@Transactional(readOnly = true)
	TriageMode ceiling() {
		return jdbc.sql("SELECT mode FROM triage_ceiling")
				.query((rs, rowNum) -> TriageMode.valueOf(rs.getString("mode")))
				.optional()
				.orElse(DEFAULT_CEILING);
	}

	/// The stored mode of each organization that has one.
	@Transactional(readOnly = true)
	Map<UUID, TriageMode> stored() {
		record Row(UUID organizationId, TriageMode mode) {
		}
		return jdbc.sql("SELECT organization_id, mode FROM triage_mode")
				.query((rs, rowNum) -> new Row(rs.getObject("organization_id", UUID.class),
						TriageMode.valueOf(rs.getString("mode"))))
				.stream()
				.collect(Collectors.toMap(Row::organizationId, Row::mode));
	}

	/// Stores `mode` for the organization and, when it differs from the mode that applied, adds the change to the
	/// history. The last write wins. The organization's row is locked from the read of the mode before to the end of
	/// the transaction, so two changes follow each other and the second one's `before` is the first one's `after`.
	@Transactional(propagation = Propagation.MANDATORY)
	void change(UUID organizationId, UUID changedBy, TriageMode mode, Instant now) {
		jdbc.sql("""
				INSERT INTO triage_mode (organization_id, mode, created_at, updated_at)
				VALUES (:organizationId, :unset, :now, :now)
				ON CONFLICT (organization_id) DO NOTHING
				""")
				.param("organizationId", organizationId)
				.param("unset", UNSET.name())
				.param("now", Timestamp.from(now))
				.update();
		var before = jdbc.sql("SELECT mode FROM triage_mode WHERE organization_id = :organizationId FOR UPDATE")
				.param("organizationId", organizationId)
				.query((rs, rowNum) -> TriageMode.valueOf(rs.getString("mode")))
				.single();
		if (before == mode) {
			return;
		}
		jdbc.sql("UPDATE triage_mode SET mode = :mode, updated_at = :now WHERE organization_id = :organizationId")
				.param("mode", mode.name())
				.param("now", Timestamp.from(now))
				.param("organizationId", organizationId)
				.update();
		addToHistory(organizationId, changedBy, before, mode, now);
	}

	/// Sets the ceiling and, when it differs from the one that applied, adds the change to the history, with no
	/// organization. Locked and ordered like [#change].
	@Transactional(propagation = Propagation.MANDATORY)
	void changeCeiling(UUID changedBy, TriageMode mode, Instant now) {
		jdbc.sql("""
				INSERT INTO triage_ceiling (mode, created_at, updated_at) VALUES (:default, :now, :now)
				ON CONFLICT (singleton) DO NOTHING
				""")
				.param("default", DEFAULT_CEILING.name())
				.param("now", Timestamp.from(now))
				.update();
		var before = jdbc.sql("SELECT mode FROM triage_ceiling FOR UPDATE")
				.query((rs, rowNum) -> TriageMode.valueOf(rs.getString("mode")))
				.single();
		if (before == mode) {
			return;
		}
		jdbc.sql("UPDATE triage_ceiling SET mode = :mode, updated_at = :now")
				.param("mode", mode.name())
				.param("now", Timestamp.from(now))
				.update();
		addToHistory(null, changedBy, before, mode, now);
	}

	private void addToHistory(@Nullable UUID organizationId, UUID changedBy, TriageMode before, TriageMode after,
			Instant now) {
		jdbc.sql("""
				INSERT INTO triage_mode_change (id, organization_id, changed_by, changed_at, mode_before, mode_after)
				VALUES (:id, :organizationId, :changedBy, :now, :before, :after)
				""")
				.param("id", UUID.randomUUID())
				.param("organizationId", organizationId, Types.OTHER)
				.param("changedBy", changedBy)
				.param("now", Timestamp.from(now))
				.param("before", before.name())
				.param("after", after.name())
				.update();
	}

	/// One page of the history, the latest change first.
	@Transactional(readOnly = true)
	TriageModeChanges changes(int page, int size) {
		var items = jdbc.sql("""
				SELECT c.organization_id, organization.name AS organization_name, c.changed_by,
				       author.display_name AS changed_by_name, c.changed_at, c.mode_before, c.mode_after
				FROM triage_mode_change c
				LEFT JOIN organization ON organization.id = c.organization_id
				JOIN app_user author ON author.id = c.changed_by
				ORDER BY c.changed_at DESC, c.id
				LIMIT :limit OFFSET :offset
				""")
				.param("limit", size)
				.param("offset", (long) page * size)
				.query((rs, rowNum) -> new TriageModeChanges.Change(
						rs.getObject("organization_id", UUID.class) == null ? null
								: new NamedRef(rs.getObject("organization_id", UUID.class),
										rs.getString("organization_name")),
						new NamedRef(rs.getObject("changed_by", UUID.class), rs.getString("changed_by_name")),
						rs.getTimestamp("changed_at").toInstant(), TriageMode.valueOf(rs.getString("mode_before")),
						TriageMode.valueOf(rs.getString("mode_after"))))
				.list();
		return new TriageModeChanges(items,
				jdbc.sql("SELECT count(*) FROM triage_mode_change").query(Long.class).single());
	}

}
