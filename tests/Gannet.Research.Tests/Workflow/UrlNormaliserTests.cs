using Gannet.Research.Workflow;

namespace Gannet.Research.Tests.Workflow;

public class UrlNormaliserTests
{
    [Theory]
    [InlineData("https://www.Example.com/a/?utm_source=x&b=1#frag", "https://example.com/a?b=1")]
    [InlineData("https://example.com/", "https://example.com/")]
    [InlineData("HTTPS://EXAMPLE.com/Page", "https://example.com/Page")]
    [InlineData("https://example.com:443/a", "https://example.com/a")]
    [InlineData("http://example.com:80/a", "http://example.com/a")]
    [InlineData("https://example.com:8443/a", "https://example.com:8443/a")]
    [InlineData("https://example.com/a#section", "https://example.com/a")]
    [InlineData("https://example.com/a/", "https://example.com/a")]
    [InlineData("https://example.com/?q=1", "https://example.com/?q=1")]
    [InlineData("https://example.com/a?z=1&a=2&m=3", "https://example.com/a?a=2&m=3&z=1")]
    [InlineData("https://example.com/a?UTM_Medium=x&utm_campaign=y&id=7", "https://example.com/a?id=7")]
    [InlineData("https://example.com/a?gclid=1&fbclid=2&mc_eid=3&id=7", "https://example.com/a?id=7")]
    [InlineData("https://example.com/a?utm_source=x", "https://example.com/a")]
    [InlineData("https://example.com/watch?v=abc", "https://example.com/watch?v=abc")]
    [InlineData("https://bücher.example/a", "https://xn--bcher-kva.example/a")]
    public void Keys_normalise_the_parts_that_do_not_change_the_page(string url, string key)
    {
        Assert.Equal(key, UrlNormaliser.Key(new Uri(url)));
    }

    [Theory]
    [InlineData("http://[::1]/a", "http://[::1]/a")]
    [InlineData("https://[2001:DB8::1]:8443/a", "https://[2001:db8::1]:8443/a")]
    [InlineData("https://example.com./a", "https://example.com/a")]
    [InlineData("https://www.example.com./a", "https://example.com/a")]
    [InlineData("https://example.com/a%2fb", "https://example.com/a%2Fb")]
    [InlineData("https://example.com/a?q=x%2fy&b=%c3%a9", "https://example.com/a?b=%C3%A9&q=x%2Fy")]
    public void Keys_bracket_ipv6_hosts_drop_a_trailing_host_dot_and_upper_case_percent_escapes(string url, string key)
    {
        Assert.Equal(key, UrlNormaliser.Key(new Uri(url)));
    }

    [Fact]
    public void Different_pages_keep_different_keys()
    {
        Assert.NotEqual(UrlNormaliser.Key(new Uri("https://example.com/watch?v=1")), UrlNormaliser.Key(new Uri("https://example.com/watch?v=2")));
        Assert.NotEqual(UrlNormaliser.Key(new Uri("https://example.com/a")), UrlNormaliser.Key(new Uri("https://example.com/b")));
    }

    [Fact]
    public void A_parameter_without_a_value_is_kept()
    {
        Assert.Equal("https://example.com/a?flag", UrlNormaliser.Key(new Uri("https://example.com/a?flag")));
    }

    [Fact]
    public void User_info_is_not_part_of_the_key()
    {
        Assert.Equal("https://example.com/a", UrlNormaliser.Key(new Uri("https://user:secret@example.com/a")));
    }
}
