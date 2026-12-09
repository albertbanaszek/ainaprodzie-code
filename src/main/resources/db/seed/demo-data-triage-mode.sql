-- The triage modes of the demo organizations (triage ADR 0009): Acme Corp in automatic mode and Globex in review
-- mode. Initech's mode is stored by demo-data-triage-shadow.sql. The reset script seeds this file after the
-- organizations, because deleting them takes their modes along.
-- Avoid semicolons inside string literals: Liquibase splits this file on them.

INSERT INTO triage_mode (organization_id, mode, created_at, updated_at)
VALUES ('00000000-0000-0000-0000-0000000b0001', 'AUTOMATIC', now(), now()),
       ('00000000-0000-0000-0000-0000000b0002', 'REVIEW', now(), now());
