namespace Epms.Kernel;

/// <summary>Configuration bound from the "Epms" section (env: EPMS__...). Secrets come from env/vault only (SDC-17).</summary>
public sealed class KernelOptions
{
    public const string Section = "Epms";

    /// <summary>Base domains a tenant subdomain hangs off, e.g. "localhost", "epms.example".</summary>
    public string[] BaseDomains { get; set; } = ["localhost"];

    /// <summary>Dev-only header identity (X-Dev-User / X-Dev-Roles). Honoured only in Development.</summary>
    public bool DevAuth { get; set; }

    public int RateLimitPerMinute { get; set; } = 600;

    public FilesOptions Files { get; set; } = new();
    public SearchOptions Search { get; set; } = new();
    public CryptoOptions Crypto { get; set; } = new();
}

public sealed class FilesOptions
{
    public string Bucket { get; set; } = "epms";
    public string S3Endpoint { get; set; } = "http://localhost:8333";
    public string S3AccessKey { get; set; } = "";
    public string S3SecretKey { get; set; } = "";
    public string ClamAvHost { get; set; } = "localhost";
    public int ClamAvPort { get; set; } = 3310;
    public long MaxUploadBytes { get; set; } = 50L * 1024 * 1024;
    public int DownloadUrlMinutes { get; set; } = 5;
    /// <summary>Public base URL of the API, used to build signed upload/download links.</summary>
    public string PublicBaseUrl { get; set; } = "";
}

public sealed class SearchOptions
{
    public string Url { get; set; } = "http://localhost:9200";
    public string IndexPrefix { get; set; } = "epms";
}

public sealed class CryptoOptions
{
    /// <summary>Base64 256-bit key encryption key (KEK). From the vault in production.</summary>
    public string MasterKey { get; set; } = "";
    /// <summary>Base64 key for signing short-lived URLs.</summary>
    public string UrlSigningKey { get; set; } = "";
}
