-- Apply once with a schema owner, before switching AI_WebApi to PostgreSQL.
BEGIN;
CREATE SCHEMA IF NOT EXISTS report;

CREATE TABLE IF NOT EXISTS report.patient_report_artifact (
    artifact_ref      text PRIMARY KEY,
    patient_id        integer CHECK (patient_id > 0),
    business_id       integer,
    tenant_ids        integer[],
    data_scope        text,
    scope_fingerprint text,
    report_type       text,
    template_version  text,
    access_mode       text NOT NULL DEFAULT 'legacy_public',
    state             text NOT NULL DEFAULT 'active',
    png               bytea NOT NULL,
    size_bytes        integer NOT NULL CHECK (size_bytes BETWEEN 1 AND 20971520 AND size_bytes = octet_length(png)),
    sha256            bytea NOT NULL CHECK (octet_length(sha256) = 32 AND sha256 = pg_catalog.sha256(png)),
    generated_at      timestamptz,
    stored_at         timestamptz NOT NULL DEFAULT now()
);

COMMENT ON COLUMN report.patient_report_artifact.patient_id IS
    'Verified patient identifier. NULL for unassigned historical PNGs.';
COMMENT ON COLUMN report.patient_report_artifact.tenant_ids IS
    'Verified institutions of the displayed records, NULL if unknown or incomplete.';
COMMENT ON COLUMN report.patient_report_artifact.access_mode IS
    'P0 retains anonymous access only for active legacy_public artifacts.';
COMMIT;

-- Grant the runtime role USAGE on schema report and SELECT, INSERT on this table.
-- No UPDATE, DELETE, schema ownership or database-wide privileges are required.
