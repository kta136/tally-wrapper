using ShowroomBilling.Contracts.Bills;
using ShowroomBilling.Contracts.Settings;
using ShowroomBilling.Printing;

namespace ShowroomBilling.Tests;

/// <summary>
/// Smoke tests for <see cref="BillPrintRenderer"/>: run QuestPDF end-to-end on
/// representative inputs and assert non-empty PDF output. Visual parity is verified
/// manually against V1 during smoke testing; these tests only guard against regressions
/// that break composition entirely.
/// </summary>
public class BillDocumentRenderTests
{
    private static readonly BillPrintRenderer Renderer = new();

    [Theory]
    // The taxable value and the two taxes, each rounded to the paisa, come to
    // 100.01 for lines of 100.00. The stored round-off is -0.01, but against
    // the figures the summary prints there is nothing to round.
    [InlineData(100.00, 97.09, 0, 2.92, -0.01, 100, 0)]
    [InlineData(100.40, 97.48, 0, 2.92, -0.40, 100, -0.40)]
    [InlineData(1000.00, 970.87, 100.25, 29.13, 0.25, 900, 0.25)]
    // Bank charges are a line of the summary too: 1,000 − 100.25 + 50.40 = 950.15, rounded down.
    [InlineData(1000.00, 970.87, 100.25, 29.13, -0.15, 950, -0.15, 50.40)]
    public void The_summarys_round_off_takes_the_figures_above_it_to_the_total(
        double itemsTotal, double subtotal, double discount, double tax, double storedRoundOff, double grandTotal, double printed,
        double bankCharges = 0)
    {
        var totals = new BillTotalsDto(
            (decimal)subtotal, (decimal)discount, (decimal)tax, (decimal)storedRoundOff, (decimal)grandTotal, (decimal)bankCharges);

        var roundOff = BillDocument.SummaryRoundOff((decimal)itemsTotal, totals);

        Assert.Equal((decimal)printed, roundOff);
        // What the customer adds up by hand comes to the total printed below it.
        Assert.Equal(totals.GrandTotal, (decimal)itemsTotal - totals.DiscountTotal + totals.BankCharges + roundOff);
    }

    [Fact]
    public void The_weight_total_adds_grams_and_carats_apart()
    {
        var total = BillDocument.WeightTotal([(0.5m, "ct"), (22.345m, "g"), (3.5m, "gm"), (0.25m, "CT")]);

        // Grams first, each in the unit its first line printed; "g" and "gm" are both grams.
        Assert.Equal(["25.845g", "0.750ct"], total);
    }

    [Fact]
    public void The_weight_total_of_a_column_without_weights_is_empty()
    {
        Assert.Empty(BillDocument.WeightTotal([]));
        Assert.Equal(["26g"], BillDocument.WeightTotal([(22.5m, "g"), (3.5m, "g")]));
    }

    [Fact]
    public void GeneratePdf_renders_one_page_per_copy()
    {
        var content = MinimalContent();
        var options = PrintDocumentOptions.ForInvoice(
            content,
            new[] { CopyLabel.Original, CopyLabel.Duplicate, CopyLabel.Triplicate });

        var pages = Renderer.GeneratePageImages(options, imageDpi: 72);

        Assert.Equal(3, pages.Count);
    }

    [Fact]
    public void GeneratePdf_empty_copies_falls_back_to_original()
    {
        var options = PrintDocumentOptions.ForInvoice(MinimalContent(), Array.Empty<CopyLabel>());

        var pages = Renderer.GeneratePageImages(options, imageDpi: 72);

        Assert.Single(pages);
    }

    [Fact]
    public void GeneratePdf_fills_single_page_when_items_are_few()
    {
        // Page-fill guard: the dynamic spacer between items and summary must not
        // push a 1-item bill onto a second page.
        var options = PrintDocumentOptions.ForInvoice(MinimalContent(), new[] { CopyLabel.Original });

        var pages = Renderer.GeneratePageImages(options, imageDpi: 72);

        Assert.Single(pages);
    }

    [Fact]
    public void GeneratePdf_keeps_near_limit_bill_on_single_page()
    {
        // Regression guard for dynamic page-fill: a 12-item bill with terms + bank
        // populated currently fits on one A4 page. The spacer must not mis-size and
        // bump anything to page 2.
        var options = PrintDocumentOptions.ForInvoice(ContentWithLines(12), new[] { CopyLabel.Original });

        var pages = Renderer.GeneratePageImages(options, imageDpi: 72);

        Assert.Single(pages);
    }

    /// <summary>
    /// A representative invoice with every block filled in. Set
    /// <c>TALLYWRAPPER_PRINT_SAMPLES</c> to a folder to keep this PDF and the
    /// overflowing one below, to look at after a layout change.
    /// </summary>
    [Fact]
    public void Sample_invoice_renders()
    {
        var layout = StructuredLayout() with
        {
            WatermarkBytes = ManualWatermark(),
            WatermarkOpacity = 0.15f,
            WatermarkOffsetXMm = 45,
            WatermarkOffsetYMm = 88.5f,
            WatermarkWidthMm = 120,
            WatermarkHeightMm = 120
        };
        var options = PrintDocumentOptions.ForInvoice(
            RichContent(),
            new[] { CopyLabel.Original, CopyLabel.Duplicate },
            layout);
        var pdf = Renderer.GeneratePdf(options);

        AssertPdfMagic(pdf);
        KeepSample("sample_invoice.pdf", pdf);
    }

    /// <summary>The same invoice with bank charges, kept as <c>sample_invoice_bank_charges.pdf</c>.</summary>
    [Fact]
    public void Sample_invoice_with_bank_charges_renders()
    {
        var content = RichContent();
        // Worked out as the Invoice tab does, so the summary adds up: the items with GST,
        // 3,000 off, 6,200 of bank charges on, to the rupee.
        var totals = ShowroomBilling.Application.Bills.BillCalculator.BuildTotals(
            content.Lines.Sum(line => line.LineTotal), discount: 3000m, bankCharges: 6200m);
        content = content with
        {
            Totals = new BillTotalsDto(
                totals.SubtotalBase, totals.Discount, totals.Cgst + totals.Sgst, totals.RoundOff, totals.GrandTotal, totals.BankCharges),
        };

        var pdf = Renderer.GeneratePdf(PrintDocumentOptions.ForInvoice(content, [CopyLabel.Original], StructuredLayout()));

        AssertPdfMagic(pdf);
        KeepSample("sample_invoice_bank_charges.pdf", pdf);
    }

    /// <summary>
    /// The same invoice with its diamond weighed in carats, kept as
    /// <c>sample_invoice_carats.pdf</c>: the Net Wt total prints a grams line and a carats line.
    /// </summary>
    [Fact]
    public void Sample_invoice_with_carats_renders()
    {
        var content = RichContent();
        content = content with
        {
            Lines = [content.Lines[0], content.Lines[1] with { Quantity = 0.500m, Unit = "ct", GrossWeight = 0.500m }],
        };

        var pdf = Renderer.GeneratePdf(PrintDocumentOptions.ForInvoice(content, [CopyLabel.Original], StructuredLayout()));

        AssertPdfMagic(pdf);
        KeepSample("sample_invoice_carats.pdf", pdf);
    }

    /// <summary>A bill of one item, kept as <c>sample_invoice_one_item.pdf</c>: its items table has no Total row.</summary>
    [Fact]
    public void Sample_invoice_with_one_item_renders()
    {
        var line = RichContent().Lines[0];
        var totals = ShowroomBilling.Application.Bills.BillCalculator.BuildTotals(line.LineTotal, discount: 0m, bankCharges: 0m);
        var content = RichContent() with
        {
            Lines = [line],
            Totals = new BillTotalsDto(
                totals.SubtotalBase, totals.Discount, totals.Cgst + totals.Sgst, totals.RoundOff, totals.GrandTotal, totals.BankCharges),
        };

        var pdf = Renderer.GeneratePdf(PrintDocumentOptions.ForInvoice(content, [CopyLabel.Original], StructuredLayout()));

        AssertPdfMagic(pdf);
        KeepSample("sample_invoice_one_item.pdf", pdf);
    }

    [Fact]
    public void Overflowing_sample_invoice_renders()
    {
        var layout = StructuredLayout() with
        {
            WatermarkBytes = ManualWatermark(),
            WatermarkOpacity = 0.15f,
            WatermarkOffsetXMm = 45,
            WatermarkOffsetYMm = 88.5f,
            WatermarkWidthMm = 120,
            WatermarkHeightMm = 120
        };
        var pdf = Renderer.GeneratePdf(PrintDocumentOptions.ForInvoice(
            ContentWithLines(60),
            [CopyLabel.Original],
            layout));

        AssertPdfMagic(pdf);
        KeepSample("sample_invoice_overflow.pdf", pdf);
    }

    private static void KeepSample(string fileName, byte[] pdf)
    {
        var folder = Environment.GetEnvironmentVariable("TALLYWRAPPER_PRINT_SAMPLES");
        if (string.IsNullOrWhiteSpace(folder))
        {
            return;
        }

        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, fileName), pdf);
    }

    [Fact]
    public void GeneratePdf_respects_font_size_and_margin_clamps()
    {
        // Wildly out-of-range values should still render (clamped internally).
        var layout = new PrintLayoutOptions(
            MarginLeftMm: -10f, MarginTopMm: 99f, MarginRightMm: 0f, MarginBottomMm: 99f,
            InvoiceFontSize: 2, TermsFontSize: 99);
        var options = PrintDocumentOptions.ForInvoice(MinimalContent(), new[] { CopyLabel.Original }, layout);

        var pdf = Renderer.GeneratePdf(options);

        AssertPdfMagic(pdf);
    }

    [Theory]
    [InlineData(PrintPageDensity.Compact)]
    [InlineData(PrintPageDensity.Standard)]
    [InlineData(PrintPageDensity.Comfortable)]
    public void GeneratePdf_renders_all_density_modes(string density)
    {
        var layout = StructuredLayout() with { PageDensity = density };

        var pdf = Renderer.GeneratePdf(PrintDocumentOptions.ForInvoice(
            RichContent(),
            [CopyLabel.Original],
            layout));

        AssertPdfMagic(pdf);
    }

    [Fact]
    public void GeneratePdf_renders_reordered_hidden_spaced_sections_with_zero_border()
    {
        var sections = PrintLayoutSectionKeys.All
            .Reverse()
            .Select(key => new PrintSectionLayoutOptions(
                key,
                IsVisible: !PrintLayoutSectionKeys.Optional.Contains(key),
                SpacingBeforeMm: 0.5f,
                SpacingAfterMm: 0.5f))
            .ToArray();
        var layout = StructuredLayout() with
        {
            InvoiceBorderThicknessPt = 0,
            BottomPinnedFromSectionKey = PrintLayoutSectionKeys.Totals,
            Sections = sections
        };

        var pdf = Renderer.GeneratePdf(PrintDocumentOptions.ForInvoice(
            RichContent(),
            [CopyLabel.Original],
            layout));

        AssertPdfMagic(pdf);
    }

    [Theory]
    [MemberData(nameof(WatermarkImages))]
    public void GeneratePdf_renders_png_and_jpeg_watermarks(string _, byte[] watermarkBytes)
    {
        var layout = StructuredLayout() with
        {
            WatermarkBytes = watermarkBytes,
            WatermarkOpacity = 0.15f,
            WatermarkOffsetXMm = 45,
            WatermarkOffsetYMm = 88.5f,
            WatermarkWidthMm = 120,
            WatermarkHeightMm = 120
        };

        var pdf = Renderer.GeneratePdf(PrintDocumentOptions.ForInvoice(
            RichContent(),
            [CopyLabel.Original],
            layout));

        AssertPdfMagic(pdf);
    }

    [Fact]
    public void Watermark_repeats_without_breaking_overflowing_multiple_copies()
    {
        var layout = StructuredLayout() with
        {
            WatermarkBytes = PngWatermark,
            WatermarkOpacity = 0.22f
        };

        var pages = Renderer.GeneratePageImages(
            PrintDocumentOptions.ForInvoice(
                ContentWithLines(24),
                [CopyLabel.Original, CopyLabel.Duplicate],
                layout),
            imageDpi: 72);

        Assert.True(pages.Count >= 2);
        Assert.All(pages, page => Assert.True(page.Length > 100));
    }

    [Fact]
    public void Missing_or_zero_opacity_watermark_never_blocks_rendering()
    {
        var noBytes = StructuredLayout() with { WatermarkBytes = null, WatermarkOpacity = 0.2f };
        var zeroOpacity = StructuredLayout() with { WatermarkBytes = PngWatermark, WatermarkOpacity = 0 };

        AssertPdfMagic(Renderer.GeneratePdf(PrintDocumentOptions.ForInvoice(
            MinimalContent(), [CopyLabel.Original], noBytes)));
        AssertPdfMagic(Renderer.GeneratePdf(PrintDocumentOptions.ForInvoice(
            MinimalContent(), [CopyLabel.Original], zeroOpacity)));
    }

    private static BillPrintContent MinimalContent() => new(
        InvoiceNumber: "TEST/001",
        BillDate: new DateOnly(2026, 4, 23),
        PartyName: "Walk-in Customer",
        PartyGstin: null,
        PartyPhone: null,
        PartyAddress: null,
        Payment: "Cash",
        Lines: new[]
        {
            new BillLineItemDto(
                ItemName: "Gold Chain",
                HsnCode: "7113",
                Quantity: 10.500m,
                Unit: "g",
                Rate: 6000m,
                LineTotal: 63000m,
                Karat: "22K",
                RawJson: null),
        },
        Totals: new BillTotalsDto(
            Subtotal: 63000m,
            DiscountTotal: 0m,
            TaxTotal: 1890m,
            RoundOff: 0m,
            GrandTotal: 64890m),
        Notes: null,
        Company: SampleCompany(withBank: false));

    private static BillPrintContent RichContent() => new(
        InvoiceNumber: "RICH/42",
        BillDate: new DateOnly(2026, 4, 23),
        PartyName: "Mrs. Sharma",
        PartyGstin: "29AAAA0000A1Z5",
        PartyPhone: "+91 98765 43210",
        PartyAddress: "12, MG Road, Bengaluru",
        Payment: "Credit and debit",
        Lines: new[]
        {
            new BillLineItemDto(
                ItemName: "Gold Necklace",
                HsnCode: null,
                Quantity: 22.345m,
                Unit: "g",
                Rate: 6550m,
                LineTotal: 146359.75m,
                Karat: "22K",
                RawJson: null,
                GrossWeight: 22.800m,
                LessWeight: 0.455m,
                WastagePercent: 12.50m,
                LabourPerUnit: 150m,
                Extra: 500m,
                ItemCategory: "gold_based",
                PricingMode: "both"),
            new BillLineItemDto(
                ItemName: "Diamond Ring",
                HsnCode: "7113",
                Quantity: 3.500m,
                Unit: "g",
                Rate: 45000m,
                LineTotal: 157500m,
                Karat: "18K",
                RawJson: null,
                GrossWeight: 3.500m,
                LessWeight: 0m,
                WastagePercent: 0m,
                LabourPerUnit: 0m,
                DiamondRate: 45000m,
                Extra: 0m,
                ItemCategory: "diamond",
                PricingMode: "wastage"),
        },
        Totals: new BillTotalsDto(
            Subtotal: 303859.75m,
            DiscountTotal: 3000m,
            TaxTotal: 9115.79m,
            RoundOff: -0.54m,
            GrandTotal: 309975m),
        Notes: "Repair claim credited against invoice",
        Company: SampleCompany(withBank: true));

    private static BillPrintContent ContentWithLines(int count)
    {
        var lines = Enumerable.Range(1, count).Select(i => new BillLineItemDto(
            ItemName: $"Item {i:00}",
            HsnCode: "7113",
            Quantity: 5.000m,
            Unit: "g",
            Rate: 6000m,
            LineTotal: 30000m,
            Karat: "22K",
            RawJson: null)).ToArray();

        var subtotal = lines.Sum(l => l.LineTotal);
        return new BillPrintContent(
            InvoiceNumber: $"BULK/{count:00}",
            BillDate: new DateOnly(2026, 4, 23),
            PartyName: "Mrs. Sharma",
            PartyGstin: "29AAAA0000A1Z5",
            PartyPhone: "+91 98765 43210",
            PartyAddress: "12, MG Road, Bengaluru",
            Payment: "Cash",
            Lines: lines,
            Totals: new BillTotalsDto(
                Subtotal: subtotal,
                DiscountTotal: 0m,
                TaxTotal: subtotal * 0.03m,
                RoundOff: 0m,
                GrandTotal: subtotal),
            Notes: null,
            Company: SampleCompany(withBank: true));
    }

    private static CompanyProfile SampleCompany(bool withBank) => new(
        Name: "Acme Jewellers Pvt Ltd",
        Address: "Main Road, Kanpur",
        Phone: "+91 99999 12345",
        Gstin: "09ACME0000A1Z9",
        BankName: withBank ? "HDFC Bank" : null,
        BankAccount: withBank ? "501001234567" : null,
        BankIfsc: withBank ? "HDFC0000123" : null,
        BankUpi: withBank ? "acme@hdfcbank" : null,
        TermsAndConditions: "Goods once sold will not be taken back.\nE.&O.E.");

    public static IEnumerable<object[]> WatermarkImages()
    {
        yield return ["png", PngWatermark];
        yield return ["jpeg", JpegWatermark];
    }

    private static PrintLayoutOptions StructuredLayout() =>
        new(
            BottomPinnedFromSectionKey: PrintLayoutSectionKeys.GstBreakup,
            Sections: PrintLayoutSectionKeys.All
                .Select(key => new PrintSectionLayoutOptions(key, true, 0, 0))
                .ToArray());

    private static byte[] PngWatermark { get; } = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAusB9Y9Z4x8AAAAASUVORK5CYII=");

    private static byte[] JpegWatermark { get; } = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEAYABgAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////2wBDAf//////////////////////////////////////////////////////////////////////////////////////wAARCAABAAEDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAf/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/9oADAMBAAIQAxAAAAF//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABBQJ//8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAwEBPwF//8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAgEBPwF//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQAGPwJ//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPyF//9oADAMBAAIAAwAAABAf/8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAwEBPxB//8QAFBEBAAAAAAAAAAAAAAAAAAAAAP/aAAgBAgEBPxB//8QAFBABAAAAAAAAAAAAAAAAAAAAAP/aAAgBAQABPxB//9k=");

    private static byte[] ManualWatermark()
    {
        var sampleWatermarkPath = Environment.GetEnvironmentVariable(
            "SHOWROOM_BILLING_SAMPLE_WATERMARK_PATH");
        return !string.IsNullOrWhiteSpace(sampleWatermarkPath)
            && File.Exists(sampleWatermarkPath)
                ? File.ReadAllBytes(sampleWatermarkPath)
                : PngWatermark;
    }

    private static void AssertPdfMagic(byte[] bytes)
    {
        Assert.True(bytes.Length >= 4, "PDF should have at least 4 bytes");
        // %PDF
        Assert.Equal((byte)'%', bytes[0]);
        Assert.Equal((byte)'P', bytes[1]);
        Assert.Equal((byte)'D', bytes[2]);
        Assert.Equal((byte)'F', bytes[3]);
    }
}
