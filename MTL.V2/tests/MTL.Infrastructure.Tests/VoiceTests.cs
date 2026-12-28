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
    [InlineData("Nhận khách mới tên Bảo An, số điện thoại không chín không một hai ba bốn năm sáu bảy, Dell mất nguồn")]
    [InlineData("Nhận khách Bảo An 0901 234 567, Dell mất nguồn")]
    public void Customer_from_text_is_resolved_locally(string text)
    {
        var data=VoiceParser.Mask(text,null);
        Assert.Equal("0901234567",data.Reference);
        Assert.Equal("Bảo An",data.Name);
        Assert.DoesNotContain("Bảo",data.Safe);
        Assert.DoesNotContain("0901",data.Safe);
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
        Assert.Throws<VoiceError>(()=>new VoiceOptions(Extract:"unknown").Check());
    }
    [Fact]
    public void Legacy_settings_preserve_text_and_cannot_enable_removed_inputs()
    {
        var options=JsonSerializer.Deserialize<VoiceOptions>(
            """{"PhoneOcr":true,"ZaloVoice":true,"Speech":"old","Pwa":true,"ZaloText":true,"DirectPrint":true,"Budget":4.25}""")!;
        options.Check();
        Assert.Equal(new VoiceOptions(Pwa:true,ZaloText:true,DirectPrint:true,Budget:4.25m),options);
        var saved=JsonSerializer.Serialize(options);
        foreach(var key in new[]{"PhoneOcr","ZaloVoice","Speech","Hints","PerMinute","MaxSeconds"})
            Assert.DoesNotContain(key,saved);
        Assert.Null(typeof(VoiceController).Assembly.GetType("MTL.Api.Voice.PhoneOcrController"));
        var routes=typeof(VoiceController).GetMethods()
            .SelectMany(m=>m.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.HttpPostAttribute),false))
            .Cast<Microsoft.AspNetCore.Mvc.HttpPostAttribute>().Select(x=>x.Template).ToList();
        Assert.Contains("analyze",routes);
        Assert.DoesNotContain("speech",routes);
        Assert.DoesNotContain("test",routes);
    }
}
