using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.AITools;
using Microsoft.Extensions.Options;

namespace AI_WebApi.Services.AITools.IReGo;

public sealed class FileSystemIReGoReportArtifactStore : SignedReportArtifactStore
{
    private readonly string _rootPath;
    public override string StorageMode => "durable_filesystem";

    public FileSystemIReGoReportArtifactStore(IOptions<IReGoToolOptions> options) : base(options)
    {
        var configured = options.Value.ReportImage;
        var configuredPath = string.IsNullOrWhiteSpace(configured.StoragePath)
            ? "data/patient-reports"
            : configured.StoragePath.Trim();
        _rootPath = Path.GetFullPath(configuredPath, AppContext.BaseDirectory);
    }

    public override bool TryGet(string artifactRef, out byte[] bytes)
    {
        if (!IsValidArtifactRef(artifactRef))
        {
            bytes = Array.Empty<byte>();
            return false;
        }

        var path = ArtifactPath(artifactRef);
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length <= 0 || file.Length > MaxImageBytes)
            {
                bytes = Array.Empty<byte>();
                return false;
            }

            bytes = File.ReadAllBytes(path);
            return bytes.Length > 0 && bytes.Length <= MaxImageBytes;
        }
        catch (IOException)
        {
            bytes = Array.Empty<byte>();
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            bytes = Array.Empty<byte>();
            return false;
        }
    }

    public override Task StoreAsync(string artifactRef, byte[] bytes, PatientReportMetadata metadata, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Store(artifactRef, bytes);
        return Task.CompletedTask;
    }

    public void Store(string artifactRef, byte[] bytes)
    {
        ValidateWrite(artifactRef, bytes);
        Directory.CreateDirectory(_rootPath);
        var path = ArtifactPath(artifactRef);
        if (File.Exists(path))
        {
            return;
        }

        var temporaryPath = Path.Combine(
            _rootPath,
            $".{artifactRef}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(temporaryPath, bytes);
            try
            {
                File.Move(temporaryPath, path, false);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Another request completed the same content-addressed artifact.
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private string ArtifactPath(string artifactRef) =>
        Path.Combine(_rootPath, artifactRef + ".png");
}
