namespace Epms.Modules.Int.Domain;

/// <summary>LTI 1.3 (IMS) claim names and the resource-link launch claims EPMS (the platform) signs into the id_token.</summary>
public static class LtiClaims
{
    public const string Prefix = "https://purl.imsglobal.org/spec/lti/claim/";
    public const string MessageType = Prefix + "message_type", Version = Prefix + "version", DeploymentId = Prefix + "deployment_id",
        TargetLinkUri = Prefix + "target_link_uri", ResourceLink = Prefix + "resource_link", Roles = Prefix + "roles", Context = Prefix + "context",
        LaunchPresentation = Prefix + "launch_presentation";
    public const string LearnerRole = "http://purl.imsglobal.org/vocab/lis/v2/membership#Learner";

    public sealed record Launch(string Issuer, string ClientId, string DeploymentId, string UserId, string Nonce, string TargetLinkUri, Guid DocumentId,
        string DocumentCode, string CourseRef, string Locale, string ReturnUrl);

    /// <summary>The claims of an LtiResourceLinkRequest (no name or e-mail: the tool gets an opaque user id, data minimisation).</summary>
    public static Dictionary<string, object> For(Launch l) => new()
    {
        ["iss"] = l.Issuer,
        ["aud"] = l.ClientId,
        ["azp"] = l.ClientId,
        ["sub"] = l.UserId,
        ["nonce"] = l.Nonce,
        ["locale"] = l.Locale,
        [MessageType] = "LtiResourceLinkRequest",
        [Version] = "1.3.0",
        [DeploymentId] = l.DeploymentId,
        [TargetLinkUri] = l.TargetLinkUri,
        [ResourceLink] = new Dictionary<string, object> { ["id"] = l.DocumentId.ToString(), ["title"] = l.DocumentCode },
        [Context] = new Dictionary<string, object> { ["id"] = l.CourseRef, ["label"] = l.CourseRef },
        [Roles] = new[] { LearnerRole },
        [LaunchPresentation] = new Dictionary<string, object> { ["document_target"] = "window", ["return_url"] = l.ReturnUrl, ["locale"] = l.Locale },
    };
}
