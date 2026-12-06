namespace Epms.Modules.Authoring.Application;

/// <summary>"Epms:Aut" settings. Secrets come from env/vault only (SDC-17); the Development file holds dev-only values.</summary>
public sealed class AutOptions
{
    public const string Section = "Epms:Aut";
    /// <summary>Base64 HMAC key shared with the collaboration server (collab tokens).</summary>
    public string CollabSecret { get; set; } = "";
    /// <summary>Shared key the collaboration server sends on /api/v1/internal/aut calls.</summary>
    public string InternalKey { get; set; } = "";
    /// <summary>WebSocket URL or path of the collaboration server, as the browser sees it.</summary>
    public string CollabUrl { get; set; } = "/collab";
    public string GotenbergUrl { get; set; } = "http://localhost:3002";
    public int CollabTokenMinutes { get; set; } = 5;
}
