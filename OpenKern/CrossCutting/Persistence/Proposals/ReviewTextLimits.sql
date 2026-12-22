-- Review only. Run with psql -X -f against a restored copy of the current schema.
-- The only generated SQL executed here is a SELECT. Set -v show_ddl=1 to print the draft DDL.
\set ON_ERROR_STOP on
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SET LOCAL search_path = pg_catalog;
SET LOCAL lock_timeout = '2s';

-- One source for the preflight, forward constraints, validation and rollback.
WITH proposals(table_name, limits) AS (
    VALUES
        ('actor_evidence', '{"issuer":256,"subject":256}'),
        ('document_read_grants', '{"issuer":256,"subject":256}'),
        ('workspace_role_assignments', '{"issuer":256,"subject":256,"role_id":128}'),
        ('workspace_history', '{"action":64,"actor_issuer":256,"actor_subject":256,
            "document_number":83,"field_id":128,"role_id":128,"target_issuer":256,
            "target_subject":256,"type_id":128}'),
        ('document_archives', '{"state":128,"state_label":512}'),
        ('document_history', '{"action":64,"actor_issuer":256,"actor_subject":256,
            "from_state":128,"to_state":128,"transaction_id":128}'),
        ('document_numbers', '{"number":83,"prefix":64,"type_id":128}'),
        ('documents', '{"number":83,"state":128,"type_id":128}'),
        ('deleted_documents', '{"number":83,"type_id":128}'),
        ('document_receipts', '{"issuer":256,"subject":256}'),
        ('document_unique_values', '{"type_id":128}'),
        ('field_purge_requests', '{"executed_by_issuer":256,"executed_by_subject":256,
            "field_id":128,"requested_by_issuer":256,"requested_by_subject":256,"type_id":128}'),
        ('transition_checks', '{"destination":256}'),
        ('workspace_destination_bindings', '{"name":256,"target_profile":256}'),
        ('revision_notifications', '{"destination":256}'),
        ('transition_attempts', '{"cancelled_by_issuer":256,"cancelled_by_subject":256,
            "issuer":256,"subject":256,"reason":4096,"source_state":128,"target_state":128,
            "status":32,"transaction_id":128,"type_id":128}'),
        ('retired_fields', '{"type_id":128,"field_id":128,"label":512,
            "on_target_delete":16,"target_type":128}'),
        ('workspaces', '{"creator_issuer":256,"creator_subject":256}')
), fields AS (
    SELECT table_name, key AS col, value::integer AS cap
    FROM proposals CROSS JOIN LATERAL jsonb_each_text(limits::jsonb)
), tables AS (
    -- Aggregate the lengths together so each table needs only one scan, even for empty tables.
    SELECT table_name, 'ck_' || table_name || '_text_lengths' AS constraint_name,
        string_agg(format('max(char_length(%1$I)) AS %2$I, count(*) FILTER (WHERE char_length(%1$I) > %3$s) AS %4$I',
            col, 'max_' || col, cap, 'over_' || col), ', ' ORDER BY col) AS stats,
        string_agg(format('(%L, %s, %I, %I)', col, cap, 'max_' || col, 'over_' || col),
            ', ' ORDER BY col) AS results,
        string_agg(format('char_length(%I) <= %s', col, cap), ' AND ' ORDER BY col) AS checks
    FROM fields GROUP BY table_name
)
SELECT
    string_agg(format('SELECT %L AS table_name, result.* FROM (SELECT %s FROM public.%I) AS stats
        CROSS JOIN LATERAL (VALUES %s) AS result(column_name, proposed, longest, over_limit)',
        table_name, stats, table_name, results), E'\nUNION ALL\n' ORDER BY table_name)
        || ' ORDER BY over_limit DESC, table_name, column_name' AS audit,
    string_agg(format('ALTER TABLE public.%I ADD CONSTRAINT %I CHECK (%s) NOT VALID;',
        table_name, constraint_name, checks), E'\n' ORDER BY table_name) AS add_checks,
    string_agg(format('ALTER TABLE public.%I VALIDATE CONSTRAINT %I;',
        table_name, constraint_name), E'\n' ORDER BY table_name) AS validate_checks,
    string_agg(format('ALTER TABLE public.%I DROP CONSTRAINT %I;',
        table_name, constraint_name), E'\n' ORDER BY table_name DESC) AS drop_checks
FROM tables
\gset

SELECT :'audit'
\gexec
COMMIT;

\if :{?show_ddl}
    \echo -- Proposed Up, after application validation is deployed
    \echo :add_checks
    \echo -- Validate after the first phase commits
    \echo :validate_checks
    \echo -- Proposed Down
    \echo :drop_checks
\endif
