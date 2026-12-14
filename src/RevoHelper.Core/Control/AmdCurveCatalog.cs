using System.Globalization;
using System.Text.RegularExpressions;
using RevoHelper.Core.Hardware;

namespace RevoHelper.Core.Control;

public enum AmdCurvePlatform
{
    DragonRange,
    FireRange
}

public enum AmdCurveSeries
{
    Jiaolong,
    Canglong
}

/// <summary>One processor the AMD curve Beta may be tried on. No entry has been tested on an AMD laptop.</summary>
public sealed record AmdCurveSku(
    string Name,
    int Tier,
    AmdCurvePlatform Platform,
    int PhysicalCores,
    bool SpecificationListsCurveOptimizer,
    string SpecificationUrl)
{
    public string ShortName => $"R{Tier} {Name}";

    public string MarketingName => $"AMD Ryzen {Tier} {Name}";

    public int ExpectedFamily => Platform == AmdCurvePlatform.DragonRange ? 0x19 : 0x1A;

    public int ExpectedModel => Platform == AmdCurvePlatform.DragonRange ? 0x61 : 0x44;

    /// <summary>Active cores expected on each CCD (one CCX per CCD on both platforms).</summary>
    public IReadOnlyList<int> ExpectedCoresPerCcd => PhysicalCores switch
    {
        8 => [8],
        12 => [6, 6],
        16 => [8, 8],
        _ => []
    };
}

/// <summary>A Mechrevo product line and the processors it was publicly sold or documented with.</summary>
public sealed record AmdCurveProductLine(
    AmdCurveSeries Series,
    string Name,
    int Size,
    string Tier,
    bool Chaowan,
    int? Year,
    IReadOnlyList<string> Skus);

public enum AmdCurveEligibilityStatus
{
    Eligible,
    NotAmd,
    UnknownProcessor,
    NotMechrevo,
    UnknownSeries,
    ConflictingIdentity,
    ProcessorNotInLine,
    CpuIdMismatch,
    PackageTypeMismatch
}

public sealed record AmdCurveEligibility(
    AmdCurveEligibilityStatus Status,
    AmdCurveSku? Sku,
    AmdCurveSeries? Series,
    IReadOnlyList<AmdCurveProductLine> CandidateLines,
    string Reason)
{
    public bool IsEligible => Status == AmdCurveEligibilityStatus.Eligible && Sku is not null;
}

/// <summary>
/// The single list behind the AMD curve card, its identity check and the release notes.
/// Only Dragon Range and Fire Range HX processors in Jiaolong and Canglong machines are listed.
/// </summary>
public static class AmdCurveCatalog
{
    private const string AmdLaptopRyzen = "https://www.amd.com/zh-cn/products/processors/laptop/ryzen/";
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex ProcessorPattern = new(
        @"^(?:AMD\s+)?RYZEN\s+(?<tier>[3579])\s+(?<sku>[0-9]{4}HX(?:3D)?)(?:\s+(?<cores>[0-9]{1,2})-CORE\s+PROCESSOR|\s+WITH\s+RADEON\s+GRAPHICS)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        MatchTimeout);

    private static readonly Regex TrademarkPattern = new(
        @"\((?:TM|R)\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        MatchTimeout);

    private static readonly Regex BrandCoresPattern = new(
        @"(?:^|\s)(?<cores>[0-9]{1,3})-CORE(?=\s|$)",
        RegexOptions.CultureInvariant,
        MatchTimeout);

    // A series field is one of four shapes; anything else carrying a series name is an unknown product and is
    // rejected rather than treated as the whole series.
    //  - The series alone: "CANGLONG Series".
    //  - The series with a board code, only after an explicit "Series-": a code that starts with a letter and holds
    //    a digit (X6xR55xK, GM18X16), then up to three revision segments (-B2). A size with a product word (16Pro,
    //    18Ultra, 16MAX) starts with a digit, so it never passes for a board code.
    //  - "Series" and a code after a space (MRID6), only when another field repeats that code.
    //  - A full product name: series, a two-digit size, tier, then optional 潮玩/CHAOWAN and year. A "-" between
    //    the series and the size reads as a space, so "CANGLONG-16Pro" is checked as 苍龙 16 Pro.
    private static readonly Regex SeriesOnlyPattern = new(
        @"^(?:MECHREVO\s*)?(?<series>JIAOLONG|CANGLONG)(?:\s*SERIES)?$",
        RegexOptions.CultureInvariant,
        MatchTimeout);

    private static readonly Regex SeriesWithBoardPattern = new(
        @"^(?:MECHREVO\s*)?(?<series>JIAOLONG|CANGLONG)\s*SERIES\s*-\s*[A-Z](?=[A-Z0-9_]*[0-9])[A-Z0-9_]{1,15}(?:-[A-Z0-9]{1,4}){0,3}$",
        RegexOptions.CultureInvariant,
        MatchTimeout);

    private static readonly Regex SeriesWithCodePattern = new(
        @"^(?:MECHREVO\s*)?(?<series>JIAOLONG|CANGLONG)\s*SERIES\s+(?<code>[A-Z](?=[A-Z0-9]*[0-9])[A-Z0-9]{2,15})$",
        RegexOptions.CultureInvariant,
        MatchTimeout);

    // Sizes have two digits: a longer number is not a size (and could not be parsed).
    private static readonly Regex FullProductPattern = new(
        @"^(?:MECHREVO\s*)?(?<series>JIAOLONG|CANGLONG)(?:\s*-\s*|\s*)(?<size>[0-9]{2})\s*(?<tier>PRO|ULTRA)(?<extras>(?:\s*(?:CHAOWAN|[0-9]{4}))*)$",
        RegexOptions.CultureInvariant,
        MatchTimeout);

    private static readonly Regex ExtraPattern = new(
        "CHAOWAN|[0-9]{4}",
        RegexOptions.CultureInvariant,
        MatchTimeout);

    private static readonly HashSet<string> PlaceholderManufacturers = new(StringComparer.OrdinalIgnoreCase)
    {
        "To be filled by O.E.M.",
        "Default string",
        "System manufacturer",
        "O.E.M.",
        "OEM",
        "Not Applicable",
        "None",
        "Unknown"
    };

    public static IReadOnlyList<AmdCurveSku> Skus { get; } =
    [
        new("7745HX", 7, AmdCurvePlatform.DragonRange, 8, false, AmdLaptopRyzen + "7000-series/amd-ryzen-7-7745hx.html"),
        new("7845HX", 9, AmdCurvePlatform.DragonRange, 12, false, AmdLaptopRyzen + "7000-series/amd-ryzen-9-7845hx.html"),
        new("7940HX", 9, AmdCurvePlatform.DragonRange, 16, true, AmdLaptopRyzen + "7000-series/amd-ryzen-9-7940hx.html"),
        new("7945HX", 9, AmdCurvePlatform.DragonRange, 16, false, AmdLaptopRyzen + "7000-series/amd-ryzen-9-7945hx.html"),
        new("8840HX", 7, AmdCurvePlatform.DragonRange, 12, false, AmdLaptopRyzen + "8000-series/amd-ryzen-7-8840hx.html"),
        new("8940HX", 9, AmdCurvePlatform.DragonRange, 16, false, AmdLaptopRyzen + "8000-series/amd-ryzen-9-8940hx.html"),
        new("8945HX", 9, AmdCurvePlatform.DragonRange, 16, false, AmdLaptopRyzen + "8000-series/amd-ryzen-9-8945hx.html"),
        new("9955HX", 9, AmdCurvePlatform.FireRange, 16, true, AmdLaptopRyzen + "9000-series/amd-ryzen-9-9955hx.html"),
        new("9955HX3D", 9, AmdCurvePlatform.FireRange, 16, true, AmdLaptopRyzen + "9000-series/amd-ryzen-9-9955hx3d.html")
    ];

    public static IReadOnlyList<AmdCurveProductLine> ProductLines { get; } =
    [
        new(AmdCurveSeries.Jiaolong, "蛟龙 16 Pro", 16, "Pro", false, null, ["7745HX", "7845HX", "7940HX", "7945HX"]),
        new(AmdCurveSeries.Jiaolong, "蛟龙 16 Pro 潮玩版", 16, "Pro", true, null, ["8840HX", "8940HX", "8945HX"]),
        new(AmdCurveSeries.Jiaolong, "蛟龙 16 Pro 潮玩版 2026", 16, "Pro", true, 2026, ["8840HX", "8940HX", "8945HX", "9955HX"]),
        new(AmdCurveSeries.Canglong, "苍龙 16 Pro", 16, "Pro", false, null, ["9955HX"]),
        new(AmdCurveSeries.Canglong, "苍龙 16 Pro 2026", 16, "Pro", false, 2026, ["8945HX", "9955HX"]),
        new(AmdCurveSeries.Canglong, "苍龙 18 Pro", 18, "Pro", false, null, ["8945HX", "9955HX"]),
        new(AmdCurveSeries.Canglong, "苍龙 16 Ultra", 16, "Ultra", false, null, ["9955HX", "9955HX3D"])
    ];

    public static int ConfigurationCount => ProductLines.Sum(line => line.Skus.Count);

    public static AmdCurveSku? FindSku(string? name) =>
        Skus.FirstOrDefault(sku => string.Equals(sku.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<AmdCurveSku> SkusFor(AmdCurveSeries series) =>
        Skus.Where(sku => ProductLines.Any(line => line.Series == series && line.Skus.Contains(sku.Name))).ToList();

    /// <summary>Matches the whole Ryzen tier and SKU. 7945HX3D never becomes 7945HX.</summary>
    public static AmdCurveSku? MatchProcessorName(string? processorName)
    {
        if (string.IsNullOrWhiteSpace(processorName)) return null;
        var match = ProcessorPattern.Match(NormalizeProcessorText(processorName));
        if (!match.Success) return null;

        var sku = FindSku(match.Groups["sku"].Value);
        if (sku is null || sku.Tier != int.Parse(match.Groups["tier"].Value, CultureInfo.InvariantCulture)) return null;
        if (match.Groups["cores"].Success &&
            int.Parse(match.Groups["cores"].Value, CultureInfo.InvariantCulture) != sku.PhysicalCores)
            return null;
        return sku;
    }

    /// <summary>
    /// Decides whether the curve card may be shown. Only CPU and machine identity are used;
    /// the driver module is checked later, when the user acts.
    /// </summary>
    public static AmdCurveEligibility Evaluate(MachineIdentity machine)
    {
        ArgumentNullException.ThrowIfNull(machine);
        var cpu = machine.Cpu;
        if (cpu.Vendor != CpuVendor.Amd ||
            !string.Equals(cpu.VendorId?.Trim(), "AuthenticAMD", StringComparison.Ordinal))
            return Reject(AmdCurveEligibilityStatus.NotAmd, null, null, "不是 AMD 处理器");

        var sku = MatchProcessorName(machine.ProcessorName);
        if (sku is null)
            return Reject(AmdCurveEligibilityStatus.UnknownProcessor, null, null, "处理器不在 AMD 曲线 Beta 清单中");

        if (BrandConflict(cpu.BrandString, sku) is { } brandProblem)
            return Reject(AmdCurveEligibilityStatus.ConflictingIdentity, sku, null, brandProblem);

        var manufacturer = ClassifyManufacturer(machine.Manufacturer);
        var evidence = new List<SeriesEvidence>(2);
        var fields = new[] { NormalizeProductField(machine.ProductName), NormalizeProductField(machine.BaseboardProduct) };
        for (var index = 0; index < fields.Length; index++)
        {
            var normalized = fields[index];
            if (!normalized.Contains("JIAOLONG", StringComparison.Ordinal) &&
                !normalized.Contains("CANGLONG", StringComparison.Ordinal))
                continue;
            var others = fields.Where((_, other) => other != index).ToList();
            if (SeriesEvidence.TryParse(normalized, others) is not { } parsed)
                return Reject(AmdCurveEligibilityStatus.ConflictingIdentity, sku, null, "机型名称不在清单中");
            evidence.Add(parsed);
        }

        var series = evidence.Select(item => item.Series).Distinct().ToList();
        if (manufacturer == ManufacturerEvidence.Other)
            return Reject(
                series.Count > 0 ? AmdCurveEligibilityStatus.ConflictingIdentity : AmdCurveEligibilityStatus.NotMechrevo,
                sku, null, "制造商不是机械革命");
        if (series.Count > 1)
            return Reject(AmdCurveEligibilityStatus.ConflictingIdentity, sku, null, "机型字段同时出现蛟龙和苍龙");
        if (series.Count == 0)
            return Reject(
                manufacturer == ManufacturerEvidence.Mechrevo ? AmdCurveEligibilityStatus.UnknownSeries : AmdCurveEligibilityStatus.NotMechrevo,
                sku, null, "未识别到蛟龙或苍龙系列");

        var identifiedSeries = series[0];
        var lines = ProductLines
            .Where(line => line.Series == identifiedSeries && evidence.All(item => item.Allows(line)))
            .ToList();
        if (lines.Count == 0)
            return Reject(AmdCurveEligibilityStatus.ConflictingIdentity, sku, identifiedSeries, "机型名称与清单中的产品不符");
        if (!lines.Any(line => line.Skus.Contains(sku.Name)))
            return Reject(AmdCurveEligibilityStatus.ProcessorNotInLine, sku, identifiedSeries, "该机型没有这款处理器的公开配置");

        if (cpu.Family != sku.ExpectedFamily || cpu.Model != sku.ExpectedModel)
            return Reject(AmdCurveEligibilityStatus.CpuIdMismatch, sku, identifiedSeries, "CPUID 与处理器型号不符");
        if (sku.Platform == AmdCurvePlatform.DragonRange && cpu.PackageType != 1)
            return Reject(AmdCurveEligibilityStatus.PackageTypeMismatch, sku, identifiedSeries, "封装类型不是移动版 Dragon Range");

        return new(AmdCurveEligibilityStatus.Eligible, sku, identifiedSeries, lines, "已识别");
    }

    private static AmdCurveEligibility Reject(
        AmdCurveEligibilityStatus status,
        AmdCurveSku? sku,
        AmdCurveSeries? series,
        string reason) => new(status, sku, series, [], reason);

    private enum ManufacturerEvidence
    {
        Blank,
        Mechrevo,
        Other
    }

    private static ManufacturerEvidence ClassifyManufacturer(string? manufacturer)
    {
        var text = manufacturer?.Trim() ?? string.Empty;
        if (text.Contains("MECHREVO", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("机械革命", StringComparison.Ordinal))
            return ManufacturerEvidence.Mechrevo;
        return text.Length == 0 || PlaceholderManufacturers.Contains(text)
            ? ManufacturerEvidence.Blank
            : ManufacturerEvidence.Other;
    }

    private static string NormalizeProcessorText(string? text)
    {
        var plain = (text ?? string.Empty).Replace('™', ' ').Replace('®', ' ');
        plain = TrademarkPattern.Replace(plain, " ");
        return string.Join(' ', plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// What the CPUID brand string says against the processor name. Only a Ryzen brand is evidence: another tier or
    /// model, a longer model such as 7945HX3D, or a stated core count that differs is a conflict. An empty brand or
    /// one without a Ryzen name proves nothing either way.
    /// </summary>
    private static string? BrandConflict(string? brand, AmdCurveSku sku)
    {
        var text = NormalizeProcessorText(brand).ToUpperInvariant();
        if (!text.Split(' ').Contains("RYZEN", StringComparer.Ordinal)) return null;
        if (!ContainsWords(text, $"RYZEN {sku.Tier.ToString(CultureInfo.InvariantCulture)} {sku.Name}"))
            return "处理器名称与 CPUID 品牌串不符";
        var cores = BrandCoresPattern.Match(text);
        return cores.Success && int.Parse(cores.Groups["cores"].Value, CultureInfo.InvariantCulture) != sku.PhysicalCores
            ? "CPUID 品牌串的核心数与处理器型号不符"
            : null;
    }

    /// <summary>Whether the words appear in order as whole words: "RYZEN 9 7945HX" is not in "RYZEN 9 7945HX3D".</summary>
    private static bool ContainsWords(string text, string words)
    {
        for (var start = text.IndexOf(words, StringComparison.Ordinal);
             start >= 0;
             start = text.IndexOf(words, start + 1, StringComparison.Ordinal))
        {
            var end = start + words.Length;
            if ((start == 0 || text[start - 1] == ' ') && (end == text.Length || text[end] == ' ')) return true;
        }
        return false;
    }

    private static string NormalizeProductField(string? field)
    {
        var text = (field ?? string.Empty)
            .Replace("机械革命", " MECHREVO ", StringComparison.Ordinal)
            .Replace("蛟龙", " JIAOLONG ", StringComparison.Ordinal)
            .Replace("苍龙", " CANGLONG ", StringComparison.Ordinal)
            .Replace("潮玩版", " CHAOWAN ", StringComparison.Ordinal)
            .Replace("潮玩", " CHAOWAN ", StringComparison.Ordinal)
            .ToUpperInvariant();
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>What one product or baseboard field says. A placeholder names only the series.</summary>
    private sealed record SeriesEvidence(AmdCurveSeries Series, int? Size, string? Tier, bool Chaowan, int? Year)
    {
        public static SeriesEvidence? TryParse(string normalized, IReadOnlyList<string> otherFields)
        {
            var placeholder = SeriesOnlyPattern.Match(normalized);
            if (!placeholder.Success) placeholder = SeriesWithBoardPattern.Match(normalized);
            if (placeholder.Success)
                return new(SeriesOf(placeholder.Groups["series"].Value), null, null, false, null);

            // "JIAOLONG SERIES MRID6": the code after a space must also be a code in another field (MRID6-23).
            var withCode = SeriesWithCodePattern.Match(normalized);
            if (withCode.Success)
            {
                var code = withCode.Groups["code"].Value;
                return otherFields.Any(field => field.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries).Contains(code, StringComparer.Ordinal))
                    ? new(SeriesOf(withCode.Groups["series"].Value), null, null, false, null)
                    : null;
            }

            var full = FullProductPattern.Match(normalized);
            if (!full.Success) return null;
            var extras = ExtraPattern.Matches(full.Groups["extras"].Value).Select(match => match.Value).ToList();
            var chaowan = extras.Count(extra => extra == "CHAOWAN");
            var years = extras.Where(extra => extra != "CHAOWAN").ToList();
            if (chaowan > 1 || years.Count > 1) return null;
            return new(
                SeriesOf(full.Groups["series"].Value),
                int.Parse(full.Groups["size"].Value, CultureInfo.InvariantCulture),
                full.Groups["tier"].Value,
                chaowan == 1,
                years.Count == 1 ? int.Parse(years[0], CultureInfo.InvariantCulture) : null);
        }

        /// <summary>A full name must name an existing line; missing edition words do not narrow it.</summary>
        public bool Allows(AmdCurveProductLine line) =>
            line.Series == Series &&
            (Size is null || line.Size == Size) &&
            (Tier is null || string.Equals(line.Tier, Tier, StringComparison.OrdinalIgnoreCase)) &&
            (!Chaowan || line.Chaowan) &&
            (Year is null || line.Year == Year);

        private static AmdCurveSeries SeriesOf(string name) =>
            name == "JIAOLONG" ? AmdCurveSeries.Jiaolong : AmdCurveSeries.Canglong;
    }
}
