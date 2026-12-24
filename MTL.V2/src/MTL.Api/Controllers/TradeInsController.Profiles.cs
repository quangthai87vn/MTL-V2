using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Crm;
using MTL.Domain.Identity;

namespace MTL.Api.Controllers;

public sealed partial class TradeInsController
{
    private async Task UpdateSeller(Customer c, string name, string? phone, string? address, string? number,
        CustomerUpdate update, Guid receipt, bool reconcile, CancellationToken ct)
    {
        var fields = update.Fields;
        if (fields == null || fields.Any(f => f is not ("fullName" or "phone" or "address" or "citizenId")))
            throw new ProfileError("PROFILE_FIELDS","Trường cập nhật không hợp lệ.");
        if (fields.Length == 0) return;
        if (!IdentityAccess) throw new ProfileError("PROFILE_FORBIDDEN","Không có quyền sửa hồ sơ.",403);
        if (db.Entry(c).State != EntityState.Added && CustomerProfiles.Version(c) != update.ExpectedVersion)
            throw new ProfileError("PROFILE_STALE","Hồ sơ vừa thay đổi. Đối chiếu lại trước khi lưu.",409);
        if (fields.Contains("citizenId") && update.CitizenIdSource != "storedReceipt" &&
            (reconcile || update.CitizenIdSource != "typed" || !update.IdentityConfirmed))
            throw new ProfileError("IDENTITY_UNCONFIRMED","Xác nhận lại CCCD trước khi cập nhật.");
        await CustomerProfiles.Apply(db,c,new(name,phone,null,address,number,null,null,null),fields,
            currentUser.UserId,reconcile ? "reconcile" : "receipt",receipt,ct);
    }

    [Authorize(Policy=Permissions.TradeInsManage)]
    [ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    [HttpGet("customers/{id:guid}/comparison")]
    public async Task<IActionResult> Comparison(Guid id, Guid? receiptId, Guid? revision, CancellationToken ct)
    {
        if (!IdentityAccess) return Forbid();
        var c = await db.Customers.AsNoTracking().SingleOrDefaultAsync(x=>x.Id==id,ct);
        if (c == null) return NotFound();
        string? stored=null;
        if (receiptId.HasValue)
        {
            var row = await db.TradeInReceipts.AsNoTracking()
                .Where(r=>r.Id==receiptId && r.CustomerId==id)
                .Select(r=>new {r.Revision,r.SellerCitizenId,r.SellerName}).SingleOrDefaultAsync(ct);
            if (row == null || (row.Revision??Guid.Empty)!=revision)
                return Conflict(new {code="SELLER_INVALID",message="Phiếu đã thay đổi, cần mở lại."});
            if (row.SellerName != null) stored=Reveal(row.SellerCitizenId);
        }
        CustomerProfiles.Audit(db,c,currentUser.UserId,"compare",receiptId,["citizenId"]);
        await db.SaveChangesAsync(ct);
        return Ok(new {c.FullName,c.Phone,c.Code,c.Address,c.CitizenId,stored,version=CustomerProfiles.Version(c)});
    }

    public sealed record ReconcileRequest(Guid CustomerId, Guid Revision, CustomerUpdate CustomerUpdate);

    [Authorize(Policy=Permissions.TradeInsManage)]
    [HttpPost("{id:guid}/customer-update")]
    public async Task<IActionResult> Reconcile(Guid id, ReconcileRequest input, CancellationToken ct)
    {
        if (!IdentityAccess) return Forbid();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await CustomerProfiles.Lock(db,Company,ct);
        var row = await Locked(id,ct);
        if (row == null || row.Customer == null) return NotFound();
        if (input.CustomerId != row.CustomerId || input.Revision != (row.Revision ?? Guid.Empty) || row.SellerName == null)
            return Conflict(new { code="SELLER_INVALID",message="Không có bản chụp phù hợp. Kiểm tra người bán và phiên bản phiếu." });
        try
        {
            var stored = Reveal(row.SellerCitizenId);
            if (stored is { Length:12 } && row.Customer.CitizenId is { Length:12 } && stored != row.Customer.CitizenId)
                throw new ProfileError("IDENTITY_CONFLICT","Xác minh lại người bán vì căn cước khác hồ sơ.",409);
            await UpdateSeller(row.Customer,row.SellerName,row.SellerPhone,row.SellerAddress,stored,
                input.CustomerUpdate,id,true,ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Ok(new { customerId=row.CustomerId,version=CustomerProfiles.Version(row.Customer) });
        }
        catch(ProfileError e) { return e.Result(); }
        catch(System.Security.Cryptography.CryptographicException)
        {
            return Conflict(new { code="IDENTITY_UNREADABLE",message="Không thể xác minh CCCD của phiếu. Kiểm tra khóa lưu trữ." });
        }
    }

    [Authorize(Policy=Permissions.TradeInsManage)]
    [HttpGet("customer-discrepancies")]
    public async Task<IActionResult> Discrepancies(CancellationToken ct)
    {
        if (!IdentityAccess) return Forbid();
        var missing = new Dictionary<string,HashSet<Guid>>();
        var conflict = new Dictionary<string,HashSet<Guid>>();
        int noSnapshot=0, unreadable=0;
        void Compare(Guid id,string field,string? snapshot,string? value)
        {
            if (string.IsNullOrWhiteSpace(snapshot) || Clean(snapshot)==Clean(value)) return;
            var counts=string.IsNullOrWhiteSpace(value) ? missing : conflict;
            if (!counts.TryGetValue(field,out var customers)) counts[field]=customers=[];
            customers.Add(id);
        }
        await foreach (var r in db.TradeInReceipts.AsNoTracking().Select(x => new {
            x.CustomerId,x.SellerName,x.SellerAddress,x.SellerPhone,x.SellerCitizenId,x.Customer.FullName,x.Customer.Address,
            x.Customer.Phone,x.Customer.CitizenId }).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (r.SellerName == null) { noSnapshot++; continue; }
            Compare(r.CustomerId,"fullName",r.SellerName,r.FullName);
            Compare(r.CustomerId,"address",r.SellerAddress,r.Address);
            Compare(r.CustomerId,"phone",NormalizePhone(r.SellerPhone),NormalizePhone(r.Phone));
            try { Compare(r.CustomerId,"citizenId",Reveal(r.SellerCitizenId),r.CitizenId); }
            catch(System.Security.Cryptography.CryptographicException) { unreadable++; }
        }
        await AuditAccess("TradeInProfileSummary",Company,ct);
        return Ok(new { missing=missing.ToDictionary(k=>k.Key,v=>v.Value.Count),
            conflict=conflict.ToDictionary(k=>k.Key,v=>v.Value.Count),noSnapshot,unreadable });
    }
}
