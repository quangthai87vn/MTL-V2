using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MTL.Api.Voice;

public sealed record DeviceText(string? ModelSpoken,string? ModelCandidate,string? ReportedIssue,string? RequestedWork,
    string? Condition,string AccessoriesState,string[] Accessories,string[] ExcludedAccessories);
public sealed record Extraction(string Intent,string? CustomerRef,DeviceText[] Devices,string? AppointmentPhrase,
    bool FinancialMention,string? MoneyPhrase,bool Sensitive,string[] Clarify);
public sealed record Machine(Guid Id,string Model,string Issue,string Accessories,string Condition,string? Suggestion=null,string? Serial=null,IntakePrice[]? Services=null);
public sealed record Draft(Guid Id,Guid Version,string State,string[] Questions,string Name,string Phone,Guid? CustomerId,
    Machine[] Devices,DateTimeOffset? Appointment,bool DefaultDate,string Text,DateTimeOffset Expires,bool NewCustomer=false,string? PrintCode=null);

public static class VoiceParser
{
    static readonly JsonSerializerOptions Strict=new(){
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters=true,RespectNullableAnnotations=true
    };
    const RegexOptions Ignore=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    const string PhonePattern=@"(?<!\d)(?:\+?84|0)(?:[ .-]*\d){8,11}(?!\d)";
    const string NamePattern=@"\b(?:tên khách(?: hàng)?|tên(?: là)?|khách(?: hàng)?(?: tên(?: là)?)?|anh|chị|chú|cô|bác)\s+((?!(?:KH\s*\d|mới\b|cũ\b|số |điện thoại|SĐT|có |không |đem |mang |máy |hẹn |Dell\b|Asus\b|Lenovo\b|HP\b))[\p{L} ]{2,65}?)(?=[,.:\d]|\s+\[KH_1\]|\s+(?:KH\s*\d|số|điện thoại|SĐT|máy|Dell|Lenovo|HP|Asus|Acer|MacBook|mang|đem|bị|có|nhận|gửi|vệ sinh|thay)\b|$)";
    public static bool Sensitive(string text)=>Regex.IsMatch(text,@"mật\s*(?:khẩu|mã)|pass(?:word|code)?\b|cccd|căn cước|mã mở|mã pin|otp\b|cvv|tài khoản ngân hàng|số thẻ|\d{12,}",Ignore);
    public static bool Money(string text)=>Regex.IsMatch(Regex.Replace(text,@"\bchưa (?:báo giá|thu(?: tiền)?|cọc)\b","",Ignore),
        @"(?:\bcọc\b|thu tiền|hoàn tiền|chuyển khoản|báo giá|giảm giá|thanh toán|triệu|nghìn|ngàn|\bcủ\b|\d\s*(?:k\b|đ\b|đồng|vnđ|vnd|₫)|\b\d{1,3}(?:[.,]\d{3}){1,2}\b|\b\d{5,9}\b)",Ignore);
    public static string Phone(string raw)=>Regex.Replace(Regex.Replace(raw,@"\D",""),@"^84(?=\d{9}$)","0");
    public static bool GoodPhone(string phone)=>Regex.IsMatch(phone,@"^0[35789]\d{8}$");
    public static (string Safe,string Reference,string Name,bool Conflict) Mask(string input,string? separate)
    {
        if(string.IsNullOrWhiteSpace(input) || input.Length>3500 || Sensitive(input))
            throw new VoiceError("Hãy nhập mô tả ngắn, không kèm mật khẩu, căn cước hoặc thông tin thanh toán.");
        var text=Regex.Replace(RepairDictation.Numbers(input.Normalize()),@"\[[^\]]{1,60}\]"," ");
        text=Regex.Replace(text,@"\b(?:serial|s/n|mã máy|service tag)\s*[:#]?\s*[\w-]+","[SERIAL]",Ignore);
        var ids=new List<string>();
        string Capture(string raw)
        {
            var value=Regex.Replace(raw.ToUpperInvariant(),@"[ .-]","");
            ids.Add(value.StartsWith("KH")?value:Phone(value));
            return "[KH_1]";
        }
        if(!string.IsNullOrWhiteSpace(separate))
        {
            if(separate.Length>30 || !Regex.IsMatch(separate.Trim(),@"^(?:KH[\d -]{3,15}|\+?[\d .-]{8,22})$",Ignore))
                throw new VoiceError("Kiểm tra mã khách hàng hoặc số điện thoại nhập riêng.");
            Capture(separate.Trim());
        }
        text=Regex.Replace(text,@"\bKH\s*\d{3,12}\b|"+PhonePattern,m=>Capture(m.Value),Ignore);
        string name="";
        var conflict=false;
        text=Regex.Replace(text,@"\b(?:khách(?: hàng)?(?: mới)?(?: tên(?: là)?)?|tên khách(?: hàng)?|họ tên)\s*[:,-]?\s+(?=(?:anh|chị|chú|cô|bác)\s)", "khách ",Ignore);
        text=Regex.Replace(text,@"\b(?:khách(?: hàng)? mới(?: tên(?: là)?)?|khách hàng tên(?: là)?|tên khách hàng là|họ tên)\s*[:,-]?\s+", "khách ",Ignore);
        text=Regex.Replace(text,NamePattern,m=>{
            var current=m.Groups[1].Value.Trim();
            if(name!=""&&!string.Equals(name,current,StringComparison.OrdinalIgnoreCase))conflict=true;
            name=current;
            return "[TÊN]";
        },Ignore);
        text=Regex.Replace(text,@"(?:\d[ .-]*){8,}|[\w.+-]+@[\w.-]+","[ĐÃ CHE]");
        if(ids.Count>0 && !text.Contains("[KH_1]"))text="Nhận [KH_1]. "+text;
        return(text,ids.FirstOrDefault()??"",name,conflict||ids.Distinct().Count()>1);
    }
    public static Extraction Parse(string json)
    {
        try
        {
            if(json.Length>24000)throw new JsonException();
            var x=JsonSerializer.Deserialize<Extraction>(json,Strict) ?? throw new JsonException();
            if(x.Intent is not ("intake" or "supplement" or "other") || x.Devices.Length>10 || x.Clarify.Length>12 ||
                x.CustomerRef is not (null or "[KH_1]") || x.AppointmentPhrase?.Length>100 || x.MoneyPhrase?.Length>180 ||
                x.Clarify.Any(s=>s==null || s.Length>200))throw new JsonException();
            foreach(var d in x.Devices)
            {
                if(d==null || d.ModelSpoken?.Length>140 || d.ModelCandidate?.Length>140 ||
                    d.ReportedIssue?.Length>400 || d.RequestedWork?.Length>300 || d.Condition?.Length>350 ||
                    d.AccessoriesState is not ("not_mentioned" or "none" or "specified" or "unclear") ||
                    d.Accessories.Length+d.ExcludedAccessories.Length>12 ||
                    d.Accessories.Concat(d.ExcludedAccessories).Any(s=>string.IsNullOrWhiteSpace(s)||s.Length>60) ||
                    d.Accessories.Intersect(d.ExcludedAccessories,StringComparer.OrdinalIgnoreCase).Any() ||
                    (d.AccessoriesState is "not_mentioned" or "none" && d.Accessories.Length+d.ExcludedAccessories.Length>0))
                    throw new JsonException();
            }
            return x;
        }
        catch(JsonException){throw new VoiceError("Kết quả AI sai cấu trúc. Nhập tay hoặc thử lại.");}
    }
    public static DateTimeOffset? Appointment(string phrase,DateTimeOffset received)
    {
        var vn=received.ToOffset(TimeSpan.FromHours(7));
        var s=phrase.ToLowerInvariant().Replace("bốn giờ","4 giờ").Replace("tư giờ","4 giờ");
        DateTime day=vn.Date;
        if(s.Contains("hôm qua") || s.Contains("tuần"))return null;
        if(s.Contains("ngày kia") || s.Contains("mốt"))day=day.AddDays(2);
        else if(s.Contains("mai")) day=day.AddDays(1);
        else if(Regex.Match(s,@"\b\d{1,2}/\d{1,2}(?:/\d{4})?\b") is {Success:true} dm)
        {
            if(!DateTime.TryParseExact(dm.Value+(dm.Value.Length<=5?"/"+vn.Year:""),"d/M/yyyy",
                CultureInfo.InvariantCulture,DateTimeStyles.None,out day))return null;
        }
        else if(!s.Contains("nay"))return null;
        var t=Regex.Match(s,@"\b(\d{1,2})\s*(?:giờ|h|:)\s*(\d{1,2})?");
        if(!t.Success)return null;
        var hour=int.Parse(t.Groups[1].Value);
        var minute=t.Groups[2].Success?int.Parse(t.Groups[2].Value):s.Contains("rưỡi")?30:0;
        if(hour is >23 || minute>59)return null;
        if(hour<12 && (s.Contains("chiều") || s.Contains("tối"))) hour+=12;
        else if(hour is >0 and <12 && !s.Contains("sáng") && !s.Contains(':'))return null;
        var due=new DateTimeOffset(day.AddHours(hour).AddMinutes(minute),vn.Offset);
        return due>received?due.ToUniversalTime():null;
    }
    public static Draft Review(Extraction x,string safe,DateTimeOffset at,int days,Guid? customer,string name,string phone,bool newCustomer=false)
    {
        var fields=JsonSerializer.Serialize(new{x.Devices,x.Clarify},new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        if(x.Sensitive || Sensitive(fields) || Regex.IsMatch(fields,@"\[(?:SERIAL|TÊN|ĐÃ CHE)\]|(?:\d[ .-]*){8,}",Ignore) || Regex.IsMatch(fields,PhonePattern) || fields.Contains("[KH_"))
            throw new VoiceError("Xử lý riêng thông tin nhạy cảm trong PWA.");
        if(x.Intent=="other")throw new VoiceError("Chưa nhận ra yêu cầu tiếp nhận.");
        List<string> questions=[..x.Clarify];
        if(customer==null&&!newCustomer) questions.Add("Chọn đúng hồ sơ hoặc kiểm tra tên và SĐT khách.");
        if(x.Devices.Length==0)questions.Add("Cần thêm máy.");
        var machines=x.Devices.Select((d,index)=>{
            if(string.IsNullOrWhiteSpace(d.ModelSpoken)||string.IsNullOrWhiteSpace(d.RequestedWork)&&string.IsNullOrWhiteSpace(d.ReportedIssue)
                ||d.AccessoriesState=="unclear"||d.ModelSpoken!=null&&!safe.Contains(d.ModelSpoken,StringComparison.OrdinalIgnoreCase))
                questions.Add($"Kiểm tra máy {index+1}.");
            string accessories=d.AccessoriesState switch {
                "none"=>"Không kèm phụ kiện", "specified"=>string.Join(", ",d.Accessories.Concat(d.ExcludedAccessories.Select(a=>"Không kèm "+a))),
                _=>""
            };
            var grounded=d.ModelSpoken!=null && safe.Contains(d.ModelSpoken,StringComparison.OrdinalIgnoreCase);
            return new Machine(Guid.NewGuid(),grounded?d.ModelSpoken!:"",string.Join(" · ",new[]{d.ReportedIssue,d.RequestedWork}.Where(t=>!string.IsNullOrWhiteSpace(t))),
                accessories,d.Condition??"",!grounded?d.ModelSpoken??d.ModelCandidate:d.ModelCandidate!=d.ModelSpoken?d.ModelCandidate:null);
        }).ToArray();
        var due=x.AppointmentPhrase==null?at.AddDays(days):Appointment(x.AppointmentPhrase,at);
        if(x.AppointmentPhrase is {} phrase && !safe.Contains(phrase,StringComparison.OrdinalIgnoreCase) ||
            x.AppointmentPhrase==null && Regex.IsMatch(safe,@"\bhẹn\b",Ignore))due=null;
        if(due==null)questions.Add("Xác nhận lại ngày và giờ hẹn.");
        var finance=x.FinancialMention || x.MoneyPhrase!=null && !Regex.IsMatch(x.MoneyPhrase,@"^chưa (?:báo giá|thu(?: tiền)?|cọc)[.!]?$",Ignore) || Money(safe) || Money(fields);
        if(finance) questions.Insert(0,"Kiểm tra giá hoặc khoản thu trong biểu mẫu sửa chữa. AI chưa ghi tiền.");
        return new(Guid.NewGuid(),Guid.NewGuid(),finance?"finance_review":questions.Count>0?"clarify":"review",
            questions.Distinct().ToArray(),name,phone,customer,machines,due,x.AppointmentPhrase==null,safe,at.AddMinutes(5),newCustomer);
    }
}
