using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using MTL.Api.Voice;
using SkiaSharp;
using Xunit;

namespace MTL.Infrastructure.Tests;

public sealed class PhoneOcrTests
{
    private sealed class Capture : IPhoneRecognizer
    {
        public byte[]? Crop { get; private set; }
        public Task<string[]> ReadPhones(byte[] crop, CancellationToken ct)
        {
            Crop = crop;
            return Task.FromResult(Array.Empty<string>());
        }
    }

    [Fact]
    public async Task PhoneOcr_requires_consent_and_limits_before_sending_clean_crop()
    {
        var provider = new Capture();
        var ctrl = new PhoneOcrController(provider)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        Task<IActionResult> Send(byte[] data, string? consent = "crop-only")
        {
            ctrl.Request.ContentLength = data.Length;
            ctrl.Request.Body = new MemoryStream(data);
            return ctrl.Read(consent, default);
        }
        static byte[] Image(int width, SKEncodedImageFormat format)
        {
            using var bitmap = new SKBitmap(width, 300);
            bitmap.Erase(SKColors.Silver);
            using var data = bitmap.Encode(format, 90);
            return data.ToArray();
        }
        var image = Image(1200, SKEncodedImageFormat.Jpeg);
        Assert.IsType<BadRequestObjectResult>(await Send(image, null));
        Assert.IsType<BadRequestObjectResult>(await Send(new byte[1048577]));
        Assert.IsType<BadRequestObjectResult>(await Send([0,1,2,3]));
        Assert.IsType<BadRequestObjectResult>(await Send(Image(1601, SKEncodedImageFormat.Jpeg)));
        Assert.IsType<BadRequestObjectResult>(await Send(Image(500, SKEncodedImageFormat.Png)));
        Assert.Null(provider.Crop);
        Assert.IsType<OkObjectResult>(await Send([..image, 1, 2, 3]));
        Assert.NotNull(provider.Crop);
        Assert.Equal(0xd9, provider.Crop[^1]);
        using var sent = SKBitmap.Decode(provider.Crop);
        Assert.Equal(1200, sent.Width);
    }
}
