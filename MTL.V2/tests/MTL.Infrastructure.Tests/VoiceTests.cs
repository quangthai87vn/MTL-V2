using System.Buffers.Binary;
using System.Net;
using System.Text.Json;
using MTL.Api.Voice;
using Xunit;

namespace MTL.Infrastructure.Tests;

public class VoiceTests
{
    [Fact]
    public async Task Normalized_wav_declares_the_actual_pcm_size_and_round_trips()
    {
        // One second of mono audio starting at zero, as with a quiet mic at startup.
        var fixture=new byte[44+32000];
        "RIFF"u8.CopyTo(fixture);
        "WAVEfmt "u8.CopyTo(fixture.AsSpan(8));
        "data"u8.CopyTo(fixture.AsSpan(36));
        void Field(int offset,int value) =>
            BinaryPrimitives.WriteInt32LittleEndian(fixture.AsSpan(offset),value);
        Field(4,fixture.Length-8);
        Field(16,16);
        Field(20,1 | (1<<16)); // PCM, one channel
        Field(24,16000);
        Field(28,32000);
        Field(32,2 | (16<<16)); // block alignment and bits per sample
        Field(40,32000);
        for(int i=1600;i<16000;i++)
            BinaryPrimitives.WriteInt16LittleEndian(fixture.AsSpan(44+2*i),
                (short)(8000*Math.Sin(2*Math.PI*440*i/16000)));

        var (wav,seconds)=await VoiceAudio.Decode(fixture,1,default);
        Assert.Equal(1,seconds);
        Assert.Equal(32000,BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
        Assert.Equal(fixture,wav);
        Assert.Equal(wav,(await VoiceAudio.Decode(wav,1,default)).Wav);

        Array.Clear(fixture,44,32000);
        await Assert.ThrowsAsync<VoiceError>(()=>VoiceAudio.Decode(fixture,1,default));
    }

    [Fact]
    public void Offline_contract_examples_cover_all_decisions()
    {
        var root=Path.Combine(AppContext.BaseDirectory,"../../../../../src/MTL.Api/Voice/Contract");
        using var json=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"cases.vi.json")));
        var at=json.RootElement.GetProperty("referenceTime").GetDateTimeOffset();
        var cases=json.RootElement.GetProperty("cases");
        Assert.Equal(16,cases.GetArrayLength());
        foreach(var sample in cases.EnumerateArray())
        {
            var id=sample.GetProperty("id").GetString();
            var expected=sample.GetProperty("expectedBackend").GetString();
            var extraction=sample.GetProperty("exampleExtraction").GetRawText();
            var parsed=VoiceParser.Parse(extraction);
            Assert.Throws<VoiceError>(()=>VoiceParser.Parse("{\"price\":0,"+extraction[1..]));
            var raw=sample.GetProperty("text").GetString()!;
            Draft Create()=>VoiceParser.Review(parsed,raw,at,5,id is "MTL-15" or "MTL-06"?null:Guid.NewGuid(),"Demo","");
            if(expected is "private_review" or "ignore"){Assert.Throws<VoiceError>(Create);continue;}
            var d=Create();
            Assert.True(expected==d.State,id+" "+d.State);
            Assert.Equal(d.Devices.Length,d.Devices.Select(m=>m.Id).Distinct().Count());
            if(id=="MTL-01")Assert.Equal(at.Date.AddDays(1).AddHours(16),d.Appointment!.Value.ToOffset(at.Offset).DateTime);
            if(id=="MTL-02")Assert.Contains("Không kèm sạc",d.Devices[0].Accessories);
            if(id=="MTL-07")Assert.Equal("Dell 5490",d.Devices[0].Suggestion);
        }
    }
    [Fact]
    public void Never_forward_identity_or_authorize_commands()
    {
        var m=VoiceParser.Mask("Nhận KH004142. Dell mất nguồn, serial ABCD12345","0900000000");
        Assert.True(m.Conflict);
        Assert.DoesNotContain("ABCD",m.Safe);
        Assert.DoesNotContain("004142",m.Safe);
        Assert.Throws<VoiceError>(()=>VoiceParser.Mask("mật khẩu abc",null));
        Assert.False(VoiceParser.Money("Chưa báo giá, chưa thu tiền"));
        Assert.True(VoiceParser.Money("đặt cọc 300k"));
        Assert.Null(VoiceParser.Appointment("mai 4 giờ",DateTimeOffset.UtcNow));
        Assert.Throws<VoiceError>(()=>VoiceParser.Parse("{}"));
        Assert.Throws<VoiceError>(()=>new VoiceOptions(Speech:"unknown").Check());
    }
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.2")]
    [InlineData("169.254.169.254")]
    [InlineData("::1")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("fd00::1")]
    [InlineData("100.64.0.1")]
    public void Deny_private_networks(string ip)=>Assert.False(VoiceAudio.Public(IPAddress.Parse(ip)));
    [Theory]
    [InlineData("http://cdn.example/a")]
    [InlineData("https://cdn.example.evil/a")]
    [InlineData("https://x@cdn.example/a")]
    [InlineData("https://127.0.0.1/a")]
    public async Task Deny_untrusted_files(string address)=>
        await Assert.ThrowsAsync<VoiceError>(()=>VoiceAudio.Download(address,"cdn.example",default));
    [Fact]
    public async Task Refuse_empty_fake_oversized()
    {
        await Assert.ThrowsAsync<VoiceError>(()=>VoiceAudio.Decode([],60,default));
        await Assert.ThrowsAsync<VoiceError>(()=>VoiceAudio.Decode(new byte[64],60,default));
        await Assert.ThrowsAsync<VoiceError>(()=>VoiceAudio.Bounded(new MemoryStream(new byte[64]),32,default));
    }
}
