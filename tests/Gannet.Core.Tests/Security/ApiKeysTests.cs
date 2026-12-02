using Gannet.Core.Security;

namespace Gannet.Core.Tests.Security;

public class ApiKeysTests
{
    [Fact]
    public void Generated_keys_are_prefixed_long_and_unique()
    {
        var keys = Enumerable.Range(0, 100).Select(_ => ApiKeys.Generate()).ToList();
        Assert.All(keys, k => Assert.StartsWith("gnt_", k, StringComparison.Ordinal));
        Assert.All(keys, k => Assert.Equal(36, k.Length));
        Assert.Equal(100, keys.Distinct().Count());
    }

    [Fact]
    public void Hash_is_lower_hex_sha256_and_matches_case_insensitively()
    {
        var hash = ApiKeys.Hash("gnt_example");
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash.ToLowerInvariant(), hash);
        Assert.True(ApiKeys.Matches("gnt_example", hash.ToUpperInvariant()));
        Assert.False(ApiKeys.Matches("gnt_other", hash));
        Assert.False(ApiKeys.Matches("gnt_example", "not-a-hash"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void A_null_or_blank_hash_does_not_match_and_does_not_throw(string? hash)
    {
        Assert.False(ApiKeys.Matches("gnt_example", hash!));
    }
}
