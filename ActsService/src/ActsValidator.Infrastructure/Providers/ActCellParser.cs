using System.Globalization;
using System.Text.RegularExpressions;
using ClosedXML.Excel;

namespace ActsValidator.Infrastructure.Providers;

internal static class ActCellParser
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo("ru-RU");
    private static readonly Regex Spaces = new(@"\p{Zs}+");
    private const string Ruble = @"(?:₽|руб\.?|р\.?|рубль|рубля|рублей|RUB)";
    
    private static readonly Regex Amount = new(
        $@"\A (?<prefix>{Ruble})? [ ]* (?<sign>[-+−]?) [ ]*" +
        @"(?:
              (?<whole>[0-9]+|[0-9]{1,3}(?:[ ][0-9]{3})+) (?:[., ](?<fraction>[0-9]{1,2}))?
            | (?<whole>[0-9]{1,3}(?:\.[0-9]{3})+) , (?<fraction>[0-9]{1,2})
            | (?<whole>[0-9]{1,3}(?:,[0-9]{3})+) \. (?<fraction>[0-9]{1,2})
          )" +
        $@"[ ]* (?<suffix>{Ruble})? \z",
        RegexOptions.IgnorePatternWhitespace | RegexOptions.IgnoreCase |
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly string[] DateFormats =
        (from date in new[]
         {
             "d.M.yyyy", "d.M.yy", "d'/'M'/'yyyy", "d'/'M'/'yy", "d-M-yyyy", "d-M-yy",
             "yyyy-M-d", "yyyy'/'M'/'d", "yyyy.M.d", "d MMMM yyyy", "d MMM yyyy", "d M yyyy"
         }
         from time in new[] { "", " H:mm", " H:mm:ss", " H:mm:ss.FFFFFFF" }
         select date + time).ToArray();

    private static readonly string[] IsoFormats =
        ["yyyy-MM-dd'T'HH:mmK", "yyyy-MM-dd'T'HH:mm:ssK", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK"];

    public static bool IsEmptyAmount(XLCellValue value) =>
        value.IsBlank || value.IsText && value.GetText().Trim() is "" or "-" or "–" or "—" or "−";

    public static bool TryAmount(XLCellValue value, out decimal amount)
    {
        amount = 0m;
        
        if (IsEmptyAmount(value))
            return true;

        if (value.IsNumber)
        {
            try
            {
                amount = Convert.ToDecimal(value.GetNumber());
                return amount == decimal.Round(amount, 2);
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        if (!value.IsText)
            return false;

        var match = Amount.Match(Spaces.Replace(value.GetText().Trim(), " "));
        if (!match.Success || match.Groups["prefix"].Success && match.Groups["suffix"].Success)
            return false;

        var whole = match.Groups["whole"].Value.Replace(" ", "").Replace(",", "").Replace(".", "");
        var fraction = match.Groups["fraction"].Value.PadRight(2, '0');

        if (!decimal.TryParse(whole + fraction, NumberStyles.None, CultureInfo.InvariantCulture, out var kopecks))
            return false;

        amount = match.Groups["sign"].Value is "-" or "−" ? -kopecks / 100m : kopecks / 100m;
        
        return true;
    }

    public static bool TryDate(XLCellValue value, out DateTime date)
    {
        date = default;
        
        if (value.IsDateTime)
            date = value.GetDateTime();
        else if (value.IsText)
        {
            var text = Spaces.Replace(value.GetText().Trim(), " ");
            
            if (text.Contains('T'))
            {
                if (!DateTimeOffset.TryParseExact(text, IsoFormats, CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out var timestamp))
                    return false;
                
                date = timestamp.Date;
            }
            else
            {
                text = Regex.Replace(text, @"(?<=\d) ?г\.?(?= |$)", "", RegexOptions.IgnoreCase);
                
                if (!DateTime.TryParseExact(text, DateFormats, Russian, DateTimeStyles.None, out date))
                    return false;
            }
        }
        else
            return false;
        
        date = DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
        
        return true;
    }
}
