using Epms.Modules.Vio.Domain;

namespace Epms.Modules.Vio.Tests;

public sealed class CaseKeyTests
{
    [Fact]
    public void Keys_have_the_vc_format_and_only_unambiguous_symbols()
    {
        for (var i = 0; i < 500; i++)
        {
            var k = CaseKeys.Generate();
            Assert.Matches("^VC-[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{4}-[23456789ABCDEFGHJKLMNPQRSTUVWXYZ]{4}$", k);
            Assert.DoesNotContain('0', k[3..]);
            Assert.DoesNotContain('O', k);
            Assert.DoesNotContain('1', k[3..]);
            Assert.DoesNotContain('I', k);
        }
    }

    [Fact]
    public void Keys_carry_at_least_40_bits_and_are_spread_evenly()
    {
        Assert.True(CaseKeys.EntropyBits >= 40);
        var counts = new int[CaseKeys.Alphabet.Length];
        var keys = new HashSet<string>();
        for (var i = 0; i < 20_000; i++)
        {
            var k = CaseKeys.Generate();
            keys.Add(k);
            foreach (var ch in k[3..].Replace("-", "")) counts[CaseKeys.Alphabet.IndexOf(ch)]++;
        }
        Assert.Equal(20_000, keys.Count); // no collisions in 20k draws of a 2^40 space
        var expected = 20_000 * 8 / (double)CaseKeys.Alphabet.Length;
        var chi = counts.Sum(c => (c - expected) * (c - expected) / expected);
        Assert.True(chi < 80, $"chi-square {chi:F1} over 31 degrees of freedom"); // p ≈ 1e-6
    }

    [Theory]
    [InlineData("VC-7K2P-91", "VC7K2P91")]
    [InlineData("vc-7k2p-91", "VC7K2P91")]
    [InlineData("  vc 7k2p 91 ", "VC7K2P91")]
    [InlineData("7K2P-91", "VC7K2P91")]
    [InlineData("VC—7K2P—91", "VC7K2P91")]
    public void Typed_keys_are_normalised(string typed, string expected) => Assert.Equal(expected, CaseKeys.Normalise(typed));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("VC")]
    [InlineData("VC-123456789012345678901")]
    public void Nonsense_normalises_to_empty(string? typed) => Assert.Equal("", CaseKeys.Normalise(typed));

    [Fact]
    public void Hint_is_the_last_two_symbols() => Assert.Equal("91", CaseKeys.Hint("VC-7K2P-91"));
}

public sealed class KeyHashingTests
{
    [Fact]
    public void Argon2id_hash_verifies_only_the_same_key()
    {
        var key = CaseKeys.Normalise(CaseKeys.Generate());
        var hash = KeyHashing.Hash(key);
        Assert.StartsWith("argon2id$v=19$m=19456,t=2,p=1$", hash);
        Assert.DoesNotContain(key, hash);
        Assert.True(KeyHashing.Verify(key, hash));
        Assert.False(KeyHashing.Verify(key[..^1] + (key[^1] == 'A' ? 'B' : 'A'), hash));
    }

    [Fact]
    public void The_same_key_hashes_differently_each_time_salted() =>
        Assert.NotEqual(KeyHashing.Hash("VC7K2P91"), KeyHashing.Hash("VC7K2P91"));

    [Fact]
    public void Lookup_is_stable_per_tenant_key_and_differs_across_tenants()
    {
        var a = new byte[32]; a[0] = 1;
        var b = new byte[32]; b[0] = 2;
        Assert.Equal(KeyHashing.Lookup(a, "VC7K2P91"), KeyHashing.Lookup(a, "VC7K2P91"));
        Assert.NotEqual(KeyHashing.Lookup(a, "VC7K2P91"), KeyHashing.Lookup(b, "VC7K2P91"));
        Assert.NotEqual(KeyHashing.Lookup(a, "VC7K2P91"), KeyHashing.Lookup(a, "VC7K2P92"));
    }

    [Fact]
    public void Malformed_stored_hashes_never_verify() => Assert.False(KeyHashing.Verify("VC7K2P91", "plain$text"));
}

public sealed class LockoutTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Below_ten_failures_nothing_locks()
    {
        for (var i = 0; i < Lockout.Threshold; i++) Assert.Null(Lockout.LockUntil(i, Now));
    }

    [Fact]
    public void From_ten_failures_the_lock_doubles_up_to_a_day()
    {
        Assert.Equal(Now.AddMinutes(15), Lockout.LockUntil(10, Now));
        Assert.Equal(Now.AddMinutes(30), Lockout.LockUntil(11, Now));
        Assert.Equal(Now.AddMinutes(60), Lockout.LockUntil(12, Now));
        Assert.Equal(Now.AddHours(24), Lockout.LockUntil(40, Now));
    }

    [Fact]
    public void The_client_limit_is_five_in_fifteen_minutes()
    {
        Assert.Equal(5, Lockout.IpAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), Lockout.IpWindow);
    }
}

public sealed class CaseFlowTests
{
    [Theory]
    [InlineData("new", "triage")]
    [InlineData("triage", "investigating")]
    [InlineData("triage", "closed_unsub")]
    [InlineData("investigating", "closed_sub")]
    [InlineData("investigating", "closed_unsub")]
    [InlineData("closed_sub", "investigating")]
    [InlineData("closed_unsub", "investigating")]
    public void Allowed_moves(string from, string to) => Assert.True(CaseFlow.Allowed(from, to));

    [Theory]
    [InlineData("new", "investigating")]
    [InlineData("new", "closed_sub")]
    [InlineData("triage", "closed_sub")]
    [InlineData("investigating", "triage")]
    [InlineData("closed_sub", "closed_unsub")]
    [InlineData("closed_sub", "new")]
    [InlineData("triage", "triage")]
    public void Refused_moves(string from, string to) => Assert.False(CaseFlow.Allowed(from, to));

    [Fact]
    public void Reopen_is_closed_back_to_investigating()
    {
        Assert.True(CaseFlow.IsReopen("closed_sub", "investigating"));
        Assert.False(CaseFlow.IsReopen("triage", "investigating"));
    }

    [Fact]
    public void Reporters_see_closed_without_the_outcome_unless_the_tenant_opts_in()
    {
        Assert.Equal("closed", CaseFlow.ReporterStatus("closed_sub", false));
        Assert.Equal("closed", CaseFlow.ReporterStatus("closed_unsub", false));
        Assert.Equal("closed_sub", CaseFlow.ReporterStatus("closed_sub", true));
        Assert.Equal("triage", CaseFlow.ReporterStatus("triage", false));
    }

    [Fact]
    public void Anonymous_times_are_rounded_down_to_the_hour() =>
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.FromHours(3)), Coarse.Hour(new DateTimeOffset(2026, 12, 14, 10, 47, 12, TimeSpan.FromHours(3))));
}

public sealed class KAnonymityTests
{
    [Fact]
    public void Buckets_under_three_merge_into_other()
    {
        var r = KAnonymity.Bucket([("a", 5), ("b", 2), ("c", 3), ("d", 1), ("e", 0)]);
        Assert.Equal([("a", 5), ("c", 3), ("other", 3)], r);
    }

    [Fact]
    public void Nothing_small_means_no_other_bucket() =>
        Assert.Equal([("a", 4), ("b", 3)], KAnonymity.Bucket([("b", 3), ("a", 4)]));

    [Fact]
    public void Totals_are_preserved()
    {
        (string, int)[] input = [("a", 7), ("b", 1), ("c", 2), ("d", 9)];
        Assert.Equal(input.Sum(x => x.Item2), KAnonymity.Bucket(input).Sum(x => x.Count));
        Assert.All(KAnonymity.Bucket(input).Where(x => x.Key != "other"), x => Assert.True(x.Count >= 3));
    }
}
