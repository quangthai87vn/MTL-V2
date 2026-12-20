using System.Text;
using System.Text.RegularExpressions;

namespace MTL.Api.Voice;

// Only intake and correction bodies are dictation. Never infer a confirmation from their contents.
public sealed record ZaloIntakeCommand(string Verb,string Code,string Body)
{
    const RegexOptions Flags=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.Singleline;
    public static ZaloIntakeCommand? Parse(string raw,string botName)
    {
        if(raw.Length is 0 or >3500)return null;
        // Zalo and iOS can insert non-breaking spaces or an invisible boundary around a mention.
        // Match the verified display name first. Never scan free text for an embedded command.
        static string Normalize(string s)=>Regex.Replace(s.Normalize(NormalizationForm.FormC),
            @"[\p{Zs}\t\u200B\uFEFF]+"," ").Trim();
        var text=Normalize(raw);
        var mention="@"+Normalize(botName).TrimStart('@');
        if(mention.Length>1 && text.StartsWith(mention,StringComparison.OrdinalIgnoreCase) &&
            text.Length>mention.Length && char.IsWhiteSpace(text[mention.Length]))
            text=text[mention.Length..].TrimStart();
        else text=Regex.Replace(text,@"^@\S+\s+","");

        var pair=Regex.Match(text,@"\ALIÊN KẾT\s+([A-F0-9]{12})\z",Flags);
        if(pair.Success)return new("LIÊN KẾT",pair.Groups[1].Value.ToUpperInvariant(),"");
        var action=Regex.Match(text,@"\A(IN|LƯU|HỦY)\s+([0-9]{5})\z",Flags);
        if(action.Success)return new(action.Groups[1].Value.ToUpperInvariant(),action.Groups[2].Value,"");
        if(Regex.IsMatch(text,@"\AMẪU[.!?]?\z",Flags))return new("MẪU","","");

        var match=Regex.Match(text,@"\A(?:NHẬN|SỬA\s+(?<code>[0-9]{5}))(?:[\s,:;.\-–]+(?<body>.*))?\z",Flags);
        if(!match.Success)return null;
        var code=match.Groups["code"].Value;
        var body=match.Groups["body"].Value.Trim();
        if(code!="" && body.Length==0 || VoiceParser.Sensitive(body))return null;
        // iOS dictation may split a six-digit customer code into two groups.
        body=Regex.Replace(body,@"\bKH[ \u00a0]*(\d{3})[ \u00a0-]+(\d{3})\b(?![ \u00a0-]*\d)","KH$1$2",Flags);
        // Avoid reading "mã" as a customer's name when staff say "khách mã KH ...".
        body=Regex.Replace(body,@"\bkhách(?: hàng)?\s+mã\s+(?=KH\s*\d{3,12}\b)","",Flags);
        return new(code==""?"NHẬN":"SỬA",code,body);
    }

    public string? Channel(VoiceOptions o) => Verb switch
    {
        "VOICE" => o.ZaloVoice ? "ZaloVoice" : null,
        "NHẬN" when Body=="" && o.ZaloVoice => "ZaloVoice",
        "NHẬN" or "MẪU" => o.ZaloText ? "ZaloText" : null,
        _ => o.ZaloText ? "ZaloText" : o.ZaloVoice ? "ZaloVoice" : null
    };
}
