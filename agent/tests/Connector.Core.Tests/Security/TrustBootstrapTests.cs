using Connector.Core.Security;

namespace Connector.Core.Tests.Security;

public class TrustBootstrapTests
{
    private const string Untagged = """
        {
          "BackendState": "Running",
          "Self": { "DNSName": "Laptop.tailnet-example.ts.net.", "UserID": 111, "OS": "windows" },
          "User": { "111": { "ID": 111, "LoginName": "owner@example.com" } }
        }
        """;

    private const string TaggedLaptopWithPhone = """
        {
          "BackendState": "Running",
          "Self": { "DNSName": "laptop.tailnet-example.ts.net.", "UserID": 999, "Tags": ["tag:connector"] },
          "Peer": {
            "a": { "OS": "iOS",   "UserID": 111 },
            "b": { "OS": "linux", "UserID": 999, "Tags": ["tag:server"] }
          },
          "User": {
            "111": { "LoginName": "owner@example.com" },
            "999": { "LoginName": "tagged-devices" }
          }
        }
        """;

    [Fact]
    public void Untagged_laptop_uses_its_own_account()
    {
        Assert.Equal(new TrustIdentity("laptop.tailnet-example.ts.net", "owner@example.com"), TrustBootstrap.FromStatusJson(Untagged));
    }

    [Fact]
    public void Tagged_laptop_uses_the_single_ios_owner()
    {
        Assert.Equal("owner@example.com", TrustBootstrap.FromStatusJson(TaggedLaptopWithPhone)?.OwnerLogin);
    }

    [Fact]
    public void Tagged_laptop_with_two_ios_owners_is_ambiguous()
    {
        var json = TaggedLaptopWithPhone
            .Replace("\"b\": { \"OS\": \"linux\", \"UserID\": 999, \"Tags\": [\"tag:server\"] }", "\"b\": { \"OS\": \"iOS\", \"UserID\": 222 }")
            .Replace("\"999\": { \"LoginName\": \"tagged-devices\" }", "\"999\": { \"LoginName\": \"tagged-devices\" }, \"222\": { \"LoginName\": \"other@example.com\" }");

        Assert.Null(TrustBootstrap.FromStatusJson(json));
    }

    [Fact]
    public void Tagged_ios_peers_are_ignored()
    {
        var json = TaggedLaptopWithPhone.Replace("\"a\": { \"OS\": \"iOS\",   \"UserID\": 111 }", "\"a\": { \"OS\": \"iOS\", \"UserID\": 111, \"Tags\": [\"tag:x\"] }");

        Assert.Null(TrustBootstrap.FromStatusJson(json));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{ "BackendState": "Stopped" }""")]
    [InlineData("""{ "BackendState": "Running", "Self": { "DNSName": "laptop.local.", "UserID": 1 }, "User": { "1": { "LoginName": "a@b.c" } } }""")]
    public void Unusable_status_returns_null(string? json)
    {
        Assert.Null(TrustBootstrap.FromStatusJson(json));
    }
}
