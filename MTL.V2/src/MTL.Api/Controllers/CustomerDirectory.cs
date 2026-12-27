using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MTL.Domain.Crm;
using MTL.Infrastructure.Persistence;

namespace MTL.Api.Controllers;

// Project the search keys only in SQL, inside the normal company/deletion filters.
// translate handles upper-case Vietnamese even on PostgreSQL databases using C collation.
internal static class CustomerDirectory
{
    private const string Accents = "àáảãạăằắẳẵặâầấẩẫậèéẻẽẹêềếểễệìíỉĩịòóỏõọôồốổỗộơờớởỡợùúủũụưừứửữựỳýỷỹỵđ";
    private const string Marks = "\u0300\u0301\u0303\u0309\u0323\u0302\u0306\u031b";
    internal static readonly string From = Accents + Accents.ToUpperInvariant() + Marks;
    internal static readonly string To = Fold(Accents + Accents);

    internal sealed class Match
    {
        public required Customer Customer { get; init; }
        public int Rank { get; init; }
    }

    internal static string Fold(string text) => Regex.Replace(
        string.Concat(text.Normalize(NormalizationForm.FormD).ToLowerInvariant().Replace('đ','d')
            .Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)), @"\s+", " ").Trim();

    public static IQueryable<Match> Search(IQueryable<Customer> customers, string? search, bool includeContacts)
    {
        var raw = search?.Trim() ?? "";
        if (raw.Length == 0) return customers.Select(c => new Match { Customer = c, Rank = 0 });
        var term = Fold(raw);
        var phone = Regex.IsMatch(raw, @"^\+?[0-9\s.()\-]+$") ? CustomerProfiles.Phone(raw) : null;
        if (phone != null && raw.StartsWith("+84") && phone.StartsWith("84") && phone.Length > 2)
            phone = "0" + phone[2..];
        var pattern = $"%{raw}%";
        var keys = customers.Select(c => new
        {
            Customer = c,
            Name = AppDbContext.RegexReplace(AppDbContext.Translate(c.FullName, From, To).ToLower(),
                @"[\s ]+", " ", "g").Trim(),
            Phone = AppDbContext.RegexReplace(AppDbContext.RegexReplace(c.Phone ?? "", "[^0-9]", "", "g"),
                @"^84([0-9]{9,10})$", @"0\1", "")
        });
        if (phone != null)
        {
            return keys.Where(x => x.Phone.Contains(phone) || x.Name.Contains(term) ||
                (includeContacts && (EF.Functions.ILike(x.Customer.Email!, pattern) || EF.Functions.ILike(x.Customer.Address!, pattern))))
                .Select(x => new Match { Customer = x.Customer, Rank = x.Phone == phone ? 0 : x.Name == term ? 1 :
                    x.Phone.StartsWith(phone) || x.Name.StartsWith(term) ? 2 : 3 });
        }
        if (term.Length == 0) return customers.Where(_ => false).Select(c => new Match { Customer = c, Rank = 0 });
        return keys.Where(x => x.Name.Contains(term) ||
            (includeContacts && (EF.Functions.ILike(x.Customer.Email!, pattern) || EF.Functions.ILike(x.Customer.Address!, pattern))))
            .Select(x => new Match { Customer = x.Customer, Rank = x.Name == term ? 1 : x.Name.StartsWith(term) ? 2 : 3 });
    }
}
