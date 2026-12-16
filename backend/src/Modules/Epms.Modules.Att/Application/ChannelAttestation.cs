using Epms.Modules.Att.Contracts;

namespace Epms.Modules.Att.Application;

/// <summary>Attest from chat (M20): wraps the acknowledge flow for the current user; read-proof, quiz or training keep it in EPMS.</summary>
internal sealed class ChannelAttestationService(AttestationService attestations) : IChannelAttestation
{
    public async Task<ChannelAttestation?> GetAsync(Guid attestationId, CancellationToken ct) =>
        Map(await attestations.PanelForAsync(attestationId, ct));

    public async Task<ChannelAttestation?> ForDocumentAsync(Guid documentId, CancellationToken ct)
    {
        var p = await attestations.PanelAsync(documentId, ct);
        return p is null ? null : Map(await attestations.PanelForAsync(p.Id, ct), documentId);
    }

    public async Task AcknowledgeAsync(Guid attestationId, string language, string statementHash, string channel, CancellationToken ct)
    {
        var p = await attestations.PanelForAsync(attestationId, ct) ?? throw new Epms.Kernel.Api.NotFoundException("attestation_not_found");
        if (NeedsReading(p)) throw new Epms.Kernel.Api.EpmsProblemException(422, "read_proof_not_met");
        // The user agent names the channel (M20-US-08: "Slack"); no IP is known for a chat action.
        await attestations.AcknowledgeAsync(attestationId, new AcknowledgeRequest(language, statementHash, true), null, channel, ct);
    }

    private static bool NeedsReading(AttestationPanel p) =>
        p.Requirements.Scroll || p.Requirements.MinSeconds is > 0 || p.Requirements.Attachments || p.Quiz.Required;

    private static ChannelAttestation? Map(AttestationPanel? p, Guid documentId = default) => p is null ? null : new ChannelAttestation(p.Id, documentId,
        p.Status, p.CanAcknowledge && !NeedsReading(p), NeedsReading(p), p.Statements.Select(s => new ChannelStatement(s.Language, s.Text, s.Hash)).ToList());
}
