using System.Globalization;
using Invoiceflow.Api.Models;

namespace Invoiceflow.Api.Tests;

// The money maths on its own: no database, no web server
[Trait("Category", "Unit")]
public class InvoiceMathTests
{
    // Attributes can't hold decimals, so the cases are written as text
    static decimal D(string s) => decimal.Parse(s, CultureInfo.InvariantCulture);

    static Invoice With(decimal taxRate, params (decimal Quantity, decimal UnitPrice)[] lines) => new()
    {
        TaxRate = taxRate,
        LineItems = lines.Select((l, i) => new LineItem { Position = i + 1, Quantity = l.Quantity, UnitPrice = l.UnitPrice }).ToList(),
    };

    [Theory]
    [InlineData("2.345", "2.35")]   // banker's rounding would give 2.34
    [InlineData("2.355", "2.36")]
    [InlineData("0.005", "0.01")]   // banker's rounding would give 0.00
    [InlineData("10.125", "10.13")] // banker's rounding would give 10.12
    [InlineData("2.344", "2.34")]
    public void Halves_round_up_like_on_paper(string amount, string expected) =>
        Assert.Equal(D(expected), InvoiceMath.Round(D(amount)));

    [Theory]
    [InlineData("1.5", "33.33", "50.00")]  // 49.995
    [InlineData("3", "0.10", "0.30")]      // 0.30000000000000004 in floating point
    [InlineData("2.5", "19.99", "49.98")]  // 49.975
    [InlineData("0.25", "0.02", "0.01")]   // 0.005
    public void A_line_is_quantity_times_rate_to_the_cent(string quantity, string unitPrice, string expected) =>
        Assert.Equal(D(expected), InvoiceMath.LineAmount(D(quantity), D(unitPrice)));

    [Fact]
    public void Each_line_is_rounded_before_the_subtotal_so_the_lines_add_up()
    {
        // Three lines of 0.335 each show as 0.34 on the invoice, so the subtotal must be 1.02, not round(1.005) = 1.01
        var invoice = With(0m, (0.5m, 0.67m), (0.5m, 0.67m), (0.5m, 0.67m));
        InvoiceMath.Recalculate(invoice);

        Assert.Equal(1.02m, invoice.Subtotal);
        Assert.NotEqual(InvoiceMath.Round(3 * 0.335m), invoice.Subtotal);
    }

    [Theory]
    [InlineData("0.05", "15.00", "315.00")]
    [InlineData("0.13", "39.00", "339.00")] // an invoice saved under a different rate keeps it
    public void Tax_uses_the_rate_saved_on_the_invoice(string rate, string tax, string total)
    {
        var invoice = With(D(rate), (2m, 150m));
        InvoiceMath.Recalculate(invoice);

        Assert.Equal(300m, invoice.Subtotal);
        Assert.Equal(D(tax), invoice.Tax);
        Assert.Equal(D(total), invoice.Total);
    }

    [Fact]
    public void Tax_is_rounded_to_the_cent()
    {
        var invoice = With(0.05m, (1m, 10.10m)); // 0.505 tax
        InvoiceMath.Recalculate(invoice);

        Assert.Equal(0.51m, invoice.Tax);
        Assert.Equal(10.61m, invoice.Total);
    }

    [Fact]
    public void An_invoice_with_no_lines_is_zero()
    {
        var invoice = With(0.05m);
        InvoiceMath.Recalculate(invoice);

        Assert.Equal(0m, invoice.Subtotal);
        Assert.Equal(0m, invoice.Tax);
        Assert.Equal(0m, invoice.Total);
    }

    [Fact]
    public void A_thousand_random_invoices_all_add_up_to_the_cent()
    {
        var random = new Random(50); // a fixed seed: the same 1,000 invoices every run, so a failure can be repeated
        for (var n = 0; n < 1000; n++)
        {
            var lines = Enumerable.Range(0, random.Next(1, 8))
                .Select(_ => (random.Next(1, 10_001) / 100m, random.Next(0, 1_000_001) / 100m))
                .ToArray();
            var invoice = With(random.Next(0, 1_501) / 10_000m, lines); // any rate from 0% to 15%
            InvoiceMath.Recalculate(invoice);

            Assert.Equal(invoice.LineItems.Sum(li => InvoiceMath.LineAmount(li.Quantity, li.UnitPrice)), invoice.Subtotal);
            Assert.Equal(invoice.Subtotal + invoice.Tax, invoice.Total);
            Assert.Equal(invoice.Total, Math.Round(invoice.Total, 2)); // never a fraction of a cent
        }
    }

    [Theory]
    [InlineData(1, "INV-0001")]
    [InlineData(42, "INV-0042")]
    [InlineData(12345, "INV-12345")] // grows past four digits instead of wrapping round
    public void Numbers_are_padded_to_four_digits(int number, string expected) =>
        Assert.Equal(expected, InvoiceMath.FormatNumber(number));

    [Fact]
    public void The_largest_allowed_invoice_fits_the_database_column()
    {
        // decimal(18,2) holds up to 9,999,999,999,999,999.99. Even at a 100% tax rate, the cap is far inside it.
        var invoice = With(1m, (1m, InvoiceMath.MaxSubtotal));
        InvoiceMath.Recalculate(invoice);
        Assert.True(invoice.Total < 10_000_000_000_000_000m);
    }
}