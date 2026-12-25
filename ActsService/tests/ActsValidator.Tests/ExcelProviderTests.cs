using System.Data;
using System.Globalization;
using ActsValidator.Application.Abstractions;
using ActsValidator.Application.Collations.Commands.Create;
using ActsValidator.Application.Repositories;
using ActsValidator.Domain.Collations;
using ActsValidator.Domain.Shared;
using ActsValidator.Infrastructure.Providers;
using ActsValidator.Presentation.Extensions;
using ClosedXML.Excel;
using CSharpFunctionalExtensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ActsValidator.Tests;

public class ExcelProviderTests
{
    private static readonly DateTime Day = new(2025, 3, 5, 0, 0, 0, DateTimeKind.Utc);
    private readonly ExcelProvider _reader = new();

    [Theory]
    [InlineData("1500,50 ₽", 150050)]
    [InlineData("₽ 1500.50", 150050)]
    [InlineData("руб. 1 500,50", 150050)]
    [InlineData("1\u00a0500,5 РУБ", 150050)]
    [InlineData("1\u202f500.50 р.", 150050)]
    [InlineData("1 500 рублей", 150000)]
    [InlineData("1500 50", 150050)]
    [InlineData("1 500 50", 150050)]
    [InlineData("1 500", 150000)]
    [InlineData("1 234 567,89 RUB", 123456789)]
    [InlineData("1,500.50", 150050)]
    [InlineData("1.500,50", 150050)]
    [InlineData("0,01руб.", 1)]
    [InlineData("0", 0)]
    public void ReadsRublesIndependentlyOfServerCulture(string text, int kopecks)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        using var file = Book((Day, "№1", text, "—"));
        var row = Assert.Single(_reader.GetCollationRows(file).Value);
        Assert.Equal(kopecks / 100m, row.Debet);
        Assert.Equal(0m, row.Credit);
    }

    [Theory]
    [InlineData("1500 oowadwad")]
    [InlineData("текст 1500")]
    [InlineData("1500 $")]
    [InlineData("14,50,12")]
    [InlineData("15 00 20")]
    [InlineData("1,500")]
    [InlineData("1.500")]
    [InlineData("RUB 100 руб.")]
    [InlineData("−")]
    [InlineData("1e5")]
    [InlineData("150О")]
    [InlineData("99999999999999999999999999999999999999")]
    public void RejectsUnreadableOrMissingAmounts(string text)
    {
        using var file = Book((Day, "№1", text, ""));
        var failure = Assert.Single(_reader.GetCollationRows(file).Error);
        Assert.Equal("C2", failure.InvalidField);
        Assert.Equal(ErrorType.Validation, failure.ErrorType);
    }

    [Theory]
    [InlineData("5.3.25")]
    [InlineData("05/03/2025")]
    [InlineData("5-3-2025 9:05")]
    [InlineData("05.03.2025 19:30:45")]
    [InlineData("2025/03/05")]
    [InlineData("2025-03-05T07:09:10.123")]
    [InlineData("2025-03-05T23:59:59Z")]
    [InlineData("2025-03-05T00:01:00+03:00")]
    [InlineData("05 03 2025")]
    [InlineData("5 марта 2025 г.")]
    [InlineData("5 мар. 2025")]
    public void ReadsDayFirstAndYearFirstDates(string text)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        using var file = Book((text, "№1", 1500.50, "-"));
        var row = Assert.Single(_reader.GetCollationRows(file).Value);
        Assert.Equal(Day, row.Date);
        Assert.Equal(DateTimeKind.Utc, row.Date.Kind);
        Assert.Equal(1500.50m, row.Debet);
    }

    [Theory]
    [InlineData("31.02.2025")]
    [InlineData("13/30/2025")]
    [InlineData("не дата")]
    [InlineData("")]
    [InlineData("05.03")]
    [InlineData("05.03.2025 мусор")]
    public void RejectsUnrecognizedDatesEvenIfOtherRowsAreValid(string text)
    {
        using var file = Book((Day, "№1", 50, ""), (text, "№2", "", 100));
        var error = Assert.Single(_reader.GetCollationRows(file).Error);
        Assert.Equal("collation.invalid.date", error.Code);
        Assert.Equal("A3", error.InvalidField);
    }

    [Fact]
    public void KeepsLastRowAndSkipsBalanceTotalsAndSignatures()
    {
        using var file = Book(("Сальдо на начало", "", "1 000", ""),
            (Day.AddHours(18), "№1", "−1 500,50 ₽", "–"),
            ("", "Обороты за период", 100, "-"),
            ("", "Сальдо конечное", "", 100),
            ("Директор", "Подпись", "", ""),
            (Day, "№2", "", 200));
        var rows = _reader.GetCollationRows(file, reverse: true).Value.ToArray();
        Assert.Equal(new[] { 3, 7 }, rows.Select(x => x.SerialNumber));
        Assert.Equal(Day, rows[0].Date);
        Assert.Equal(1500.50m, rows[0].Debet);
        Assert.Equal(200m, rows[1].Debet);
    }

    [Fact]
    public void ReadsMultiLineHeaderAndSkipsOpeningBalance()
    {
        using var file = Book(true,
            ("", "Сальдо начальное", 42, ""), ("5 марта 2025", "№1", "", "1 500,50 ₽"));
        var row = Assert.Single(_reader.GetCollationRows(file).Value);
        Assert.Equal(1500.50m, row.Credit);
    }

    [Fact]
    public void RejectsEmptyTable()
    {
        using var file = Book(("Итого", "", 0, 0));
        Assert.Equal("collation.rows.not.found", Assert.Single(_reader.GetCollationRows(file).Error).Code);
    }

    [Fact]
    public void RejectsExcelErrorInAmount()
    {
        using var file = Book((Day, "№1", XLError.DivisionByZero, ""));
        Assert.Equal("C2", Assert.Single(_reader.GetCollationRows(file).Error).InvalidField);
    }

    [Fact]
    public async Task ReportsBothFilesAsBadRequestBeforeOpeningTransactionOrCharging()
    {
        using var first = Book(("31.02.2025", "№1", "100 абв", ""), (Day, "№2", 150, "oops"));
        using var second = Book((Day, "№1", "₽", ""));
        var services = new UnexpectedCalls();
        var handler = new CreateCollationHandler(services, services, _reader,
            NullLogger<CreateCollationHandler>.Instance, services);

        var result = await handler.Handle(new CreateCollationCommand(Guid.NewGuid(), "1.xlsx", "2.xlsx", first, second));
        Assert.Equal(new[] { "A2", "C2", "D3", "C2" }, result.Error.Select(e => e.InvalidField));
        Assert.Contains("Акт 1", result.Error.First().Message);
        Assert.Contains("Акт 2", result.Error.Last().Message);
        Assert.Equal(400, Assert.IsType<ObjectResult>(result.Error.ToResponse()).StatusCode);
    }

    private static MemoryStream Book(params (XLCellValue date, string doc, XLCellValue debit, XLCellValue credit)[] rows) =>
        Book(false, rows);

    private static MemoryStream Book(bool multilineHeader,
        params (XLCellValue date, string doc, XLCellValue debit, XLCellValue credit)[] rows)
    {
        using var book = new XLWorkbook();
        var sheet = book.Worksheets.Add("Акт");
        sheet.Cell(1, 1).Value = "Дата";
        sheet.Cell(1, 2).Value = "Документ";
        var n = multilineHeader ? 3 : 1;
        sheet.Cell(n, 3).Value = "Дебет";
        sheet.Cell(n, 4).Value = "Кредит";
        foreach (var row in rows)
        {
            n++;
            sheet.Cell(n, 1).Value = row.date;
            sheet.Cell(n, 2).Value = row.doc;
            sheet.Cell(n, 3).Value = row.debit;
            sheet.Cell(n, 4).Value = row.credit;
        }
        var file = new MemoryStream();
        book.SaveAs(file);
        file.Position = 0;
        return file;
    }

    private sealed class UnexpectedCalls : IUnitOfWork, IAppRepository, IGreeterService
    {
        public Task<IDbTransaction> BeginTransaction(CancellationToken token) => throw new InvalidOperationException();
        public Task SaveChanges(CancellationToken token) => throw new InvalidOperationException();
        public Guid AddCollation(Collation collation) => throw new InvalidOperationException();
        public Task<UnitResult<ErrorList>> MakeAction(Guid userId, CancellationToken token) => throw new InvalidOperationException();
    }
}
