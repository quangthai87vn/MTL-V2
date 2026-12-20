using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Integrations;

namespace MTL.Api.Voice;

public sealed partial class VoiceService
{
    static string Contract(string file)
    {
        var a=typeof(VoiceService).Assembly;
        using var stream=a.GetManifestResourceStream(a.GetManifestResourceNames().Single(x=>x.EndsWith("."+file,StringComparison.Ordinal)))!;
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }
    static readonly string Instructions=Contract("instructions.vi.txt");
    static readonly JsonElement Schema=JsonSerializer.Deserialize<JsonElement>(Contract("intake.schema.json"));
    const int OutputLimit=3500;

    static VoiceError Failure(int status,string code) => (status,code) switch {
        (_, "insufficient_quota" or "credit_balance_exhausted" or "billing_hard_limit_reached")=>new("Hết tín dụng hoặc hạn mức OpenAI. Kiểm tra Billing.",429),
        (400,"unsupported_format")=>new("OpenAI từ chối định dạng âm thanh. Hãy nhập bằng chữ và kiểm tra model chép lời."),
        (401,_)=>new("OpenAI không chấp nhận khóa API."),
        (403 or 404,_) or (_,"model_not_found")=>new("Dự án chưa được cấp quyền hoặc model không khả dụng."),
        (429,_)=>new("OpenAI đang giới hạn tốc độ. Vui lòng thử sau.",429),
        (>=500,_)=>new("OpenAI tạm thời không phản hồi. Hãy nhập tay.",503),
        _=>new("Kiểm tra model, định dạng tệp và cấu hình OpenAI.")
    };

    async Task<JsonElement> Call(string path,Func<bool,HttpContent>? body,bool hints,CancellationToken ct,string? candidate=null)
    {
        var token=candidate??CurrentKey();
        using var client=clients.CreateClient("Voice.OpenAI");
        try
        {
            for(var attempt=0;;attempt++)
            {
                using var req=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,path);
                req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",token);
                req.Content=body?.Invoke(hints);
                using var res=await client.SendAsync(req,ct);
                var doc=await res.Content.ReadFromJsonAsync<JsonElement>(ct);
                if(res.IsSuccessStatusCode) return doc;
                var error=doc.TryGetProperty("error",out var e)?e:default;
                string Field(string field)=>error.ValueKind==JsonValueKind.Object && error.TryGetProperty(field,out var s) ? s.ToString() : "";
                var code=Field("code");
                if(attempt==0 && hints && (int)res.StatusCode==400 && (Field("param").StartsWith("languages",StringComparison.Ordinal) ||
                    code is "invalid_language" or "unsupported_language"))
                { hints=false; continue; }
                if(attempt==0 && (int)res.StatusCode==429 && code=="rate_limit_exceeded")
                { await Task.Delay(900,ct); continue; }
                throw Failure((int)res.StatusCode,code.Length>0?code:Field("type"));
            }
        }
        catch(VoiceError){throw;}
        catch(TaskCanceledException){throw new VoiceError("Hết thời gian chờ OpenAI. Kiểm tra nháp trước khi thử lại.",504);}
        catch(Exception){throw new VoiceError("Chưa nhận được phản hồi hợp lệ. Có thể tiếp tục nhập tay.",502);}
    }
    public async Task<string> CheckModel(string name,CancellationToken ct)
    {
        try
        {
            var result=await Call("models/"+Uri.EscapeDataString(name),null,false,ct);
            return result.GetProperty("id").GetString()==name ? "Có quyền truy cập" : "Cần kiểm tra model";
        }
        catch(VoiceError e){return e.Message;}
    }
    async Task<VoiceRecord> Reserve(VoiceOptions o,string channel,Guid request,string step,decimal max,int seconds,CancellationToken ct)
    {
        if(!HasKey) throw new VoiceError("Chưa cấu hình khóa OpenAI. Hãy dùng biểu mẫu nhập tay.");
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var lockKey="voice-budget:"+Company;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey},0))",ct);
        if(await Options(ct)!=o) throw new VoiceError("Cấu hình vừa đổi, hãy kiểm tra lại.");
        if(await db.VoiceRecords.CountAsync(x=>x.Kind=="Usage" && x.Actor==Actor && x.Created>Now.AddMinutes(-1),ct)>=60)
            throw new VoiceError("Đang có nhiều yêu cầu nhận máy. Hãy thử lại sau.",429);
        var row=New("Usage",request.ToString("N")+":"+step,channel);
        if(await db.VoiceRecords.AnyAsync(x=>x.Kind=="Usage" && x.Key==row.Key,ct))
            throw new VoiceError("Đã nhận lần xử lý này. Mở lại bản nháp trước khi thử tiếp.",409);
        var month=Month;
        var spent=await db.VoiceRecords.Where(x=>x.Kind=="Usage" && x.Created>=month).SumAsync(x=>x.Cost,ct);
        max=decimal.Ceiling(max*1000000000m)/1000000000m;
        if(spent+max>o.Budget) throw new VoiceError("Vượt ngân sách AI tháng này. Hãy nhập tay.",429);
        row.State="Reserved";row.Model=seconds>0?o.Speech:o.Extract;row.Seconds=seconds;row.Cost=max;
        db.Add(row);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return row;
    }

    async Task<T> Meter<T>(VoiceOptions o,string channel,Guid request,string step,decimal max,int seconds,
        Func<Task<JsonElement>> call,Func<JsonElement,T> validate,CancellationToken ct)
    {
        var row=await Reserve(o,channel,request,step,max,seconds,ct);
        var watch=Stopwatch.StartNew();
        try
        {
            var data=await call();
            if(seconds==0)
            {
                var usage=data.GetProperty("usage");
                row.InputTokens=usage.GetProperty("input_tokens").GetInt32();
                row.OutputTokens=usage.GetProperty("output_tokens").GetInt32();
                row.Cost=(row.InputTokens*o.PerMillionIn+row.OutputTokens*o.PerMillionOut)/1000000m;
            }
            row.State="Invalid";
            var result=validate(data);
            row.State="OK";
            return result;
        }
        catch(VoiceError e) when(row.State=="Reserved" && e.Status is 400 or 429)
        {
            row.State="Rejected";row.Cost=0;throw;
        }
        finally
        {
            // A timeout may still have cost money. Leave its reservation in the budget.
            row.ElapsedMs=watch.ElapsedMilliseconds;
            await db.SaveChangesAsync(CancellationToken.None);
        }
    }
    public async Task<string> Transcribe(byte[] bytes,VoiceOptions o,string channel,Guid id,CancellationToken ct)
    {
        var (wav,seconds)=await VoiceAudio.Decode(bytes,o.MaxSeconds,ct);
        HttpContent Body(bool language)
        {
            var form=new MultipartFormDataContent();
            var file=new ByteArrayContent(wav);
            file.Headers.ContentType=new MediaTypeHeaderValue("audio/wav");
            form.Add(file,"file","intake.wav");
            form.Add(new StringContent(o.Speech),"model");
            if(o.Hints)
            {
                form.Add(new StringContent("Nhân viên miền Tây tiếp nhận laptop sửa chữa, tiếng Việt, tên model tiếng Anh."),"prompt");
                if(o.Speech=="gpt-transcribe")
                {
                    if(language) form.Add(new StringContent("vi"),"languages[]");
                    foreach(var keyword in new[]{"ThinkPad","Latitude","VivoBook","SSD","RAM","mất nguồn"})
                        form.Add(new StringContent(keyword),"keywords[]");
                }
                else form.Add(new StringContent("vi"),"language");
            }
            return form;
        }
        return await Meter(o,channel,id,"speech",o.PerMinute*seconds/60m,seconds,
            ()=>Call("audio/transcriptions",Body,o.Hints&&o.Speech=="gpt-transcribe",ct),Transcript,ct);
    }

    static string Transcript(JsonElement data)
    {
        var text=data.GetProperty("text").GetString()?.Trim();
        if(string.IsNullOrEmpty(text) || text.Count(char.IsLetter)<3 || text.Length>3500 ||
            VoiceParser.Sensitive(text))throw new VoiceError("Không có lời rõ ràng hoặc có thông tin riêng tư. Nhập tay.");
        return text;
    }
    public async Task<Extraction> Extract(string safe,VoiceOptions o,string channel,Guid id,CancellationToken ct)
    {
        var payload=new Dictionary<string,object>{
            ["model"]=o.Extract,["store"]=false,["input"]=safe,["instructions"]=Instructions,
            ["max_output_tokens"]=OutputLimit,
            ["text"]=new {format=new{type="json_schema",name="mtl_repair_intake_v1",strict=true,schema=Schema}}
        };
        if(o.Extract=="gpt-6-luna") payload["reasoning"]=new {effort="none"};
        var max=((JsonSerializer.SerializeToUtf8Bytes(payload).Length+1024)*o.PerMillionIn+OutputLimit*o.PerMillionOut)/1000000m;
        return await Meter(o,channel,id,"extract",max,0,()=>Call("responses",_=>JsonContent.Create(payload),false,ct),Output,ct);
    }

    static Extraction Output(JsonElement data)
    {
        if(!data.TryGetProperty("status",out var status) || status.GetString()!="completed")
            throw new VoiceError("AI chưa phân tích xong. Thử mô tả ngắn hơn.");
        foreach(var output in data.GetProperty("output").EnumerateArray())
        {
            if(output.GetProperty("type").GetString()!="message" || output.GetProperty("role").GetString()!="assistant")continue;
            foreach(var item in output.GetProperty("content").EnumerateArray())
            {
                if(item.GetProperty("type").GetString()=="refusal") throw new VoiceError("AI từ chối dữ liệu. Hãy nhập tay.");
                if(item.GetProperty("type").GetString()=="output_text")return VoiceParser.Parse(item.GetProperty("text").GetString()!);
            }
        }
        throw new VoiceError("Không có dữ liệu tiếp nhận.");
    }
}
