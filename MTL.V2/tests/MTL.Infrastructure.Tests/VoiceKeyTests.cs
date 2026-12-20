using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using MTL.Api.Voice;
using MTL.Domain.Identity;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed partial class FinancialServicesPostgresTests
{
    sealed class KeyProvider : HttpMessageHandler, IHttpClientFactory
    {
        public string? Last;
        public bool Reject;
        public HttpClient CreateClient(string name) => new(this,false){BaseAddress=new Uri("https://example.invalid/v1/")};
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get,request.Method);
            Assert.Equal("Bearer",request.Headers.Authorization?.Scheme);
            Last=request.Headers.Authorization?.Parameter;
            var path=request.RequestUri!.AbsolutePath;
            Assert.StartsWith("/v1/models",path);
            return Task.FromResult(Reject
                ?new HttpResponseMessage(HttpStatusCode.Unauthorized){Content=JsonContent.Create(new{error=new{message=Last}})}
                :new HttpResponseMessage(HttpStatusCode.OK){Content=JsonContent.Create(new{data=new[]{new{id="test"}},id="test"})});
        }
    }

    [Fact]
    public async Task VoiceKey_ValidatesBeforeReplace_AndScopesCiphertext()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var config=new ConfigurationBuilder().AddInMemoryCollection().Build();
            config["Voice:SecretsPath"]=dir.FullName;
            using var provider=new KeyProvider();
            var keys=new EphemeralDataProtectionProvider();
            var company=Guid.NewGuid();
            VoiceService Service(Guid tenant)=>new(null!,new TestCurrentUser(tenant,Guid.NewGuid()),
                keys,provider,config,new Wake(),null!);
            var voice=Service(company);
            Assert.False(voice.HasKey);
            var first="sk-"+Guid.NewGuid().ToString("N");
            var second="sk-"+Guid.NewGuid().ToString("N");
            await Assert.ThrowsAsync<VoiceError>(()=>voice.SaveKey(null,default));
            await Assert.ThrowsAsync<VoiceError>(()=>voice.SaveKey(first+"\nBAD",default));
            Assert.Null(provider.Last);
            var api=new VoiceController(voice,null!);
            Assert.IsType<NoContentResult>(await api.SetKey(new(){ApiKey=" "+first+" "},default));
            Assert.True(voice.HasSavedKey);
            var file=Assert.Single(dir.GetFiles());
            Assert.DoesNotContain(first,await File.ReadAllTextAsync(file.FullName));
            Assert.False(Service(Guid.NewGuid()).HasKey);
            provider.Reject=true;
            var error=await Assert.ThrowsAsync<VoiceError>(()=>voice.SaveKey(second,default));
            Assert.DoesNotContain(second,error.Message);
            provider.Reject=false;
            config["OPENAI_API_KEY"]=Guid.NewGuid().ToString();
            Assert.Equal("Có quyền truy cập",await Service(company).CheckModel("test",default));
            Assert.Equal(first,provider.Last);
            await voice.SaveKey(second,default);
            await Service(company).CheckModel("test",default);
            Assert.Equal(second,provider.Last);
            var other=Guid.NewGuid();
            var copy=Path.Combine(dir.FullName,other.ToString("N")+".protected");
            File.Copy(file.FullName,copy);
            provider.Last=null;
            Assert.NotEqual("Có quyền truy cập",await Service(other).CheckModel("test",default));
            Assert.Null(provider.Last);
            Assert.IsType<NoContentResult>(api.RemoveKey());
            Assert.False(voice.HasSavedKey);
            await voice.CheckModel("test",default);
            Assert.Equal(config["OPENAI_API_KEY"],provider.Last);
            config["OPENAI_API_KEY"]=null;
            Assert.False(voice.HasKey);
        }
        finally
        {
            foreach(var file in dir.GetFiles()) file.Delete();
            dir.Delete();
        }
    }

    [Theory]
    [InlineData(nameof(VoiceController.SetKey))]
    [InlineData(nameof(VoiceController.RemoveKey))]
    public void VoiceKey_RequiresAdminWithSettingsPermission(string method)
    {
        var attr=typeof(VoiceController).GetMethod(method)!.GetCustomAttribute<AuthorizeAttribute>()!;
        Assert.Equal(SystemRoles.Administrator,attr.Roles);
        Assert.Equal(Permissions.SettingsManage,attr.Policy);
    }
}
