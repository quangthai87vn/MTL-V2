using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Api.Controllers;
using MTL.Domain.Identity;
using MTL.Domain.Integrations;
using MTL.Domain.Sales;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Voice;

public sealed record Analysis(Guid RequestId,string Text,string? Customer=null);
public sealed record Approval(Guid Id,Guid Version,bool Print,Machine[]? Devices=null,string? Name=null,
    string? Phone=null,DateTimeOffset? Appointment=null,bool Reviewed=false,string? PrintCommand=null,bool Spoken=false);
public sealed record Receipt(Guid InvoiceId,string Number,Guid? PrintId,string Status);
public sealed partial class VoiceService
{
    public async Task<Draft> Analyze(Analysis input, string channel,DateTimeOffset at,CancellationToken ct,
        Guid destination=default,VoiceRecord? previous=null,Guid linkVersion=default)
    {
        var settings=await Require(channel,ct);
        if(input.RequestId==Guid.Empty)throw new VoiceError("Thiếu mã yêu cầu.");
        var key=input.RequestId.ToString("N");
        var duplicate=await db.VoiceRecords.SingleOrDefaultAsync(x=>x.Kind=="Draft" && x.Key==key,ct);
        if(duplicate!=null)
        {
            if(duplicate.Actor!=Actor || duplicate.Channel!=channel || duplicate.State!="Review" || duplicate.Expires<=Now)
                throw new VoiceError("Nháp đã xử lý hoặc hết hạn.");
            return Read<Draft>(duplicate);
        }
        var masked=VoiceParser.Mask(input.Text,input.Customer);
        var catalog=await db.ServiceTypes.AsNoTracking().Where(x=>x.CompanyId==Company && x.IsActive).ToListAsync(ct);
        var parsed=RepairDictation.Parse(masked.Safe,catalog);
        var result=await Extract(parsed.Text,settings,channel,input.RequestId,ct);
        var code=masked.Reference;
        bool byCode=code.StartsWith("KH",StringComparison.Ordinal);
        var customers=await db.Customers.AsNoTracking()
            .Where(x=>x.CompanyId==Company && code!="" && (byCode ? x.Code==code : x.Phone==code))
            .Select(x=>new{x.Id,x.FullName,x.Phone}).Take(2).ToListAsync(ct);
        var name=masked.Name;
        if(previous!=null && name=="" && !masked.Conflict)name=Read<Draft>(previous).Name;
        var phone=byCode?"":code;
        Guid? customer=null;
        if(!masked.Conflict && customers.Count==1 && (byCode || VoiceParser.GoodPhone(phone)) &&
            (name=="" || string.Equals(name,customers[0].FullName,StringComparison.OrdinalIgnoreCase)))
        {
            customer=customers[0].Id; name=customers[0].FullName;phone=customers[0].Phone??"";
            if(!VoiceParser.GoodPhone(VoiceParser.Phone(phone))) customer=null;
        }
        var days=await db.Companies.Where(c=>c.Id==Company).Select(c=>c.DefaultRepairTurnaroundDays).SingleAsync(ct);
        // Only the local directory and the authenticated employee can authorize customer creation.
        var create=!masked.Conflict && customers.Count==0 && !byCode && VoiceParser.GoodPhone(phone)
            && name.Length is >=2 and <=100 && !VoiceParser.Sensitive(name) && channel!="Test"
            && (await VoiceSetup.Principal(services,Company,Actor,ct))?.HasClaim("permission",Permissions.CustomersManage)==true;
        var draft=VoiceParser.Review(result,parsed.Text,at,days,customer,name,phone,create);
        draft=RepairDictation.Apply(draft,parsed) with {Text=masked.Safe};
        if(masked.Conflict) draft=draft with {Phone="",Name="",Questions=["Có nhiều mã hoặc số khác nhau. Chọn lại khách trong PWA.",..draft.Questions]};
        if(channel=="Test") return draft;
        if(previous?.Expires<=Now)throw new VoiceError("Nháp đã hết hạn.");
        if(previous!=null)
        {
            var orig=Read<Draft>(previous);
            if(orig.State=="finance_review")throw new VoiceError("Cần kiểm tra trên PWA.");
            previous.State="Replaced";previous.Version=Guid.NewGuid();previous.Payload="";
            if(orig.Devices.Length!=draft.Devices.Length)
                draft=draft with{State=draft.State=="review"?"clarify":draft.State,Questions=[..draft.Questions,"Kiểm tra lại số máy."]};
        }
        else if(result.Intent!="intake")throw new VoiceError("Cần lời tiếp nhận mới.");
        var row=New("Draft",key,channel);
        row.Id=draft.Id;row.Version=draft.Version;row.State="Review";row.Destination=destination;row.LinkVersion=linkVersion;
        row.Expires=channel=="PWA"?Now.AddMinutes(30):draft.Expires;
        row.Model=await Code(destination,ct);
        if(channel!="PWA")
        {
            if(!await Linked(destination,ct,linkVersion))throw new VoiceError("Liên kết đã thay đổi.");
        }
        draft=draft with {Expires=row.Expires.Value,PrintCode=row.Model};
        Seal(row,draft);db.Add(row);await db.SaveChangesAsync(ct);
        return draft;
    }
    public async Task<VoiceRecord> Owned(Guid id,CancellationToken ct) =>
        await db.VoiceRecords.SingleOrDefaultAsync(x=>x.Id==id && x.Actor==Actor && x.Kind=="Draft",ct)
            ?? throw new VoiceError("Không tìm thấy nháp.",404);

    public async Task<Receipt> Saved(VoiceRecord row,CancellationToken ct)
    {
        var number=await db.SalesInvoices.Where(i=>i.Id==row.InvoiceId && i.CreatedByUserId==Actor).Select(i=>i.Number).SingleAsync(ct);
        return new(row.InvoiceId!.Value,number,row.PrintId,row.State);
    }

    public async Task<Receipt> Confirm(Approval approval,HttpContext http,bool zalo,CancellationToken ct)
    {
        var row=await Owned(approval.Id,ct);
        if(row.InvoiceId!=null)return await Saved(row,ct);
        if(row.Expires<=Now || row.Version!=approval.Version || row.State!="Review" || zalo!=(row.Channel!="PWA"))
            throw new VoiceError("Nháp đã đổi hoặc hết hạn. Kiểm tra lại.",409);
        var o=await Require(row.Channel,ct);
        if(approval.Print&&!o.DirectPrint)throw new VoiceError("Chưa bật in trực tiếp. Chọn Lưu và xem trước trên MTL.");
        var d=Read<Draft>(row);
        if((approval.Spoken || approval.PrintCommand!=null) &&
           (zalo || !approval.Print || string.IsNullOrEmpty(d.PrintCode) || approval.PrintCommand is not string command ||
            !(approval.Spoken ? RepairDictation.PrintCommand(command,d.PrintCode) :
              string.Equals(command.Trim(),"IN "+d.PrintCode,StringComparison.OrdinalIgnoreCase))))
            throw new VoiceError("Chưa lưu. Hãy nói “Xác nhận in” và đọc đúng từng chữ số trên nháp.");
        if(d.State=="finance_review" || d.State!="review" && (zalo||!approval.Reviewed))
            throw new VoiceError("Kiểm tra thông tin trong PWA trước khi lưu.");
        var machines=zalo?d.Devices:approval.Devices??d.Devices;
        var due=zalo?d.Appointment:approval.Appointment??d.Appointment;
        if(due==null || due<=Now || machines.Length is <1 or >10 ||
            !machines.Select(m=>m.Id).SequenceEqual(d.Devices.Select(m=>m.Id)) ||
            machines.Any(m=>string.IsNullOrWhiteSpace(m.Model)||string.IsNullOrWhiteSpace(m.Issue) ||
                m.Model.Length>140 || m.Issue.Length>750 || m.Condition.Length>350 || m.Accessories.Length>750 ||
                VoiceParser.Sensitive(m.Model+" "+m.Issue+" "+m.Condition+" "+m.Accessories) ||
                VoiceParser.Money(m.Model+" "+m.Issue+" "+m.Condition+" "+m.Accessories) || m.Serial!=null))
            throw new VoiceError("Kiểm tra model, lỗi và ngày hẹn. Có chi phí thì mở phiếu 5 bước.");
        var phone=VoiceParser.Phone(zalo?d.Phone:approval.Phone??d.Phone);
        var name=(zalo?d.Name:approval.Name??d.Name).Trim();
        if(!VoiceParser.GoodPhone(phone)||name.Length is 0 or >100 || VoiceParser.Sensitive(name))
            throw new VoiceError("Kiểm tra tên và số điện thoại.");
        var matches=await db.Customers.AsNoTracking().Where(c=>c.CompanyId==Company && c.Phone==phone).Select(c=>new{c.Id,c.FullName}).Take(2).ToListAsync(ct);
        if(matches.Count>1 || matches.Count==1 && (matches[0].Id!=d.CustomerId || matches[0].FullName!=name)
            || matches.Count==0 && (d.CustomerId!=null || (zalo ? !d.NewCustomer : !approval.Reviewed && !d.NewCustomer) ||
                !http.User.HasClaim("permission",Permissions.CustomersManage)))
            throw new VoiceError("Chọn đúng hồ sơ trong phiếu 5 bước hoặc xác nhận khách mới.");
        if(zalo)
        {
            if(!await Linked(row.Destination,ct,row.LinkVersion))throw new VoiceError("Nhân viên đã bị thu hồi.");
            var privacy=(await Group(row.Destination,ct))!.Options;
            if(d.NewCustomer && !(privacy.Customer&&privacy.Phone) ||
                d.Devices.Any(m=>m.Services?.Length>0) && !(privacy.Money&&privacy.Services))
                throw new VoiceError("Kiểm tra khách và giá trong PWA.");
        }
        var lines=machines.Select((machine,i)=>RepairDictation.ValidateLines(d.Devices[i].Services,machine.Services,
            !zalo && approval.Reviewed)).ToArray();
        var request=new CreateSalesInvoiceRequest(SalesInvoiceType.Repair,name,phone,null,null,null,null,[],null,null,0,null,
            [],false,null,null,null,null,null){
            CustomerId=d.CustomerId,ExpectedReturnAtUtc=due,SettlementMode=SalesSettlementMode.PayLater,
            RepairStatus=RepairStatus.Received,
            Repairs=machines.Select((m,i)=>new CreateRepairOrderRequest(m.Model,m.Serial,m.Accessories,m.Condition,m.Issue,null,
                lines[i].Sum(s=>s.Amount),due,null)
                { Id=m.Id,Status=RepairStatus.Received,Services=lines[i] }).ToArray()
        };
        if(await VoiceSetup.Principal(services,Company,Actor,ct)==null)throw new VoiceError("Tài khoản không còn quyền tạo phiếu.",403);
        var controller=ActivatorUtilities.CreateInstance<SalesController>(services);
        controller.ControllerContext=new ControllerContext { HttpContext=http };
        http.Request.Headers["Idempotency-Key"]="intake-"+row.Id;
        controller.VoiceCommit=new(row,approval.Print,zalo);
        var response=await controller.Create(request,ct);
        if(response.Result is not (CreatedAtActionResult or OkObjectResult))
            throw new VoiceError("Chưa lưu được. Kiểm tra khách hàng, thiết bị và quyền tạo phiếu.");
        await db.Entry(row).ReloadAsync(ct);
        if(row.PrintId!=null)wake.Pulse(true);
        return await Saved(row,ct);
    }
}

public sealed record VoiceCommit(VoiceRecord Draft,bool Print,bool Zalo)
{
    public async Task<bool> Complete(AppDbContext context,Guid invoiceId,CancellationToken ct)
    {
        if(Draft.Expires<=DateTimeOffset.UtcNow)return false;
        if(Zalo && !await context.VoiceRecords.AnyAsync(r=>r.Kind=="Link" && r.Actor==Draft.Actor &&
            r.State=="Active" && r.Destination==Draft.Destination && r.Version==Draft.LinkVersion,ct))return false;
        Draft.Version=Guid.NewGuid();
        Draft.InvoiceId=invoiceId;
        Draft.PrintId=Print?Guid.NewGuid():null;
        Draft.Payload="";
        Draft.Expires=null;
        Draft.State=Print?"PrintPending":"Saved";
        try { await context.SaveChangesAsync(ct);return true; }
        catch(DbUpdateConcurrencyException){return false;}
    }
}
