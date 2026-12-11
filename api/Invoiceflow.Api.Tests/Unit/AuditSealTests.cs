using System.Security.Cryptography;
using Invoiceflow.Api.Audit;
using Invoiceflow.Api.Models;
using Microsoft.Extensions.Configuration;

namespace Invoiceflow.Api.Tests;

// The audit seal on its own: no database, no web server
[Trait("Category", "Unit")]
public class AuditSealTests
{
    static readonly AuditChain Chain = new(RandomNumberGenerator.GetBytes(32));

    static AuditEntry Sample() => new()
    {
        OwnerId = "owner-1",
        ActorId = "owner-1",
        Actor = "user",
        Action = "invoice.sent",
        Target = "INV-0004",
        TargetId = Guid.Parse("3f1c2a9e-6b4d-4e8a-9c71-2d5e8f0a1b01"),
        IpAddress = "203.0.113.7",
        At = new DateTime(2026, 12, 7, 9, 30, 0, DateTimeKind.Utc),
        PreviousHash = AuditChain.Genesis,
    };

    static AuditEntry Sealed()
    {
        var e = Sample();
        e.Hash = Chain.Seal(e);
        return e;
    }

    [Fact]
    public void A_seal_is_64_hex_characters_and_the_same_every_time()
    {
        Assert.Equal(new string('0', 64), AuditChain.Genesis);
        var seal = Chain.Seal(Sample());
        Assert.Matches("^[0-9a-f]{64}$", seal);
        Assert.Equal(seal, Chain.Seal(Sample()));
        Assert.True(Chain.HasValidSeal(Sealed()));
    }

    // Each field, changed after sealing. If a field is ever left out of the seal, its case goes red.
    [Theory]
    [InlineData("PreviousHash")]
    [InlineData("OwnerId")]
    [InlineData("ActorId")]
    [InlineData("Actor")]
    [InlineData("Action")]
    [InlineData("Target")]
    [InlineData("TargetId")]
    [InlineData("IpAddress")]
    [InlineData("At")]
    public void Changing_any_field_breaks_the_seal(string field)
    {
        var e = Sealed();
        Action<AuditEntry> change = field switch
        {
            "PreviousHash" => x => x.PreviousHash = new string('1', 64),
            "OwnerId" => x => x.OwnerId = "owner-2",
            "ActorId" => x => x.ActorId = null,
            "Actor" => x => x.Actor = "member",
            "Action" => x => x.Action = "invoice.deleted",
            "Target" => x => x.Target = "INV-0005",
            "TargetId" => x => x.TargetId = Guid.NewGuid(),
            "IpAddress" => x => x.IpAddress = "198.51.100.1",
            "At" => x => x.At = x.At.AddTicks(1),
            _ => throw new ArgumentException($"Unknown field {field}"),
        };
        change(e);

        Assert.False(Chain.HasValidSeal(e));
    }

    [Fact]
    public void Text_cant_be_moved_from_one_field_into_the_next()
    {
        // Glued together as plain text, these two would read the same. As a JSON array, they don't.
        var a = Sample();
        var b = Sample();
        b.Action = "invoice.sentINV-";
        b.Target = "0004";

        Assert.NotEqual(Chain.Seal(a), Chain.Seal(b));
    }

    [Fact]
    public void An_empty_field_and_a_missing_one_seal_differently()
    {
        var a = Sample();
        var b = Sample();
        a.Target = null;
        b.Target = "";

        Assert.NotEqual(Chain.Seal(a), Chain.Seal(b));
    }

    [Fact]
    public void A_seal_made_with_another_key_is_refused()
    {
        var forged = Sample();
        forged.Hash = new AuditChain(RandomNumberGenerator.GetBytes(32)).Seal(forged);
        Assert.False(Chain.HasValidSeal(forged));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not base64!")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAA==")] // 16 bytes
    public void A_missing_or_short_key_stops_the_app_starting(string? key)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Audit:Key"] = key })
            .Build();
        Assert.Throws<InvalidOperationException>(() => AuditChain.ReadKey(config));
    }
}