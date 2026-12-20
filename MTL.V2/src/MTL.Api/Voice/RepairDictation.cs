using System.Globalization;
using System.Text.RegularExpressions;
using MTL.Domain.Sales;
using MTL.Api.Controllers;

namespace MTL.Api.Voice;

public sealed record IntakePrice(Guid ServiceTypeId,string Name,decimal? Amount);

// Service IDs and amounts come from the active catalog and explicit words in the
// transcript. Neither model output nor the confirmation utterance can set prices.
public static class RepairDictation
{
    const RegexOptions I=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
    const string Digits=@"không|một|hai|ba|bốn|năm|sáu|bảy|tám|chín";
    static string Digit(string word)=>Array.IndexOf(Digits.Split('|'),word.ToLowerInvariant()).ToString(CultureInfo.InvariantCulture);
    public static string Numbers(string text)=>Regex.Replace(text,
        @"(?<![\p{L}\d])(?:(?:"+Digits+@"|\d+)[\s.-]+){1,11}(?:"+Digits+@"|\d+)(?![\p{L}\d])",m=>{
            var n=string.Concat(Regex.Split(m.Value,@"[\s.-]+").Select(w=>char.IsDigit(w[0])?w:Digit(w)));
            return VoiceParser.GoodPhone(n)?n:m.Value;
        },I);

    public static bool PrintCommand(string text,string? code)
    {
        if(code==null || !Regex.IsMatch(code,@"^[0-9]{5}$"))return false;
        var m=Regex.Match(text.Trim().Normalize(),@"\Axác nhận in(?: mã)?[ ,:]+(?<n>(?:[0-9]|"+Digits+@")(?:[ .-]*(?:[0-9]|"+Digits+@")){4})[.!]?\z",I);
        if(!m.Success)return false;
        var n=Regex.Replace(m.Groups["n"].Value,@"\p{L}+",w=>Digit(w.Value));
        return Regex.Replace(n,@"[ .-]","")==code;
    }

    const string Ones=@"một|hai|ba|bốn|năm|sáu|bảy|tám|chín";
    const string Units=@"một|mốt|hai|ba|bốn|tư|năm|lăm|sáu|bảy|tám|chín";
    const string Tens=@"(?:mười|(?:"+Ones+@") mươi)(?: (?:"+Units+@"))?";
    const string Small=@"(?:[1-9]\d{0,2}|(?:"+Ones+@") trăm(?: (?:("+Tens+@")|(?:lẻ|linh) (?:"+Ones+@")))?|"+Tens+"|"+Ones+")";
    const string Currency=@"(?:đồng|vnd|đ|₫)";
    const string Thousand=@"(?:nghìn|ngàn|k)";
    static readonly Regex Price=new(
        @"^[\s,:]*(?:(?:giá|hết|phí|tiền|là|giá là)\s*[:=]?\s*)?(?<price>"+
        @"(?<mill>"+Small+@")\s*triệu(?:\s+(?:(?<half>rưỡi)|(?<extra>"+Small+@")\s*"+Thousand+@"))?"+
        @"|(?<k>"+Small+@")\s*"+Thousand+
        @"|(?<vnd>[1-9]\d{0,2}(?:[., ]\d{3}){1,2}|[1-9]\d{3,8}|0\s*"+Currency+@"|miễn phí))"+
        @"(?:\s*"+Currency+@")?(?![\p{L}\d]|[.,]\d|\s*(?:\d|triệu|nghìn|ngàn|rưỡi|trăm|mươi|mười|"+Ones+@")\b)",I,TimeSpan.FromMilliseconds(200));
    static int SmallNumber(string value)
    {
        if(int.TryParse(value,out var number))return number;
        int total=0,last=0;
        foreach(var w in value.ToLowerInvariant().Split(' '))
            switch(w)
            {
                case "trăm":total+=last*100;last=0;break;
                case "mười":total+=10;break;
                case "mươi":total+=last*10;last=0;break;
                case "lẻ":case "linh":break;
                default:last=w switch {"mốt"=>1,"tư"=>4,"lăm"=>5,_=>int.Parse(Digit(w))};break;
            }
        return total+last;
    }
    static decimal Amount(Match m)
    {
        int Part(string key)=>m.Groups[key].Success?SmallNumber(m.Groups[key].Value):0;
        if(m.Groups["vnd"].Success)
        {
            var digits=Regex.Replace(m.Groups["vnd"].Value,@"\D","");
            return digits==""?0:decimal.Parse(digits,CultureInfo.InvariantCulture);
        }
        return Part("mill")*1000000m+(Part("extra")+Part("k"))*1000m+(m.Groups["half"].Success?500000m:0);
    }

    public sealed record Selection(int Position,IntakePrice Price);
    public sealed record Parsed(string Text,List<Selection> Items,bool NeedsReview);

    public static Parsed Parse(string safe,IReadOnlyList<ServiceType> catalog)
    {
        var names=new Dictionary<string,List<ServiceType>>(StringComparer.OrdinalIgnoreCase);
        foreach(var service in catalog.Where(s=>s.IsActive))
        {
            var alias=service.Code switch {
                "THAY-LCD"=>"màn hình","THAY-PHIM"=>"phím","FAN"=>"quạt","SUA-MAINBOARD"=>"main",
                "PHAN-MEM"=>"cài win","VE-SINH"=>"vệ sinh máy","POWER"=>"nguồn",_=>null
            };
            foreach(var name in new[]{service.Name.Trim(),alias}.Where(n=>!string.IsNullOrEmpty(n)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if(!names.TryGetValue(name!,out var list))names.Add(name!,list=[]);
                list.Add(service);
            }
        }
        List<Selection> items=[];
        if(names.Count==0)return new(safe,items,false);
        var pattern=@"\b(?<verb>(?:dịch vụ|thay|sửa|làm|nâng cấp|cài đặt)\s+)?(?<name>"+
            string.Join('|',names.Keys.OrderByDescending(n=>n.Length).Select(Regex.Escape))+@")\b";
        var text=safe.ToCharArray();
        bool review=false;
        foreach(Match m in Regex.Matches(safe,pattern,I,TimeSpan.FromMilliseconds(250)))
        {
            var name=m.Groups["name"].Value;
            var rows=names[name];
            var after=m.Index+m.Length;
            var p=Price.Match(safe[after..]);
            if(!p.Success && !m.Groups["verb"].Success && !Regex.IsMatch(name,@"^(vệ sinh|cài win)",I))continue;
            if(rows.Count!=1 || Regex.IsMatch(safe[..m.Index],@"\b(?:không|hủy|chưa|đừng|bỏ|khỏi|hay|hoặc)(?:\s+\p{L}+){0,2}\s*$",I))
            {review=true;continue;}
            var row=rows[0];
            if(!p.Success && row.Code is "LAPTOP" or "PC")continue;
            if(p.Success)
            {
                // Do not accept a prefix of an incomplete number, range or correction.
                if(Regex.IsMatch(safe[(after+p.Length)..],@"^\s*(?:[-–/]\s*\d|\d|(?:đến|tới|hay|hoặc|trăm|mươi|rưỡi)\b)",I))
                    review=true;
                Array.Fill(text,' ',after,p.Length);
            }
            items.Add(new(m.Index,new(row.Id,row.Name,p.Success?Amount(p):null)));
        }
        var clean=new string(text);
        if(items.Count>0 && Regex.IsMatch(clean,@"\b(?:cọc|đã thu|đã trả|đã nhận tiền|trả trước|khuyến mãi|giảm|tổng cộng|tạm ứng|chuyển khoản|không phải|đính chính)\b|\b\d{1,3}[.,]\d{3}\b",I))
            review=true;
        return new(clean,items,review);
    }

    public static CreateRepairServiceRequest[] ValidateLines(IntakePrice[]? saved,IntakePrice[]? supplied,bool canComplete)
    {
        saved??=[];
        supplied??=[];
        if(saved.Length!=supplied.Length)throw new VoiceError("Danh sách dịch vụ đã thay đổi.");
        return saved.Select((line,i)=>{
            var input=supplied[i];
            if(input.ServiceTypeId!=line.ServiceTypeId || input.Amount is not decimal price ||
                price<0 || price>999999999 || decimal.Truncate(price)!=price ||
                (line.Amount==null ? !canComplete : line.Amount!=price))
                throw new VoiceError("Kiểm tra lại giá từng dịch vụ trước khi lưu.");
            return new CreateRepairServiceRequest(line.ServiceTypeId,price,null,"3 tháng");
        }).ToArray();
    }

    public static Draft? CompletePrice(Draft draft,string answer)
    {
        // A price reply fills one previously empty slot and never replaces an existing quote.
        var m=Regex.Match(answer.Trim(),@"^(?:máy\s+([1-9]|10)\s+)?(.+)$",I);
        if(!m.Success || draft.Devices.Length>1&&!m.Groups[1].Success)return null;
        int i=m.Groups[1].Success?int.Parse(m.Groups[1].Value)-1:0;
        if(i>=draft.Devices.Length)return null;
        var machine=draft.Devices[i];
        var services=machine.Services??[];
        var body=m.Groups[2].Value;
        var index=Array.FindIndex(services,s=>s.Amount==null && body.StartsWith(s.Name,StringComparison.OrdinalIgnoreCase));
        if(index<0)return null;
        var rest=body[services[index].Name.Length..].TrimEnd('.','!',' ');
        var price=Price.Match(rest);
        if(!price.Success || price.Length!=rest.Length)return null;
        var updated=services.ToArray();
        updated[index]=services[index] with {Amount=Amount(price)};
        var devices=draft.Devices.ToArray();
        devices[i]=machine with {Services=updated};
        var questions=draft.Questions.Where(q=>q!=$"Máy {i+1} · {updated[index].Name} bao nhiêu tiền?").ToArray();
        return draft with {Devices=devices,Questions=questions,State=questions.Length==0?"review":"clarify"};
    }

    public static Draft Apply(Draft draft,Parsed parsed)
    {
        if(parsed.Items.Count==0 && !parsed.NeedsReview)return draft;
        var machines=draft.Devices;
        var positions=new List<int>();
        var review=parsed.NeedsReview || draft.State=="finance_review" || machines.Length==0;
        int start=0;
        foreach(var machine in machines)
        {
            var index=machine.Model==""?-1:parsed.Text.IndexOf(machine.Model,start,StringComparison.OrdinalIgnoreCase);
            if(index<0){review=true;break;}
            positions.Add(index);start=index+machine.Model.Length;
        }
        var lines=machines.Select(_=>new List<IntakePrice>()).ToArray();
        if(!review)foreach(var s in parsed.Items)
        {
            int index=machines.Length==1?0:positions.FindLastIndex(x=>x<=s.Position);
            if(index<0 || lines[index].Any(p=>p.ServiceTypeId==s.Price.ServiceTypeId)){review=true;break;}
            lines[index].Add(s.Price);
        }
        if(review)return draft with {State="finance_review",Questions=["Kiểm tra lại dịch vụ và số tiền trong phiếu 5 bước.",..draft.Questions]};
        var result=machines.Select((m,i)=>m with {Services=lines[i].ToArray()}).ToArray();
        var missing=lines.SelectMany((ls,i)=>ls.Where(l=>l.Amount==null).Select(l=>$"Máy {i+1} · {l.Name} bao nhiêu tiền?")).ToArray();
        return draft with {Devices=result,State=missing.Length>0?"clarify":draft.State,Questions=[..draft.Questions,..missing]};
    }
}
