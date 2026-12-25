using System.Text.RegularExpressions;
using ActsValidator.Application.Providers;
using ActsValidator.Domain.Shared;
using ActsValidator.Domain.Shared.ValueObjects;
using ClosedXML.Excel;
using CSharpFunctionalExtensions;

namespace ActsValidator.Infrastructure.Providers;

public class ExcelProvider : IFileProvider
{
    private const int MaxErrors = 100;
    private static readonly Regex Summary = new(
        @"^(?:сальдо|остаток|оборот(?:ы)?|итог(?:о|и)?|всего)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static Result<Dictionary<string, IXLAddress>, ErrorList> GetHeaders(IXLWorksheet worksheet)
    {
        var searchRange = worksheet.Range(1, 1, 20, 20);
        
        var results = Constants.DiscrepancyFields.RequiredCells
            .Select(name => new
            {
                Name = name,
                Cell = searchRange.CellsUsed(c => c.Value.IsText && c.Value.GetText().Contains(name, StringComparison.OrdinalIgnoreCase))
                    .FirstOrDefault()
            })
            .ToList();
        
        var errors = results
            .Where(x => x.Cell == null)
            .Select(x => Error.Validation("header.not.found", $"Не найден заголовок «{x.Name}».", x.Name))
            .ToList();

        if (errors.Count > 0)
            return (ErrorList)errors;

        return results.ToDictionary(x => x.Name, x => x.Cell!.Address);
    }

    public Result<IEnumerable<CollationRow>, ErrorList> GetCollationRows(Stream file, bool reverse = false)
    {
        using var workbook = new XLWorkbook(file);
        
        var worksheet = workbook.Worksheet(1);
        var headersResult = GetHeaders(worksheet);
        
        if (headersResult.IsFailure)
            return headersResult.Error;

        var headers = headersResult.Value;
        
        var dateHeader = headers[Constants.DiscrepancyFields.Date];
        var debitHeader = headers[Constants.DiscrepancyFields.Debet];
        var creditHeader = headers[Constants.DiscrepancyFields.Credit];
        var documentHeader = headers[Constants.DiscrepancyFields.Document];
        
        var startIndex = headers.Values.Max(h => h.RowNumber);
        var lastRow = worksheet.LastRowUsed()!.RowNumber();
        
        var rows = new List<CollationRow>();
        var errors = new List<Error>();

        for (int i = startIndex + 1; i <= lastRow; i++)
        {
            var row = worksheet.Row(i);
            var dateCell = row.Cell(dateHeader.ColumnNumber);
            var debitCell = row.Cell(debitHeader.ColumnNumber);
            var creditCell = row.Cell(creditHeader.ColumnNumber);
            var document = row.Cell(documentHeader.ColumnNumber).Value.ToString().Trim();

            var hasDate = ActCellParser.TryDate(dateCell.Value, out var date);
            var emptyAmounts = ActCellParser.IsEmptyAmount(debitCell.Value)
                               && ActCellParser.IsEmptyAmount(creditCell.Value);

            if (!hasDate)
            {
                var label = dateCell.Value.ToString().Trim();
                
                if (Summary.IsMatch(label) || (label.Length == 0 && Summary.IsMatch(document)))
                    continue;
                
                if (emptyAmounts && !dateCell.Value.IsError && (document.Length == 0 || !label.Any(char.IsDigit)))
                    continue;
            }

            var before = errors.Count;
            
            if (!hasDate || date <= DateTime.MinValue || date > DateTime.UtcNow)
                errors.Add(CellError("collation.invalid.date", dateCell, "Проверьте дату операции."));

            if (ActCellParser.TryAmount(debitCell.Value, out var debit) == false)
                errors.Add(CellError("collation.invalid.amount", debitCell, "Не удалось прочитать сумму в дебете."));
            
            if (ActCellParser.TryAmount(creditCell.Value, out var credit) == false)
                errors.Add(CellError("collation.invalid.amount", creditCell, "Не удалось прочитать сумму в кредите."));
            
            if (emptyAmounts)
                errors.Add(CellError("collation.missing.amount", debitCell, "Заполните дебет или кредит операции."));

            if (errors.Count != before)
            {
                if (errors.Count > MaxErrors)
                {
                    errors.Add(Error.Validation(
                        "collation.error.limit",
                        $"Обнаружено более {MaxErrors} ошибок. " +
                        $"Проверка документа остановлена на строке {i}."));

                    break;
                }
                continue;
            }

            var isNegative = debit < 0 || credit < 0;
            
            if (isNegative != reverse)
                (debit, credit) = (credit, debit);

            var result = CollationRow.Create(i, date, Math.Abs(debit), Math.Abs(credit), document);
            
            if (result.IsFailure)
                return result.Error;

            rows.Add(result.Value);
        }

        if (errors.Count > 0)
            return (ErrorList)errors;

        if (rows.Count == 0)
            return (ErrorList)Error.Validation("collation.rows.not.found", "В акте не найдено операций для сверки.");

        return rows;
    }

    private static Error CellError(string code, IXLCell cell, string message) =>
        Error.Validation(code, $"{cell.Address} — {message}", cell.Address.ToString());
}
