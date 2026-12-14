using RevoHelper.Core.Control;
using RevoHelper.Core.Hardware;

namespace RevoHelper.Core.Tests.Control;

public sealed class AmdCurveCatalogTests
{
    [Fact]
    public void Catalog_ListsNineProcessorsSevenLinesAndEighteenConfigurations()
    {
        Assert.Equal(
            ["7745HX", "7845HX", "7940HX", "7945HX", "8840HX", "8940HX", "8945HX", "9955HX", "9955HX3D"],
            AmdCurveCatalog.Skus.Select(sku => sku.Name));
        Assert.Equal(7, AmdCurveCatalog.ProductLines.Count);
        Assert.Equal(18, AmdCurveCatalog.ConfigurationCount);
        Assert.Equal(["7940HX", "9955HX", "9955HX3D"],
            AmdCurveCatalog.Skus.Where(sku => sku.SpecificationListsCurveOptimizer).Select(sku => sku.Name));
        Assert.Equal(6, AmdCurveCatalog.Skus.Count(sku => !sku.SpecificationListsCurveOptimizer));
        Assert.All(AmdCurveCatalog.ProductLines.SelectMany(line => line.Skus), name => Assert.NotNull(AmdCurveCatalog.FindSku(name)));
        Assert.All(AmdCurveCatalog.Skus, sku => Assert.Contains(AmdCurveCatalog.ProductLines, line => line.Skus.Contains(sku.Name)));
        Assert.All(AmdCurveCatalog.Skus, sku => Assert.StartsWith("https://www.amd.com/", sku.SpecificationUrl, StringComparison.Ordinal));
    }

    [Fact]
    public void Catalog_SeriesSetsComeFromTheProductLines()
    {
        Assert.Equal(["7745HX", "7845HX", "7940HX", "7945HX", "8840HX", "8940HX", "8945HX", "9955HX"],
            AmdCurveCatalog.SkusFor(AmdCurveSeries.Jiaolong).Select(sku => sku.Name));
        Assert.Equal(["8945HX", "9955HX", "9955HX3D"],
            AmdCurveCatalog.SkusFor(AmdCurveSeries.Canglong).Select(sku => sku.Name));
    }

    [Theory]
    [InlineData("7745HX", AmdCurvePlatform.DragonRange, 8, new[] { 8 })]
    [InlineData("7845HX", AmdCurvePlatform.DragonRange, 12, new[] { 6, 6 })]
    [InlineData("8840HX", AmdCurvePlatform.DragonRange, 12, new[] { 6, 6 })]
    [InlineData("7945HX", AmdCurvePlatform.DragonRange, 16, new[] { 8, 8 })]
    [InlineData("9955HX", AmdCurvePlatform.FireRange, 16, new[] { 8, 8 })]
    [InlineData("9955HX3D", AmdCurvePlatform.FireRange, 16, new[] { 8, 8 })]
    public void Sku_CarriesPlatformCoresAndExpectedCcdLayout(string name, AmdCurvePlatform platform, int cores, int[] perCcd)
    {
        var sku = AmdCurveCatalog.FindSku(name)!;

        Assert.Equal(platform, sku.Platform);
        Assert.Equal(cores, sku.PhysicalCores);
        Assert.Equal(perCcd, sku.ExpectedCoresPerCcd);
        Assert.Equal(platform == AmdCurvePlatform.DragonRange ? 0x19 : 0x1A, sku.ExpectedFamily);
        Assert.Equal(platform == AmdCurvePlatform.DragonRange ? 0x61 : 0x44, sku.ExpectedModel);
    }

    [Theory]
    [InlineData("AMD Ryzen 9 7945HX with Radeon Graphics", "7945HX")]
    [InlineData("AMD Ryzen™ 9 9955HX3D", "9955HX3D")]
    [InlineData("AMD Ryzen(TM) 9 9955HX 16-Core Processor", "9955HX")]
    [InlineData("AMD Ryzen 9 9955HX3D 16-Core Processor", "9955HX3D")]
    [InlineData("AMD Ryzen 9 7845HX 12-Core Processor", "7845HX")]
    [InlineData("  amd   ryzen 7 7745hx  ", "7745HX")]
    [InlineData("Ryzen 7 8840HX", "8840HX")]
    [InlineData("AMD Ryzen 9 7945HX3D", null)]
    [InlineData("AMD Ryzen 9 7945HX3D with Radeon Graphics", null)]
    [InlineData("AMD Ryzen 7 7945HX", null)]
    [InlineData("AMD Ryzen 9 9955HX 12-Core Processor", null)]
    [InlineData("AMD Ryzen 9 7945HXX", null)]
    [InlineData("AMD Ryzen 9 7945H", null)]
    [InlineData("AMD Ryzen 9 9955H", null)]
    [InlineData("AMD Ryzen 7 H 255", null)]
    [InlineData("AMD Ryzen AI 9 HX 370", null)]
    [InlineData("AMD Ryzen 9 7950X3D 16-Core Processor", null)]
    [InlineData("Intel(R) Core(TM) Ultra 9 275HX", null)]
    [InlineData("", null)]
    public void MatchProcessorName_RecognizesWholeSkusOnly(string name, string? expected)
    {
        Assert.Equal(expected, AmdCurveCatalog.MatchProcessorName(name)?.Name);
    }

    public static TheoryData<string, string> EveryPublicConfiguration()
    {
        var data = new TheoryData<string, string>();
        foreach (var line in AmdCurveCatalog.ProductLines)
            foreach (var sku in line.Skus)
                data.Add(line.Name, sku);
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryPublicConfiguration))]
    public void Evaluate_AcceptsEveryListedConfigurationByFullLineName(string lineName, string skuName)
    {
        var result = AmdCurveCatalog.Evaluate(Machine(skuName, product: lineName));

        Assert.True(result.IsEligible, $"{lineName} {skuName}: {result.Status} {result.Reason}");
        Assert.Equal(skuName, result.Sku!.Name);
        Assert.Contains(result.CandidateLines, line => line.Name == lineName);
    }

    [Theory]
    [InlineData("JIAOLONG Series", "7745HX", true)]
    [InlineData("JIAOLONG Series", "8945HX", true)]
    [InlineData("JIAOLONG Series", "9955HX", true)]
    [InlineData("JIAOLONG Series", "9955HX3D", false)]
    [InlineData("CANGLONG Series", "9955HX3D", true)]
    [InlineData("CANGLONG Series", "8945HX", true)]
    [InlineData("CANGLONG Series", "7945HX", false)]
    [InlineData("CANGLONG Series", "8840HX", false)]
    public void Evaluate_WithOnlyASeriesName_MatchesTheSeriesAndTheExactCpu(string product, string sku, bool eligible)
    {
        var result = AmdCurveCatalog.Evaluate(Machine(sku, product: product));

        Assert.Equal(eligible, result.IsEligible);
        if (!eligible) Assert.Equal(AmdCurveEligibilityStatus.ProcessorNotInLine, result.Status);
    }

    [Theory]
    [InlineData("CANGLONG 16 Pro", "9955HX3D", AmdCurveEligibilityStatus.ProcessorNotInLine)]
    [InlineData("CANGLONG 18 Pro", "9955HX3D", AmdCurveEligibilityStatus.ProcessorNotInLine)]
    [InlineData("CANGLONG 16 Ultra", "8945HX", AmdCurveEligibilityStatus.ProcessorNotInLine)]
    [InlineData("CANGLONG 16 Ultra", "9955HX3D", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("苍龙16 Pro", "9955HX", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("JIAOLONG 16 Pro 潮玩版", "7745HX", AmdCurveEligibilityStatus.ProcessorNotInLine)]
    [InlineData("JIAOLONG 16 Pro 潮玩版", "8840HX", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("JIAOLONG 16 Pro 2026", "9955HX", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("JIAOLONG 16 Pro 2026", "8945HX", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("蛟龙16Pro潮玩版2026", "9955HX", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("MECHREVO CANGLONG 16 Ultra", "9955HX3D", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("苍龙16 Pro 2026", "9955HX3D", AmdCurveEligibilityStatus.ProcessorNotInLine)]
    public void Evaluate_WithAFullLineName_ChecksThatLine(string product, string sku, AmdCurveEligibilityStatus expected)
    {
        Assert.Equal(expected, AmdCurveCatalog.Evaluate(Machine(sku, product: product)).Status);
    }

    [Theory]
    [InlineData("苍龙18Ultra", "9955HX3D")]
    [InlineData("CANGLONG 18 Ultra", "9955HX3D")]
    [InlineData("CANGLONG 15 Pro", "9955HX")]
    [InlineData("CANGLONG 16 Max", "9955HX")]
    [InlineData("CANGLONG 16", "9955HX")]
    [InlineData("NOTCANGLONG Series", "9955HX")]
    [InlineData("CANGLONG Series X", "9955HX")]
    [InlineData("苍龙 16 Ultra 2028", "9955HX")]
    [InlineData("JIAOLONG 16 Pro 2024", "7940HX")]
    [InlineData("JIAOLONG 16 Pro 潮玩版 潮玩版", "8945HX")]
    [InlineData("CANGLONG 16 Pro 2026 2026", "9955HX")]
    public void Evaluate_UnknownProductNamesNeverFallBackToTheWholeSeries(string product, string sku)
    {
        var result = AmdCurveCatalog.Evaluate(Machine(sku, product: product));

        Assert.Equal(AmdCurveEligibilityStatus.ConflictingIdentity, result.Status);
        Assert.False(result.IsEligible);
    }

    [Fact]
    public void Evaluate_RejectsANameThatDisagreesWithTheCpuidBrandString()
    {
        var machine = Machine("7945HX");
        var agreeing = machine with { ProcessorIdentity = machine.Cpu with { BrandString = "AMD Ryzen 9 7945HX with Radeon Graphics" } };
        var conflicting = machine with { ProcessorIdentity = machine.Cpu with { BrandString = "AMD Ryzen 9 8945HX" } };
        var unknownBrand = machine with { ProcessorIdentity = machine.Cpu with { BrandString = "AMD Eng Sample: 100-000000001" } };

        Assert.True(AmdCurveCatalog.Evaluate(agreeing).IsEligible);
        Assert.Equal(AmdCurveEligibilityStatus.ConflictingIdentity, AmdCurveCatalog.Evaluate(conflicting).Status);
        Assert.True(AmdCurveCatalog.Evaluate(unknownBrand).IsEligible);
    }

    [Theory]
    [InlineData("7945HX", "AMD Ryzen 9 7945HX3D with Radeon Graphics")]
    [InlineData("9955HX", "AMD Ryzen 9 9950X 16-Core Processor")]
    [InlineData("9955HX", "AMD Ryzen 9 9955HX 12-Core Processor")]
    [InlineData("9955HX", "AMD Ryzen 7 9955HX")]
    [InlineData("9955HX", "AMD Ryzen AI 9 HX 370 w/ Radeon 890M")]
    [InlineData("7845HX", "AMD Ryzen 9 7845HX 16-Core Processor")]
    public void Evaluate_ABrandStringThatNamesAnotherProcessorIsAConflict(string sku, string brand)
    {
        var machine = Machine(sku, product: sku.StartsWith("99", StringComparison.Ordinal) ? "CANGLONG Series" : "JIAOLONG Series");
        machine = machine with { ProcessorIdentity = machine.Cpu with { BrandString = brand } };

        var result = AmdCurveCatalog.Evaluate(machine);

        Assert.Equal(AmdCurveEligibilityStatus.ConflictingIdentity, result.Status);
        Assert.False(result.IsEligible);
    }

    [Theory]
    [InlineData("9955HX", "AMD Ryzen 9 9955HX 16-Core Processor")]
    [InlineData("9955HX3D", "AMD Ryzen(TM) 9 9955HX3D 16-Core Processor")]
    [InlineData("7845HX", "AMD Ryzen 9 7845HX 12-Core Processor  ")]
    [InlineData("7945HX", "")]
    [InlineData("7945HX", "   ")]
    [InlineData("7945HX", "AMD Eng Sample: 100-000000001-40_Y")]
    public void Evaluate_AMatchingOrUninformativeBrandStringIsNoConflict(string sku, string brand)
    {
        var machine = Machine(sku, product: sku.StartsWith("99", StringComparison.Ordinal) ? "CANGLONG Series" : "JIAOLONG Series");
        machine = machine with { ProcessorIdentity = machine.Cpu with { BrandString = brand } };

        Assert.True(AmdCurveCatalog.Evaluate(machine).IsEligible);
    }

    // Field shapes from public benchmark entries of these machines. They show how the fields are written; they
    // do not mean those machines were tested.
    [Theory]
    [InlineData("JIAOLONG Series", "JIAOLONG Series-X6xR55xK-B2", "7945HX")]
    [InlineData("CANGLONG Series", "CANGLONG Series-X8xR55xP-B2", "9955HX")]
    [InlineData("Jiaolong Series MRID6", "MRID6-23", "7945HX")]
    [InlineData("Jiaolong Series MRID6", "MRID6", "7945HX")]
    public void Evaluate_AcceptsBoardCodesWithRevisionsAndACodeTheBoardRepeats(string product, string baseboard, string sku)
    {
        var result = AmdCurveCatalog.Evaluate(Machine(sku, product: product, baseboard: baseboard));

        Assert.True(result.IsEligible, result.Reason);
    }

    [Theory]
    [InlineData("Jiaolong Series MRID6", "")]
    [InlineData("Jiaolong Series MRID6", "MRID7-23")]
    [InlineData("Jiaolong Series MRID", "MRID-23")]
    [InlineData("JIAOLONG Series-16-MAX", "")]
    [InlineData("JIAOLONG-18-ULTRA", "")]
    [InlineData("JIAOLONG Series-MAX", "")]
    [InlineData("JIAOLONG Series-X6xR55xK-B2-C3-D4-E5", "")]
    [InlineData("JIAOLONG 9999999999999999 PRO", "")]
    [InlineData("JIAOLONG 160 Pro", "")]
    public void Evaluate_RejectsProductWordsPosingAsBoardCodesAndOversizedNumbers(string product, string baseboard)
    {
        var result = AmdCurveCatalog.Evaluate(Machine("7945HX", product: product, baseboard: baseboard));

        Assert.Equal(AmdCurveEligibilityStatus.ConflictingIdentity, result.Status);
    }

    // A size with a product word is always a product name, whatever separates it from the series: it never falls
    // back to the whole series. A board code needs an explicit "Series-".
    [Theory]
    [InlineData("CANGLONG-16Pro", "9955HX3D", AmdCurveEligibilityStatus.ProcessorNotInLine)]
    [InlineData("CANGLONG-18Ultra", "9955HX3D", AmdCurveEligibilityStatus.ConflictingIdentity)]
    [InlineData("CANGLONG Series-16MAX", "9955HX3D", AmdCurveEligibilityStatus.ConflictingIdentity)]
    [InlineData("CANGLONG Series-16PRO", "9955HX3D", AmdCurveEligibilityStatus.ConflictingIdentity)]
    [InlineData("CANGLONG-GM18X16", "9955HX3D", AmdCurveEligibilityStatus.ConflictingIdentity)]
    [InlineData("CANGLONG-16Pro", "9955HX", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("CANGLONG 16Ultra", "9955HX3D", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("CANGLONG-16Ultra", "9955HX3D", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("CANGLONG Series-GM18X16", "9955HX3D", AmdCurveEligibilityStatus.Eligible)]
    public void Evaluate_ASizeWithAProductWordIsReadAsAProduct_NeverAsABoardCode(
        string product, string sku, AmdCurveEligibilityStatus expected)
    {
        Assert.Equal(expected, AmdCurveCatalog.Evaluate(Machine(sku, product: product)).Status);
    }

    [Fact]
    public void Evaluate_BaseboardCodeDigitsDoNotNarrowTheLine()
    {
        var result = AmdCurveCatalog.Evaluate(Machine("9955HX3D", product: "CANGLONG Series", baseboard: "CANGLONG Series-GM18X16"));

        Assert.True(result.IsEligible, result.Reason);
    }

    [Theory]
    [InlineData("MECHREVO", "JIAOLONG Series", "", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("Mechrevo", "jiaolong series", "", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("机械革命", "蛟龙 16 Pro", "", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("", "JIAOLONG Series", "", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("To be filled by O.E.M.", "", "JIAOLONG Series-GM6PX0X", AmdCurveEligibilityStatus.Eligible)]
    [InlineData("MECHREVO", "YAOSHI Series", "YAOSHI Series-X6AR55xY", AmdCurveEligibilityStatus.UnknownSeries)]
    [InlineData("MECHREVO", "", "", AmdCurveEligibilityStatus.UnknownSeries)]
    [InlineData("", "", "", AmdCurveEligibilityStatus.NotMechrevo)]
    [InlineData("LENOVO", "Legion Pro 7", "", AmdCurveEligibilityStatus.NotMechrevo)]
    [InlineData("LENOVO", "JIAOLONG Series", "", AmdCurveEligibilityStatus.ConflictingIdentity)]
    [InlineData("MECHREVO", "JIAOLONG Series", "CANGLONG Series-XXXX", AmdCurveEligibilityStatus.ConflictingIdentity)]
    [InlineData("MECHREVO", "JIAOLONG 16 Pro", "JIAOLONG 18 Pro", AmdCurveEligibilityStatus.ConflictingIdentity)]
    public void Evaluate_CrossChecksManufacturerAndSeries(
        string manufacturer, string product, string baseboard, AmdCurveEligibilityStatus expected)
    {
        var result = AmdCurveCatalog.Evaluate(Machine("7945HX", manufacturer: manufacturer, product: product, baseboard: baseboard));

        Assert.Equal(expected, result.Status);
        Assert.Equal(expected == AmdCurveEligibilityStatus.Eligible, result.IsEligible);
    }

    [Fact]
    public void Evaluate_RejectsIntelAndOtherVendors()
    {
        var intel = Machine("7945HX") with
        {
            ProcessorIdentity = new CpuIdentity(CpuVendor.Intel, "GenuineIntel", 6, 0xC6, 2, 9)
        };
        var spoofed = Machine("7945HX") with
        {
            ProcessorIdentity = new CpuIdentity(CpuVendor.Amd, "HygonGenuine", 0x19, 0x61, 2, 9, 1)
        };

        Assert.Equal(AmdCurveEligibilityStatus.NotAmd, AmdCurveCatalog.Evaluate(intel).Status);
        Assert.Equal(AmdCurveEligibilityStatus.NotAmd, AmdCurveCatalog.Evaluate(spoofed).Status);
    }

    [Theory]
    [InlineData("AMD Ryzen 7 H 255")]
    [InlineData("AMD Ryzen AI 9 H 365")]
    [InlineData("AMD Ryzen 9 7945HX3D")]
    public void Evaluate_RejectsSameFamilyProcessorsOutsideTheList(string name)
    {
        var machine = Machine("7945HX") with { ProcessorName = name };

        Assert.Equal(AmdCurveEligibilityStatus.UnknownProcessor, AmdCurveCatalog.Evaluate(machine).Status);
    }

    [Theory]
    [InlineData("7945HX", 0x1A, 0x44, 1, AmdCurveEligibilityStatus.CpuIdMismatch)]
    [InlineData("7945HX", 0x19, 0x60, 1, AmdCurveEligibilityStatus.CpuIdMismatch)]
    [InlineData("7945HX", 0, 0, 1, AmdCurveEligibilityStatus.CpuIdMismatch)]
    [InlineData("7945HX", 0x19, 0x61, 0, AmdCurveEligibilityStatus.PackageTypeMismatch)]
    [InlineData("7945HX", 0x19, 0x61, null, AmdCurveEligibilityStatus.PackageTypeMismatch)]
    [InlineData("7945HX", 0x19, 0x61, 1, AmdCurveEligibilityStatus.Eligible)]
    [InlineData("9955HX", 0x19, 0x61, 1, AmdCurveEligibilityStatus.CpuIdMismatch)]
    [InlineData("9955HX", 0x1A, 0x44, 0, AmdCurveEligibilityStatus.Eligible)]
    [InlineData("9955HX", 0x1A, 0x44, null, AmdCurveEligibilityStatus.Eligible)]
    [InlineData("9955HX3D", 0x1A, 0x44, 1, AmdCurveEligibilityStatus.Eligible)]
    public void Evaluate_RequiresTheCpuidOfThePlatform_AndPackageType1OnlyForDragonRange(
        string sku, int family, int model, int? packageType, AmdCurveEligibilityStatus expected)
    {
        var machine = Machine(sku, product: sku.StartsWith("99", StringComparison.Ordinal) ? "CANGLONG Series" : "JIAOLONG Series") with
        {
            ProcessorIdentity = new CpuIdentity(CpuVendor.Amd, "AuthenticAMD", family, model, 2, 9, packageType)
        };

        Assert.Equal(expected, AmdCurveCatalog.Evaluate(machine).Status);
    }

    internal static MachineIdentity Machine(
        string sku,
        string manufacturer = "MECHREVO",
        string product = "JIAOLONG Series",
        string baseboard = "")
    {
        var entry = AmdCurveCatalog.FindSku(sku)!;
        return new MachineIdentity(
            manufacturer,
            product,
            baseboard,
            $"AMD Ryzen {entry.Tier} {entry.Name}",
            "N.1.00",
            entry.PhysicalCores,
            entry.PhysicalCores * 2,
            new CpuIdentity(CpuVendor.Amd, "AuthenticAMD", entry.ExpectedFamily, entry.ExpectedModel, 2, 9,
                entry.Platform == AmdCurvePlatform.DragonRange ? 1 : 0));
    }
}
