using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MTL.Api.Voice;

public static class VoiceAudio
{
    public const int Limit=8*1024*1024;
    static VoiceError Invalid() => new("Âm thanh hỏng hoặc định dạng không hỗ trợ. Thử ghi lại hoặc gõ chữ.");
    public static async Task<byte[]> Bounded(Stream stream,int max,CancellationToken ct)
    {
        using var ms=new MemoryStream();
        byte[] chunk=new byte[32768];
        int n;
        while ((n=await stream.ReadAsync(chunk,ct))>0)
        {
            if(ms.Length+n>max) throw new VoiceError("Tệp vượt giới hạn. Hãy gửi đoạn ngắn hơn.",413);
            ms.Write(chunk,0,n);
        }
        return ms.ToArray();
    }

    public static async Task<(byte[] Wav,int Seconds)> Decode(byte[] bytes,int limit,CancellationToken ct)
    {
        if(bytes.Length is < 16 or > Limit || limit is < 1 or > 60) throw Invalid();
        var fmt=Encoding.ASCII.GetString(bytes,0,4) switch {
            "RIFF" => "wav", "OggS"=>"ogg", "fLaC"=>"flac",
            _ when bytes[0]==0x1a && bytes[1]==0x45 && bytes[2]==0xdf && bytes[3]==0xa3 => "matroska",
            _ when Encoding.ASCII.GetString(bytes,4,4)=="ftyp" => "mov",
            _ when bytes[0]==255 && (bytes[1]&246)==240 => "aac",
            _ when bytes[0]==255 || bytes.AsSpan(0,3).SequenceEqual("ID3"u8) => "mp3",
            _ => throw Invalid()
        };
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token=timeout.Token;
        using var p=new Process{StartInfo=new("ffmpeg",
            "-v error -xerror -nostdin -max_alloc 33554432 -filter_threads 1 -threads 1 -protocol_whitelist pipe "+
            "-codec_whitelist aac,opus,vorbis,mp3,mp3float,pcm_s16le,pcm_f32le,flac -f "+fmt+
            " -i pipe:0 -map 0:a:0 -vn -sn -dn -ar 16000 -ac 1 -t "+(limit+1)+" -f s16le pipe:1")
            {UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true}};
        try {p.Start();} catch {throw new VoiceError("Máy chủ chưa sẵn sàng chuyển đổi âm thanh.");}
        using var kill=token.Register(()=>{try {p.Kill(true);} catch {}});
        async Task Write()
        {
            try {await p.StandardInput.BaseStream.WriteAsync(bytes,token);}
            catch(IOException) {} finally {p.StandardInput.Close();}
        }
        try
        {
            var input=Write();
            var errors=p.StandardError.BaseStream.CopyToAsync(Stream.Null,token);
            var data=await Bounded(p.StandardOutput.BaseStream,32000*(limit+1),token);
            if(data.Length>32000*limit)throw new VoiceError("Đoạn ghi vượt thời lượng tối đa. Hãy ghi ngắn hơn.",413);
            await Task.WhenAll(input,errors,p.WaitForExitAsync(token));
            if(p.ExitCode!=0 || data.Length<6400)throw Invalid();
            int voiced=0;
            for(int i=0;i+1<data.Length;i+=2)
                if(Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(i)))>220) voiced++;
            if(voiced<320)throw new VoiceError("Không nghe thấy tiếng nói. Đưa micro gần hơn rồi thử lại.");
            using var wav=new MemoryStream();
            using var w=new BinaryWriter(wav);
            w.Write("RIFF"u8);w.Write(36+data.Length);w.Write("WAVEfmt "u8);w.Write(16);
            w.Write((short)1);w.Write((short)1);w.Write(16000);w.Write(32000);w.Write((short)2);
            w.Write((short)16);w.Write("data"u8);w.Write(data.Length);w.Write(data);
            return (wav.ToArray(),(data.Length+31999)/32000);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested) {throw Invalid();}
        finally {if(!p.HasExited) p.Kill(true);}
    }

    // No redirects, proxy, cookies or inherited authorization. Connect to the checked address.
    public static bool Public(IPAddress ip)
    {
        if(ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
        var b=ip.GetAddressBytes();
        if(b.Length!=4) return (b[0]&224)==32 && !(b[0]==32 && b[1] is 1 or 2);
        return b[0] is >0 and <224 and not 10 and not 127 &&
            !(b[0]==169 && b[1]==254 || b[0]==172 && b[1] is >=16 and <=31 ||
              b[0]==192 && b[1] is 0 or 168 || b[0]==100 && b[1] is >=64 and <=127 ||
              b[0]==198 && b[1] is 18 or 19 or 51 || b[0]==203 && b[1]==0);
    }
    public static async Task<byte[]> Download(string address,string? hosts,CancellationToken ct)
    {
        if(!Uri.TryCreate(address,UriKind.Absolute,out var url) || url.Scheme!="https" || url.Port!=443 ||
            url.UserInfo!="" || url.HostNameType!=UriHostNameType.Dns || url.Fragment!="" ||
            !(hosts??"").Split(',',StringSplitOptions.TrimEntries).Contains(url.IdnHost,StringComparer.OrdinalIgnoreCase))
            throw Invalid();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        using var client=new HttpClient(new SocketsHttpHandler{AllowAutoRedirect=false,UseProxy=false,UseCookies=false,
            ConnectCallback=async (ctx,token)=>{
                var ips=await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host,token);
                if(ips.Length==0 || !ips.All(Public))throw Invalid();
                var sock=new Socket(SocketType.Stream,ProtocolType.Tcp);
                try {await sock.ConnectAsync(ips,443,token);return new NetworkStream(sock,true);}
                catch {sock.Dispose(); throw;}
            }});
        using var res=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        if(!res.IsSuccessStatusCode || res.Content.Headers.ContentLength>Limit)throw Invalid();
        return await Bounded(await res.Content.ReadAsStreamAsync(timeout.Token),Limit,timeout.Token);
    }
}
