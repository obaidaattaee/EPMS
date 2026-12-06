using Epms.Modules.Notifications.Application;
using Epms.Modules.Notifications.Contracts;

namespace Epms.Modules.Notifications.Tests;

/// <summary>
/// Contract kit for <see cref="INotificationChannel"/> (doc 14). Every channel (e-mail, in-app here; Teams/Slack in M20; push in M21) derives a test
/// class from this and passes: a stable lower-case key, failures reported as results (never thrown), a provider id on success, a permanent failure
/// when the channel is disabled, and no content beyond the rendered message.
/// </summary>
public abstract class NotificationChannelContract
{
    protected abstract INotificationChannel Create();

    /// <summary>Whether the channel is expected to be enabled for a tenant out of the box.</summary>
    protected virtual bool EnabledByDefault => true;

    protected static RenderedMessage Message() => new("document.published", "en", "Acceptable Use Policy updated to 4.3", "<p>x</p>", "x",
        "Acceptable Use Policy updated to 4.3", "https://nour.epms.app/documents/POL-IT-0012", "refresh-cw", "t-sky");

    protected static NotificationRecipient Recipient(string? email = "sara@nour.test") => new(Guid.NewGuid(), "Sara", email, "en");

    [Fact]
    public void Key_is_a_known_lower_case_channel()
    {
        var key = Create().Key;
        Assert.Equal(key.ToLowerInvariant(), key);
        Assert.Contains(key, NotificationChannels.All);
    }

    [Fact]
    public async Task Enabled_state_matches_the_channel_default()
    {
        Assert.Equal(EnabledByDefault, await Create().IsEnabledAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Send_reports_a_result_and_never_throws()
    {
        var channel = Create();
        var result = await channel.SendAsync(Guid.NewGuid(), Message(), Recipient(), CancellationToken.None);
        if (EnabledByDefault)
        {
            Assert.True(result.Success, result.Error);
            Assert.False(string.IsNullOrEmpty(result.ProviderMessageId));
        }
        else
        {
            Assert.False(result.Success);
            Assert.True(result.Permanent);
        }
    }

    [Fact]
    public async Task Same_delivery_id_gives_the_same_provider_id()
    {
        if (!EnabledByDefault) return;
        var channel = Create();
        var id = Guid.NewGuid();
        var a = await channel.SendAsync(id, Message(), Recipient(), CancellationToken.None);
        var b = await channel.SendAsync(id, Message(), Recipient(), CancellationToken.None);
        Assert.Equal(a.ProviderMessageId, b.ProviderMessageId);
    }
}

public sealed class InAppChannelContractTests : NotificationChannelContract
{
    protected override INotificationChannel Create() => new InAppChannel();
}

public sealed class SmsChannelContractTests : NotificationChannelContract
{
    protected override INotificationChannel Create() => new SmsChannel();
    protected override bool EnabledByDefault => false;
}
