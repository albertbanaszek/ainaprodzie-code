-- Initech's triage mode (triage ADR 0009 and 0010): shadow, so its new tickets are analysed and nothing of the
-- proposal is applied or shown. It is also the mode an organization without one is in, stored so the demo data shows
-- every mode it sets. The reset script seeds this file after the organizations, because deleting them takes their
-- modes along.
-- Avoid semicolons inside string literals: Liquibase splits this file on them.

INSERT INTO triage_mode (organization_id, mode, created_at, updated_at)
VALUES ('00000000-0000-0000-0000-0000000b0003', 'SHADOW', now(), now());
