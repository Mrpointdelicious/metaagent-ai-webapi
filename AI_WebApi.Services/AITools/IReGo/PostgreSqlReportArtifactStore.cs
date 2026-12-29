using System.Security.Cryptography;
using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.AITools;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace AI_WebApi.Services.AITools.IReGo;

/// <summary>Immutable patient PNGs. Only a confirmed database miss may read the old volume.</summary>
public sealed class PostgreSqlReportArtifactStore : SignedReportArtifactStore
{
    private readonly string _connectionString;
    private readonly FileSystemIReGoReportArtifactStore _legacy;
    public override string StorageMode => "postgresql";

    public PostgreSqlReportArtifactStore(IOptions<IReGoToolOptions> options, string? connectionString)
        : base(options)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("PostgreSQL report storage requires ConnectionStrings:PatientReports.");
        _connectionString = connectionString;
        _legacy = new FileSystemIReGoReportArtifactStore(options);
    }

    // ExecuteScalar returns null for no row and DBNull for a row that must not be served.
    private NpgsqlCommand ReadCommand(NpgsqlConnection connection, string reference)
    {
        var command = new NpgsqlCommand(@"
            SELECT CASE WHEN access_mode = 'legacy_public' AND state = 'active'
                         AND size_bytes <= @limit THEN png END
              FROM report.patient_report_artifact WHERE artifact_ref = @ref", connection);
        command.Parameters.AddWithValue("ref", reference);
        command.Parameters.AddWithValue("limit", MaxImageBytes);
        return command;
    }

    private byte[]? ResolveRead(string reference, object? result) =>
        result == null && _legacy.TryGet(reference, out var file) ? file : result as byte[];

    public override async Task<byte[]?> ReadAsync(string artifactRef, CancellationToken ct)
    {
        if (!IsValidArtifactRef(artifactRef)) return null;
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = ReadCommand(connection, artifactRef);
        return ResolveRead(artifactRef, await command.ExecuteScalarAsync(ct));
    }

    // The original signed v1 URL resolver uses the synchronous store contract.
    public override bool TryGet(string artifactRef, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        if (!IsValidArtifactRef(artifactRef)) return false;
        using var connection = new NpgsqlConnection(_connectionString);
        connection.Open();
        using var command = ReadCommand(connection, artifactRef);
        bytes = ResolveRead(artifactRef, command.ExecuteScalar()) ?? Array.Empty<byte>();
        return bytes.Length > 0;
    }

    public override async Task<bool> TryReuseAsync(string artifactRef, PatientReportMetadata metadata, CancellationToken ct)
    {
        if (!IsValidArtifactRef(artifactRef)) return false;
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        if (await CheckExistingAsync(connection, artifactRef, metadata, ct)) return true;
        if (!_legacy.TryGet(artifactRef, out var original)) return false;

        // Generation may reuse a file missed by the offline import. Preserve the exact
        // bytes and unknown provenance. Ordinary history reads never write to the DB.
        var hash = SHA256.HashData(original);
        await using var command = new NpgsqlCommand(@"
            INSERT INTO report.patient_report_artifact (artifact_ref, png, size_bytes, sha256)
            VALUES (@ref, @png, @size, @hash) ON CONFLICT (artifact_ref) DO NOTHING", connection);
        command.Parameters.AddWithValue("ref", artifactRef);
        command.Parameters.AddWithValue("png", original);
        command.Parameters.AddWithValue("size", original.Length);
        command.Parameters.AddWithValue("hash", hash);
        return await command.ExecuteNonQueryAsync(ct) == 1 ||
               await CheckExistingAsync(connection, artifactRef, metadata, ct, hash);
    }

    // Check only metadata on a cache hit. An imported public PNG without a verified
    // owner stays unassigned, even if a later generation produces the same ref.
    private async Task<bool> CheckExistingAsync(
        NpgsqlConnection connection, string reference, PatientReportMetadata metadata, CancellationToken ct,
        byte[]? expectedHash = null)
    {
        await using var command = new NpgsqlCommand(@"
            SELECT access_mode = 'legacy_public' AND state = 'active' AND size_bytes <= @limit
               AND (@expected IS NULL OR sha256 = @expected)
               AND (patient_id IS NULL OR (
                   patient_id = @patient AND report_type = @type AND template_version = @version
                   AND data_scope IS NOT DISTINCT FROM @scope
                   AND scope_fingerprint IS NOT DISTINCT FROM @fingerprint
                   AND tenant_ids IS NOT DISTINCT FROM @tenants
                   AND (data_scope IS DISTINCT FROM 'current_tenant' OR business_id = @business)))
              FROM report.patient_report_artifact WHERE artifact_ref = @ref", connection);
        BindMetadata(command, reference, metadata);
        command.Parameters.AddWithValue("expected", NpgsqlDbType.Bytea, (object?)expectedHash ?? DBNull.Value);
        command.Parameters.AddWithValue("limit", MaxImageBytes);
        var result = await command.ExecuteScalarAsync(ct);
        if (result == null) return false;
        if (result is not true)
            throw new InvalidOperationException("Existing report is unavailable or has conflicting metadata.");
        return true;
    }

    public override async Task StoreAsync(
        string artifactRef, byte[] bytes, PatientReportMetadata metadata, CancellationToken ct)
    {
        ValidateWrite(artifactRef, bytes);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand(@"
            INSERT INTO report.patient_report_artifact
                (artifact_ref, patient_id, business_id, tenant_ids, data_scope, scope_fingerprint,
                 report_type, template_version, access_mode, state, png, size_bytes, sha256, generated_at)
            VALUES (@ref, @patient, @business, @tenants, @scope, @fingerprint,
                    @type, @version, 'legacy_public', 'active', @png, @size, @hash, now())
            ON CONFLICT (artifact_ref) DO NOTHING", connection);
        BindMetadata(command, artifactRef, metadata);
        command.Parameters.AddWithValue("png", bytes);
        command.Parameters.AddWithValue("size", bytes.Length);
        command.Parameters.AddWithValue("hash", SHA256.HashData(bytes));
        if (await command.ExecuteNonQueryAsync(ct) == 0 &&
            !await CheckExistingAsync(connection, artifactRef, metadata, ct))
            throw new InvalidOperationException("Concurrent report insert could not be verified.");
    }

    private static void BindMetadata(NpgsqlCommand command, string reference, PatientReportMetadata metadata)
    {
        var args = command.Parameters;
        args.AddWithValue("ref", reference);
        args.AddWithValue("patient", metadata.PatientId);
        args.AddWithValue("business", NpgsqlDbType.Integer, (object?)metadata.BusinessId ?? DBNull.Value);
        args.AddWithValue("tenants", NpgsqlDbType.Array | NpgsqlDbType.Integer, (object?)metadata.TenantIds ?? DBNull.Value);
        args.AddWithValue("scope", NpgsqlDbType.Text, (object?)metadata.DataScope ?? DBNull.Value);
        args.AddWithValue("fingerprint", NpgsqlDbType.Text, (object?)metadata.ScopeFingerprint ?? DBNull.Value);
        args.AddWithValue("type", metadata.ReportType);
        args.AddWithValue("version", metadata.TemplateVersion);
    }
}
