using MTL.Api.Voice;
using Xunit;

namespace MTL.Infrastructure.Tests;

public class ZaloKeyboardTests
{
    static readonly VoiceOptions TextOnly = new(ZaloText:true);

    [Theory]
    [InlineData("@Mỹ Tho Laptop Nhận: KH 004 142 Dell mất nguồn, có sạc.")]
    [InlineData("  @Bot NHẬN, KH004142 Dell mất nguồn, có sạc.  ")]
    [InlineData("Nhận\nKH 004-142 Dell mất nguồn, có sạc.")]
    [InlineData("@Bot Nhận khách mã KH 004 142 Dell mất nguồn, có sạc.")]
    public void Dictated_text_is_masked_and_never_routes_to_audio(string text)
    {
        var cmd=ZaloIntakeCommand.Parse(text.Normalize(System.Text.NormalizationForm.FormD),"Mỹ Tho Laptop")!;
        Assert.Equal("NHẬN",cmd.Verb);
        Assert.Equal("ZaloText",cmd.Channel(TextOnly));
        Assert.Equal("ZaloText",cmd.Channel(new(ZaloText:true,ZaloVoice:true)));
        Assert.Null(cmd.Channel(new(ZaloVoice:true)));
        var parsed=VoiceParser.Mask(cmd.Body,null);
        Assert.Equal("KH004142",parsed.Reference);
        Assert.Empty(parsed.Name);
        Assert.DoesNotContain("004142",parsed.Safe);
        Assert.Contains("Dell mất nguồn, có sạc.",parsed.Safe);
    }

    [Theory]
    [InlineData("IN 12345.")]
    [InlineData("IN 12345 máy thứ hai")]
    [InlineData("LƯU 1234")]
    [InlineData("SỬA 12345")]
    [InlineData("NHẬN KH004142 mật khẩu abc")]
    [InlineData("Nhận KH004142 CCCD 123456789012")]
    [InlineData("Anh nhận máy lúc mấy giờ?")]
    [InlineData("HỦY 12345\nIN 54321")]
    [InlineData("@Bot MẪU hóa đơn")]
    public void Never_infer_approval_or_forward_secrets(string raw) =>
        Assert.Null(ZaloIntakeCommand.Parse(raw,"Bot"));

    [Fact]
    public void Commands_keep_voice_and_text_separate()
    {
        var sample=ZaloIntakeCommand.Parse("@Bot Mẫu?","Bot")!;
        Assert.Equal("MẪU",sample.Verb);
        Assert.Null(sample.Channel(new(ZaloVoice:true)));
        Assert.Equal("ZaloText",sample.Channel(TextOnly));
        var prompt=ZaloIntakeCommand.Parse("NHẬN","Bot")!;
        Assert.Equal("ZaloText",prompt.Channel(TextOnly));
        Assert.Equal("ZaloVoice",prompt.Channel(new(ZaloText:true,ZaloVoice:true)));
        Assert.Null(new ZaloIntakeCommand("VOICE","","anything").Channel(TextOnly));
        Assert.Equal(new ZaloIntakeCommand("SỬA","12345","không có sạc"),
            ZaloIntakeCommand.Parse("@Bot Sửa 12345: không có sạc","Bot"));
        Assert.Equal("NHẬN",ZaloIntakeCommand.Parse("NHẬN IN 12345","Bot")!.Verb);
        Assert.Equal("IN",ZaloIntakeCommand.Parse("@Bot in 12345","Bot")!.Verb);
        Assert.Null(prompt.Channel(new()));
    }
}
