using System.Buffers.Binary;
using System.Net;
using System.Text.Json;
using MTL.Api.Voice;
using Xunit;

namespace MTL.Infrastructure.Tests;

public class VoiceTests
{
    static MTL.Domain.Sales.ServiceType[] Catalog()=>[
        new(){Name="VỆ SINH",Code="VE-SINH",IsActive=true},
        new(){Name="LOA",Code="THAY-LOA",IsActive=true},
        new(){Name="PIN",Code="PIN",IsActive=true},
        new(){Name="BÀN PHÍM",Code="THAY-PHIM",IsActive=false}
    ];

    [Theory]
    [InlineData("150.000 đồng",150000)]
    [InlineData("150 nghìn",150000)]
    [InlineData("250k",250000)]
    [InlineData("hai trăm năm mươi ngàn",250000)]
    [InlineData("một triệu hai trăm nghìn",1200000)]
    [InlineData("1 triệu rưỡi",1500000)]
    [InlineData("miễn phí",0)]
    [InlineData("350000",350000)]
    public void Explicit_service_amounts(string words,int expected)
    {
        var parsed=RepairDictation.Parse($"Dell 5490 vệ sinh {words}, có sạc",Catalog());
        Assert.False(parsed.NeedsReview);
        Assert.Equal(expected,Assert.Single(parsed.Items).Price.Amount);
        Assert.False(VoiceParser.Money(parsed.Text));
    }

    [Fact]
    public void Services_are_bound_to_machine_and_not_to_symptoms()
    {
        var rows=Catalog();
        var parsed=RepairDictation.Parse("Dell 5490 loa rè, vệ sinh 150 nghìn, máy hai Acer thay loa 300k và thay pin.",rows);
        var draft=new Draft(Guid.NewGuid(),Guid.NewGuid(),"review",[],"An","0900000000",Guid.NewGuid(),
            [new(Guid.NewGuid(),"Dell 5490","rè","",""),new(Guid.NewGuid(),"Acer","thay loa","","")],
            null,false,parsed.Text,DateTimeOffset.UtcNow);
        var d=RepairDictation.Apply(draft,parsed);
        Assert.Equal("clarify",d.State);
        Assert.Equal(150000,Assert.Single(d.Devices[0].Services!).Amount);
        Assert.Equal(300000,d.Devices[1].Services![0].Amount);
        Assert.Null(d.Devices[1].Services![1].Amount);
        Assert.Null(RepairDictation.CompletePrice(d,"pin 500k"));
        Assert.Null(RepairDictation.CompletePrice(d,"máy 2 loa 500k"));
        var done=RepairDictation.CompletePrice(d,"máy 2 pin 500k")!;
        Assert.Equal("review",done.State);
        Assert.Equal(500000,done.Devices[1].Services![1].Amount);
        Assert.Throws<VoiceError>(()=>RepairDictation.ValidateLines(d.Devices[1].Services,done.Devices[1].Services,false));
        var final=RepairDictation.ValidateLines(d.Devices[1].Services,done.Devices[1].Services,true);
        Assert.Equal(800000,final.Sum(s=>s.Amount));
        Assert.Throws<VoiceError>(()=>RepairDictation.ValidateLines(done.Devices[1].Services,[],true));
        Assert.Throws<VoiceError>(()=>RepairDictation.ValidateLines(done.Devices[1].Services,
            done.Devices[1].Services!.Select(p=>p with {Amount=1}).ToArray(),true));
    }

    [Theory]
    [InlineData("không thay loa 150k")]
    [InlineData("thay loa 150k, cọc 50 nghìn")]
    [InlineData("thay pin 300k, đã thu tiền")]
    [InlineData("thay bàn phím 400k")]
    [InlineData("thay bàn phím 400.000")]
    [InlineData("thay bàn phím 400000")]
    [InlineData("thay pin 1 triệu 2 trăm")]
    public void Ambiguous_or_financial_requests_require_review(string text)
    {
        var parsed=RepairDictation.Parse(text,Catalog());
        Assert.True(parsed.NeedsReview||VoiceParser.Money(parsed.Text));
    }

    [Theory]
    [InlineData("Xác nhận in 12345.",true)]
    [InlineData("Xác nhận in một hai ba bốn năm",true)]
    [InlineData("Xác nhận in mã 12 345",true)]
    [InlineData("Xác nhận in 12346",false)]
    [InlineData("Không xác nhận in 12345",false)]
    [InlineData("Nhận Dell, xác nhận in 12345",false)]
    [InlineData("Xác nhận in 12345, thu 200k",false)]
    [InlineData("Xác nhận in 123456",false)]
    [InlineData("IN 12345",false)]
    public void Spoken_confirmation_is_exact_and_separate(string speech,bool ok)=>
        Assert.Equal(ok,RepairDictation.PrintCommand(speech,"12345"));

    [Theory]
    [InlineData("Nhận khách mới tên Bảo An, số điện thoại không chín không một hai ba bốn năm sáu bảy, Dell mất nguồn")]
    [InlineData("Nhận khách Bảo An 0901 234 567, Dell mất nguồn")]
    public void Spoken_customer_is_resolved_locally(string text)
    {
        var data=VoiceParser.Mask(text,null);
        Assert.Equal("0901234567",data.Reference);
        Assert.Equal("Bảo An",data.Name);
        Assert.DoesNotContain("Bảo",data.Safe);
        Assert.DoesNotContain("0901",data.Safe);
    }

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
