using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MTL.Api.StaffBot;
using MTL.Domain.Integrations;
using MTL.Infrastructure.Persistence;
using static MTL.Api.StaffBot.ZaloBotApi;
using Config = MTL.Domain.Integrations.StaffBot;

namespace MTL.Api.Voice;

public sealed partial class VoiceService
{
    record Incoming(string Command,string Code,string Body,Guid Link);
    public Task<Config?> Group(Guid destination,CancellationToken ct) =>
        db.StaffBots.AsNoTracking().SingleOrDefaultAsync(b=>b.CompanyId==Company && b.Enabled && b.Tested &&
            b.Groups && b.Connected && b.Chat!=null && b.Destination==destination,ct);
    public async Task<bool> Linked(Guid destination,CancellationToken ct,Guid? version=null) =>
        await Group(destination,ct)!=null && await db.VoiceRecords.AnyAsync(x=>x.Kind=="Link" &&
            x.Destination==destination && x.Actor==Actor && x.State=="Active" && (version==null||x.Version==version),ct);

    internal async Task<string> Code(Guid destination,CancellationToken ct)
    {
        var threshold=Now.AddHours(-1);
        var recent=await db.VoiceRecords.Where(r=>r.Actor==Actor && r.Destination==destination &&
            r.Kind=="Draft" && r.Created>threshold).Select(r=>r.Model).ToListAsync(ct);
        string code;
        do code=RandomNumberGenerator.GetInt32(10000,100000).ToString();while(recent.Contains(code));
        return code;
    }

    public static async Task Accept(AppDbContext context,IDataProtectionProvider secrets,Config bot,JsonElement body,
        IServiceProvider sp,Wake signal,CancellationToken ct)
    {
        var type=Field(body,"event_name");
        if(!bot.Enabled || !bot.Groups || !bot.Connected || !bot.Tested || string.IsNullOrEmpty(bot.Chat) ||
            type is not ("message.text.received" or "message.voice.received") ||
            !body.TryGetProperty("message",out var m) || m.ValueKind!=JsonValueKind.Object ||
            !m.TryGetProperty("chat",out var chat) || Field(chat,"id")!=bot.Chat || Field(chat,"chat_type")!="GROUP" ||
            !m.TryGetProperty("from",out var from) || Field(from,"id").Length is 0 or >200 ||
            !from.TryGetProperty("is_bot",out var isBot) || isBot.ValueKind!=JsonValueKind.False ||
            Field(from,"id")==bot.BotId || Field(m,"message_id").Length is 0 or >200 ||
            !long.TryParse(Field(m,"date"),out var stamp))return;
        if(stamp is >0 and <10000000000)stamp*=1000;
        if(stamp<Now.AddMinutes(-5).ToUnixTimeMilliseconds() || stamp>Now.AddSeconds(30).ToUnixTimeMilliseconds())return;
        var at=DateTimeOffset.FromUnixTimeMilliseconds(stamp);
        var audio=type=="message.voice.received";
        var raw=Field(m,audio?"voice_url":"text");
        if(raw.Length is 0 or >3500)return;
        var command=audio?new ZaloIntakeCommand("VOICE","",raw):ZaloIntakeCommand.Parse(raw,bot.Name);
        if(command==null)return;
        var (verb,code,data)=command;
        var rows=context.VoiceRecords.IgnoreQueryFilters().Where(r=>r.CompanyId==bot.CompanyId);
        var settings=await rows.AsNoTracking().SingleOrDefaultAsync(r=>r.Kind=="Settings",ct);
        if(settings==null)return;
        var o=JsonSerializer.Deserialize<VoiceOptions>(settings.Payload)!;
        var channel=command.Channel(o);
        if(channel==null)return;
        if(verb=="NHẬN" && data=="" && channel=="ZaloText")verb="MẪU";
        var hash=VoiceSetup.Hash(bot.Destination+":"+Field(from,"id"));
        var key=VoiceSetup.Hash(bot.BotId+":"+bot.Chat+":"+Field(m,"message_id"));
        if(await rows.AnyAsync(r=>r.Kind=="Event" && r.Key==key,ct))return;
        var link=await rows.SingleOrDefaultAsync(r=>r.Kind=="Link"&&r.Key==hash,ct);
        var ev=new VoiceRecord {CompanyId=bot.CompanyId,Kind="Event",Key=key,Destination=bot.Destination,
            Channel=channel,Created=at,Expires=at.AddMinutes(5)};
        if(verb=="LIÊN KẾT")
        {
            var token=VoiceSetup.Hash(code);
            var pair=await rows.SingleOrDefaultAsync(r=>r.Kind=="Pair" && r.Key==token &&
                r.Destination==bot.Destination && r.Expires>Now,ct);
            if(pair==null || link!=null && link.State!="Revoked" || await VoiceSetup.Principal(sp,bot.CompanyId,pair.Actor,ct)==null)return;
            if(link==null){link=new(){CompanyId=bot.CompanyId,Kind="Link",Key=hash,Destination=bot.Destination};context.Add(link);}
            link.Actor=pair.Actor;link.Version=Guid.NewGuid();link.State="Pending";link.Created=Now;
            ev.Actor=pair.Actor;ev.State="Done";context.Remove(pair);
        }
        else
        {
            if(link?.State!="Active" || link.Destination!=bot.Destination || at<link.Created.AddSeconds(-1) ||
                await VoiceSetup.Principal(sp,bot.CompanyId,link.Actor,ct)==null)return;
            if(audio)
            {
                var session=await rows.SingleOrDefaultAsync(x=>x.Kind=="Session"&&x.Key==link.Version.ToString(),ct);
                if(session==null || session.Expires<=Now || at<session.Created.AddSeconds(-1))return;
                if(session.Model!="")
                {
                    // A second voice note is a confirmation only after the matching preview was sent.
                    var draft=await rows.AsNoTracking().SingleOrDefaultAsync(x=>x.Kind=="Draft" && x.Actor==link.Actor &&
                        x.Destination==bot.Destination && x.State=="Review" && x.LinkVersion==link.Version &&
                        x.Model==session.Model && x.Expires>Now,ct);
                    if(draft==null || !Guid.TryParseExact(draft.Key,"N",out var preview) ||
                        !await context.BotMessages.IgnoreQueryFilters().AnyAsync(x=>x.CompanyId==bot.CompanyId &&
                            x.Destination==bot.Destination && x.Kind=="Assistant" && x.DocumentId==preview &&
                            x.Status=="Sent" && x.Sent!=null && x.Sent<=at,ct))return;
                    code=session.Model;
                }
                context.Remove(session);
            }
            ev.Actor=link.Actor;ev.State="Ready";ev.LinkVersion=link.Version;
            ev.Payload=Protector(secrets,ev).Protect(JsonSerializer.Serialize(new Incoming(verb,code,data,link.Version)));
        }
        context.Add(ev);
        try{await context.SaveChangesAsync(ct);signal.Pulse();}
        catch(DbUpdateConcurrencyException){}
        catch(DbUpdateException e) when(e.InnerException is Npgsql.PostgresException {SqlState:"23505"}){}
    }

    public async Task Reply(VoiceRecord ev,string message,CancellationToken ct)
    {
        if(await Group(ev.Destination,ct) is not {} b || !await Linked(ev.Destination,ct,ev.LinkVersion))return;
        db.BotMessages.Add(new BotMessage {CompanyId=Company,Destination=ev.Destination,DocumentId=ev.Id,
            Kind="Assistant",EventKey="voice:"+ev.Id,GroupName=b.GroupName??"",Actor="MTL AI",
            Payload=BotOutbox.PayloadKey(keys,Company).Protect(message)});
    }
    static string KeyboardHelp(VoiceOptions o) =>
        "Nhắc Bot và gửi tin CHỮ theo mẫu bên dưới.\n"+
        "NHẬN [mã KH] Dell 5490 mất nguồn, có sạc. Hẹn mai 16 giờ.\n"+
        "Gõ mã khách thật rồi dùng micro trên bàn phím để đọc phần còn lại. Kiểm tra chữ trước khi gửi.\n"+
        "Xem nháp, trả lời trong 5 phút bằng mã Bot cấp. "+
        (o.DirectPrint?"IN để lưu và in bill 80 mm, ":"")+"LƯU để lưu, SỬA để đính chính, HỦY để bỏ nháp.";
    const string Alternate="Dùng micro bàn phím với NHẬN … hoặc mở https://admin.mtl.vn/mobile/#/sales?voice=new";
    static string ShortField(string text)
    {
        var safe=Regex.Replace(Regex.Replace(text,@"[^\p{L}\p{M}\d /.,+-]"," "),@"(?:\d[ ./+-]*){6,}","…");
        return safe[..Math.Min(55,safe.Length)];
    }
    async Task<string?> Handle(VoiceRecord ev,HttpContext http,CancellationToken ct)
    {
        var msg=Read<Incoming>(ev);
        var dest=ev.Destination;
        if(!await Linked(dest,ct,msg.Link))return null;
        var o=await Require(ev.Channel,ct);
        if(msg.Command=="MẪU")return KeyboardHelp(o);
        string text=msg.Body;
        VoiceRecord? old=null;
        string? phone=null;
        async Task Listen(string confirmation)
        {
            var session=await db.VoiceRecords.SingleOrDefaultAsync(x=>x.Kind=="Session"&&x.Key==msg.Link.ToString(),ct);
            if(session==null){session=New("Session",msg.Link.ToString());db.Add(session);}
            session.Created=Now;session.Version=Guid.NewGuid();session.Expires=Now.AddSeconds(100);
            session.Model=confirmation;
        }
        if(msg.Command=="NHẬN" && text=="")
        {
            await Listen("");
            return "Trong 100 giây, trả lời tin này bằng ghi âm. Tránh nêu thông tin riêng tư."+
                (o.ZaloText?" Gửi MẪU để xem cách dùng micro bàn phím.":"");
        }
        if(msg.Command=="VOICE")
        {
            var bytes=await VoiceAudio.Download(text,config["Voice:CdnHosts"],ct);
            text=await Transcribe(bytes,o,ev.Channel,ev.Id,ct);
            if(msg.Code!="")
            {
                if(!RepairDictation.PrintCommand(text,msg.Code))
                    return $"Chưa lưu. Nếu muốn lưu và in, trả lời bằng chữ IN {msg.Code}.";
                msg=msg with {Command="IN"};
            }
        }
        if(msg.Command is not ("NHẬN" or "VOICE"))
        {
            var earliest=ev.Created.AddMinutes(-5);
            old=await db.VoiceRecords.SingleOrDefaultAsync(r=>r.Kind=="Draft"&&r.Actor==Actor&&r.Destination==dest &&
                r.Channel!="PWA"&&r.LinkVersion==msg.Link&&r.Model==msg.Code&&r.State=="Review"&&r.Expires>Now&&r.Created>=earliest,ct);
            if(old==null || old.Created>ev.Created.AddSeconds(2))return null;
            if(msg.Command=="HỦY"){old.State="Cancelled";old.Version=Guid.NewGuid();old.Payload="";return "Đã hủy nháp "+msg.Code;}
            if(msg.Command is "IN" or "LƯU")
            {
                if(msg.Command=="IN"&&!o.DirectPrint)
                    return $"Chưa bật in trực tiếp. Nháp {msg.Code} chưa lưu. Gửi LƯU {msg.Code} nếu chỉ muốn lưu.";
                if(Read<Draft>(old).State!="review")return "Chưa đủ thông tin. Bổ sung giá dịch vụ hoặc kiểm tra nháp trên MTL.";
                var result=await Confirm(new(old.Id,old.Version,msg.Command=="IN"),http,true,ct);
                return result.PrintId==null?"Đã lưu "+result.Number+" · Chưa in":null;
            }
            var prior=Read<Draft>(old);
            if(prior.State=="finance_review")return "Mở nháp trên MTL để kiểm tra giá hoặc khoản thu.";
            if(prior.Devices.Any(d=>d.Services?.Any(s=>s.Amount==null)==true))
            {
                var updated=RepairDictation.CompletePrice(prior,text);
                if(updated==null)return $"Chưa đổi giá. Dùng SỬA {msg.Code} máy 1 vệ sinh 150 nghìn, thay đúng máy, dịch vụ và giá.";
                var next=await Code(dest,ct);
                old.Version=Guid.NewGuid();old.Model=next;old.Key=ev.Id.ToString("N");
                old.Created=Now;old.Expires=Now.AddMinutes(5);
                updated=updated with {Version=old.Version,PrintCode=next,Expires=old.Expires.Value};
                Seal(old,updated);
                return await Preview(updated);
            }
            text=prior.Text.Replace("[KH_1]","")+". Đính chính: "+text;
            phone=prior.Phone;
        }
        var draft=await Analyze(new(ev.Id,text,phone),ev.Channel,ev.Created,ct,dest,old,msg.Link);
        return await Preview(draft);

        async Task<string> Preview(Draft draft)
        {
            var code=draft.PrintCode!;
            var options=(await Group(dest,ct))!.Options;
            var last=options.Phone&&draft.Phone.Length>=4?" · khách …"+draft.Phone[^4..]:"";
            var prices=draft.Devices.SelectMany(m=>m.Services??[]).ToArray();
            var showPrices=options.Money&&options.Services;
            string Costs(Machine machine)=>!showPrices?"":string.Concat((machine.Services??[]).Select(p=>
                "\n   "+p.Name+" · "+(p.Amount is decimal a?Price(a):"bao nhiêu tiền?")));
            var list=string.Join("\n",draft.Devices.Select((m,i)=>$"{i+1}. {ShortField(m.Model)}"+
                (options.Services?" · "+ShortField(m.Issue):"")+(options.Products?" · "+ShortField(m.Accessories):"")+Costs(m)));
            var due=draft.Appointment?.ToOffset(TimeSpan.FromHours(7)).ToString("dd/MM HH:mm")??"cần kiểm tra";
            var link=options.Link?$"\nhttps://admin.mtl.vn/mobile/#/sales?voice={draft.Id}":"";
            static string Price(decimal n)=>n.ToString("N0",System.Globalization.CultureInfo.GetCultureInfo("vi-VN"))+" đ";
            var show=draft.State=="review"&&(prices.Length==0||showPrices)&&(!draft.NewCustomer||options.Customer&&options.Phone);
            var missing=prices.Any(p=>p.Amount==null);
            var action=show?(o.DirectPrint?$"IN {code} · ":"")+$"LƯU {code}":
                missing&&showPrices?$"Bổ sung bằng SỬA {code} máy [số] [dịch vụ] [giá]":"Kiểm tra trên PWA";
            var total=draft.State=="finance_review"?"Kiểm tra giá":prices.Length==0?"Chưa báo giá":
                missing?"Thiếu giá":showPrices?"Dự kiến "+Price(prices.Sum(p=>p.Amount!.Value))+" · Chưa thu":"Kiểm tra trên PWA";
            var customer=(draft.NewCustomer?"Khách mới":draft.CustomerId!=null?"Khách cũ":"Kiểm tra khách")+
                (options.Customer&&draft.Name!=""?" · "+ShortField(draft.Name):"");
            if(show&&o.DirectPrint&&o.ZaloVoice)
            {
                await Listen(code);
                action+=$"\nHoặc trả lời bằng thoại trong 100 giây “Xác nhận in {code}”";
            }
            return $"NHÁP {code} · 5 phút\n{customer}{last}\n{list}\nHẹn {(draft.DefaultDate?"mặc định ":"")}{due} · "+
                total+$"\n{action}\nSỬA {code} … · HỦY {code}"+link;
        }
    }
    public async Task Dispatch(VoiceRecord ev,HttpContext http,CancellationToken ct)
    {
        string? response;
        try {response=await Handle(ev,http,ct);}
        catch(Exception) when(!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            ev=await db.VoiceRecords.SingleAsync(r=>r.Id==ev.Id,ct);
            response="Kiểm tra trạng thái nháp trên MTL trước khi thao tác lại. "+Alternate;
        }
        if(response!=null && ev.Expires>Now)await Reply(ev,response,ct);
        ev.State="Done";ev.Payload="";
        await db.SaveChangesAsync(ct);
    }
}
