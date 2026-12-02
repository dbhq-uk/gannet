using System.Security.Claims;
using Gannet.Web.Auth;

namespace Gannet.Web.Tests.Auth;

public class OidcOwnerTests
{
    private static ClaimsPrincipal With(params (string Type, string Value)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "test"));

    [Fact]
    public void Preferred_username_wins()
    {
        Assert.Equal("dan", OidcOwner.From(With(("preferred_username", "dan"), ("email", "dan@example.com"), ("sub", "1"))));
    }

    [Fact]
    public void Email_is_next()
    {
        Assert.Equal("dan@example.com", OidcOwner.From(With(("email", "dan@example.com"), ("sub", "1"))));
    }

    [Fact]
    public void An_unverified_email_is_never_the_owner()
    {
        Assert.Equal("1", OidcOwner.From(With(("email", "admin@example.com"), ("email_verified", "false"), ("sub", "1"))));
        Assert.Equal("1", OidcOwner.From(With(("email", "admin@example.com"), ("email_verified", "False"), ("sub", "1"))));
        Assert.Null(OidcOwner.From(With(("email", "admin@example.com"), ("email_verified", "false"))));
    }

    [Theory]
    [InlineData("true")]
    [InlineData(null)]
    public void A_verified_or_unstated_email_is_used(string? verified)
    {
        var claims = verified is null
            ? With(("email", "dan@example.com"), ("sub", "1"))
            : With(("email", "dan@example.com"), ("email_verified", verified), ("sub", "1"));
        Assert.Equal("dan@example.com", OidcOwner.From(claims));
    }

    [Fact]
    public void Sub_is_last()
    {
        Assert.Equal("1", OidcOwner.From(With(("sub", "1"))));
    }

    [Fact]
    public void A_blank_claim_is_skipped()
    {
        Assert.Equal("dan@example.com", OidcOwner.From(With(("preferred_username", "  "), ("email", "dan@example.com"))));
    }

    [Fact]
    public void No_usable_claim_gives_no_owner_never_a_shared_one()
    {
        Assert.Null(OidcOwner.From(With(("name", "Dan"))));
    }

    [Fact]
    public void Admins_match_an_email_owner_regardless_of_case()
    {
        var auth = new AuthOptions { Mode = AuthMode.Oidc, Admins = ["Dan@Example.com"] };
        var owner = OidcOwner.From(With(("email", "dan@example.com")))!;
        Assert.True(auth.IsAdmin(owner));
        Assert.False(auth.IsAdmin("someone@example.com"));
    }

    [Theory]
    [InlineData("/", "/")]
    [InlineData("/runs/1?x=2", "/runs/1?x=2")]
    [InlineData("/\\evil.example", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("https://evil.example", "/")]
    [InlineData("javascript:alert(1)", "/")]
    [InlineData("%2F%2Fevil.example", "/")]
    [InlineData("%5Cevil.example", "/")]
    [InlineData("%2F%5Cevil.example", "/")]
    [InlineData("%252F%252Fevil.example", "/")]
    [InlineData("", "/")]
    [InlineData(null, "/")]
    public void Return_urls_are_local_paths_only(string? url, string expected)
    {
        Assert.Equal(expected, ReturnUrls.Local(url));
    }
}
