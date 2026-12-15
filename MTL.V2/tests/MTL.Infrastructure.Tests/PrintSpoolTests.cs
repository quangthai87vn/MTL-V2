using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using MTL.Api.Printing;
using Xunit;

namespace MTL.Infrastructure.Tests;

public class PrintSpoolTests
{
    private readonly Guid company = Guid.NewGuid();
    private readonly Guid actor = Guid.NewGuid();
    private static readonly PrintDocument Doc = new("HD-TEST", [new("Private customer fixture")], []);

    [Fact]
    public async Task Device_is_scoped_and_claim_is_durable_even_on_lost_response()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var provider = new EphemeralDataProtectionProvider();
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
                { ["DataProtection:KeysPath"] = dir.FullName }).Build();
            var queue = new PrintSpool(config, provider);
            const string key = "test-credential";
            queue.Use(company, (_,_) => true, newKey:key);
            Assert.Throws<UnauthorizedAccessException>(() => queue.Use(company, (_,_) => true, agent:"wrong"));
            Assert.Throws<UnauthorizedAccessException>(() => queue.Use(Guid.NewGuid(), (_,_) => true, agent:key));
            queue.Use(company, (s,now) => {
                s.Seen = now;
                s.Printers = ["TEST"];
                s.Routes = new("TEST");
                return s.Queue(Guid.NewGuid(), actor, "staff", "a4", Doc, now).Id;
            });
            var bytes = File.ReadAllBytes(Directory.GetFiles(dir.FullName, "*.bin", SearchOption.AllDirectories).Single());
            Assert.DoesNotContain("Private customer fixture", System.Text.Encoding.UTF8.GetString(bytes));
            var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                Task.Run(() => new PrintSpool(config,provider).Use(company,(s,t)=>s.Claim(t),agent:key))));
            Assert.Equal("Private customer fixture", Assert.Single(results.OfType<PrintWork>()).Document.Lines[0].Text);
            queue.Use(company, (s, now) => {
                var job = Assert.Single(s.Jobs);
                Assert.Null(job.Document);
                s.Expire(now.AddMinutes(4));
                Assert.Equal("unknown",job.Status);
                Assert.Null(s.Claim(now.AddMinutes(4)));
                return true;
            });
            queue.Use(company, (_,_)=>true, newKey:"replacement");
            Assert.Throws<UnauthorizedAccessException>(()=>queue.Use(company, (_,_)=>true, agent:key));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void Offline_unmapped_expired_and_duplicate_orders_are_not_dispatched()
    {
        var s = new PrintState();
        var now = DateTimeOffset.UtcNow;
        Guid id = Guid.NewGuid();
        PrintJob Submit(Guid key) => s.Queue(key, actor, "staff", "bill", Doc, now);
        Assert.Throws<PrintConflict>(()=>Submit(id));
        s.Seen = now;
        Assert.Throws<PrintConflict>(()=>Submit(id));
        s.Printers = ["POS80"];
        s.Routes = new(Bill:"POS80");
        Assert.Equal("POS80", Submit(id).Printer);
        Assert.Same(Submit(id), Submit(id));
        Assert.Throws<PrintConflict>(()=>Submit(Guid.NewGuid()));
        Assert.Throws<PrintConflict>(()=>s.Queue(id, actor,"staff","bill",Doc with { Reference="changed" }, now));
        s.Expire(now.AddMinutes(3));
        Assert.Null(s.Claim(now.AddMinutes(3)));
        Assert.Equal("expired",Assert.Single(s.Jobs).Status);
    }
}
