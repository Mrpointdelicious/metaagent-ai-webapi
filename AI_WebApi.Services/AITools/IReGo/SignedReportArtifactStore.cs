using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.AITools;
using AI_WebApi.Model.DTOs.AITools;
using Microsoft.Extensions.Options;

namespace AI_WebApi.Services.AITools.IReGo;

/// <summary>One stable reference and signed-token format for both durable backends.</summary>
public abstract class SignedReportArtifactStore : IIReGoReportArtifactStore
{
    private const string TokenVersion = "v1";
    private const int SignatureBytes = 16;

    private readonly byte[] _key;
    protected readonly int MaxImageBytes;

    protected SignedReportArtifactStore(IOptions<IReGoToolOptions> options)
    {
        var configured = options.Value.ReportImage;
        _key = Encoding.UTF8.GetBytes(
            configured.SigningKey?.Trim() ?? string.Empty);
        MaxImageBytes = Math.Clamp(
            configured.MaxImageBytes,
            256 * 1024,
            20 * 1024 * 1024);
    }

    public bool IsConfigured => _key.Length >= 32;
    public abstract string StorageMode { get; }
    public abstract bool TryGet(string artifactRef, out byte[] bytes);
    public virtual Task<byte[]?> ReadAsync(string artifactRef, CancellationToken ct) =>
        Task.FromResult(TryGet(artifactRef, out var bytes) ? bytes : null);
    public virtual Task<bool> TryReuseAsync(string artifactRef, PatientReportMetadata metadata, CancellationToken ct) =>
        Task.FromResult(TryGet(artifactRef, out _));
    public abstract Task StoreAsync(string artifactRef, byte[] bytes, PatientReportMetadata metadata, CancellationToken ct);

    protected void ValidateWrite(string artifactRef, byte[] bytes)
    {
        EnsureConfigured();
        if (!IsValidArtifactRef(artifactRef))
        {
            throw new InvalidOperationException("Invalid IREGO artifact reference.");
        }

        if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
        {
            throw new InvalidOperationException(
                "Rendered report image exceeds the configured durable storage limit.");
        }
    }

    public string CreateArtifactRef(
        string patientRef,
        string sessionRef,
        string sourceSnapshot,
        string templateVersion)
    {
        EnsureConfigured();
        return IReGoArtifactReference.Create(
            _key,
            patientRef,
            sessionRef,
            sourceSnapshot,
            templateVersion);
    }

    public string IssueAccessToken(string artifactRef, DateTimeOffset expiresAt)
    {
        EnsureConfigured();
        if (!IsValidArtifactRef(artifactRef))
        {
            throw new InvalidOperationException("Invalid IREGO artifact reference.");
        }

        var payload = string.Join(
            "|",
            artifactRef,
            expiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        return string.Join(
            ".",
            TokenVersion,
            Base64Url(Encoding.UTF8.GetBytes(payload)),
            Base64Url(Sign(payload)));
    }

    public ReportImageAccessResult Resolve(string token)
    {
        if (!TryReadToken(token, out var artifactRef, out var expiresAt))
        {
            return Result(ReportImageAccessStatus.Invalid);
        }

        if (DateTimeOffset.UtcNow >= expiresAt)
        {
            return Result(ReportImageAccessStatus.Expired, artifactRef);
        }

        return ResolveArtifact(artifactRef);
    }

    public ReportImageAccessResult ResolveArtifact(string artifactRef)
    {
        if (!IsConfigured || !IsValidArtifactRef(artifactRef))
        {
            return Result(ReportImageAccessStatus.Invalid);
        }

        return TryGet(artifactRef, out var bytes)
            ? new ReportImageAccessResult
            {
                Status = ReportImageAccessStatus.Available,
                ArtifactRef = artifactRef,
                Bytes = bytes
            }
            : Result(ReportImageAccessStatus.Missing, artifactRef);
    }

    private bool TryReadToken(
        string token,
        out string artifactRef,
        out DateTimeOffset expiresAt)
    {
        artifactRef = string.Empty;
        expiresAt = DateTimeOffset.MinValue;
        if (!IsConfigured || string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var parts = token.Split('.');
        if (parts.Length != 3 || parts[0] != TokenVersion)
        {
            return false;
        }

        byte[] payloadBytes;
        byte[] suppliedSignature;
        try
        {
            payloadBytes = FromBase64Url(parts[1]);
            suppliedSignature = FromBase64Url(parts[2]);
        }
        catch (FormatException)
        {
            return false;
        }

        var payload = Encoding.UTF8.GetString(payloadBytes);
        var expectedSignature = Sign(payload);
        if (suppliedSignature.Length != expectedSignature.Length ||
            !CryptographicOperations.FixedTimeEquals(
                suppliedSignature,
                expectedSignature))
        {
            return false;
        }

        var payloadParts = payload.Split('|');
        if (payloadParts.Length != 2 ||
            !IsValidArtifactRef(payloadParts[0]) ||
            !long.TryParse(
                payloadParts[1],
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var expirySeconds))
        {
            return false;
        }

        try
        {
            artifactRef = payloadParts[0];
            expiresAt = DateTimeOffset.FromUnixTimeSeconds(expirySeconds);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            artifactRef = string.Empty;
            expiresAt = DateTimeOffset.MinValue;
            return false;
        }
    }

    private byte[] Sign(string payload)
    {
        using var hmac = new HMACSHA256(_key);
        return hmac.ComputeHash(Encoding.UTF8.GetBytes(payload))
            .AsSpan(0, SignatureBytes)
            .ToArray();
    }

    private void EnsureConfigured()
    {
        if (!IsConfigured)
        {
            throw new InvalidOperationException(
                "IREGO report image signing key is not configured.");
        }
    }

    protected static bool IsValidArtifactRef(string artifactRef) =>
        IReGoArtifactReference.IsValid(artifactRef);

    private static ReportImageAccessResult Result(
        ReportImageAccessStatus status,
        string artifactRef = "") =>
        new() { Status = status, ArtifactRef = artifactRef };

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        return Convert.FromBase64String(padded);
    }
}
