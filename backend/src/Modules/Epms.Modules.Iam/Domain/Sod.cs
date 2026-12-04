namespace Epms.Modules.Iam.Domain;

public sealed record SodDecision(bool Allowed, string Reason)
{
    public static readonly SodDecision Ok = new(true, "allowed");
    public static readonly SodDecision Disabled = new(true, "sod_disabled");
}

/// <summary>Separation-of-duties rules (BR-02, BR-09). Pure: the caller supplies the facts.</summary>
public static class SodRules
{
    /// <summary>BR-02: authors and editors of a version can't approve it.</summary>
    public static SodDecision CanApproveVersion(bool policyOn, Guid approver, IEnumerable<Guid> versionEditors)
    {
        if (!policyOn) return SodDecision.Disabled;
        return versionEditors.Contains(approver) ? new SodDecision(false, "author_or_editor") : SodDecision.Ok;
    }

    /// <summary>
    /// BR-09: the requester can't approve their own exception; their direct manager may approve only when another
    /// approver is in the chain (otherwise "denied_alone").
    /// </summary>
    public static SodDecision CanApproveException(bool policyOn, Guid approver, Guid requester, Guid? requesterManager, bool otherApproverInChain)
    {
        if (!policyOn) return SodDecision.Disabled;
        if (approver == requester) return new SodDecision(false, "requester");
        if (requesterManager == approver && !otherApproverInChain) return new SodDecision(false, "denied_alone");
        return SodDecision.Ok;
    }
}
