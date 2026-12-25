using System.IO;
using System.Text.RegularExpressions;
using RevoHelper.Core.Control;

namespace RevoHelper.App.Tests.Packaging;

// The user asked for every supported model in the release notes: they must list exactly what the card accepts.
public sealed class AmdCurveReleaseNotesTests
{
    [Fact]
    public void V110Notes_ListEveryProductLineAndProcessorTheCardAccepts()
    {
        var section = AmdSection();
        var listed = Regex.Matches(section, @"(?m)^- (?<line>[^：\r\n]+)：(?<skus>R[579] [0-9A-Z]+(?:、R[579] [0-9A-Z]+)*)\r?$")
            .ToDictionary(match => match.Groups["line"].Value, match => match.Groups["skus"].Value.Split('、'));

        Assert.Equal(AmdCurveCatalog.ProductLines.Select(line => line.Name), listed.Keys);
        foreach (var line in AmdCurveCatalog.ProductLines)
        {
            var expected = line.Skus.Select(name => $"R{AmdCurveCatalog.FindSku(name)!.Tier} {name}");
            Assert.Equal(expected, listed[line.Name]);
        }
        Assert.Equal(AmdCurveCatalog.Skus.Count, listed.Values.SelectMany(skus => skus).Distinct().Count());
        Assert.Equal(18, AmdCurveCatalog.ConfigurationCount);
    }

    [Fact]
    public void V110Notes_NameExactlyTheProcessorsWhoseAmdPageListsCurveOptimizer()
    {
        var section = AmdSection();
        var sentence = Regex.Match(section, @"AMD 官网规格页明确列出 (?<skus>[^，]+) 支持曲线优化，其余(?<rest>.)款").Groups;
        var named = Regex.Matches(sentence["skus"].Value, "[0-9]{4}HX(?:3D)?").Select(match => match.Value);

        Assert.Equal(
            AmdCurveCatalog.Skus.Where(sku => sku.SpecificationListsCurveOptimizer).Select(sku => sku.Name).Order(),
            named.Order());
        Assert.Equal("六", sentence["rest"].Value);
        Assert.Equal(6, AmdCurveCatalog.Skus.Count(sku => !sku.SpecificationListsCurveOptimizer));
        Assert.Contains("−30 到 0 步", section, StringComparison.Ordinal);
        Assert.Contains("PawnIO", section, StringComparison.Ordinal);
    }

    private static string AmdSection()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "RevoHelper.sln"))) directory = directory.Parent;
        Assert.NotNull(directory);
        var notes = File.ReadAllText(Path.Combine(directory.FullName, "docs", "release", "V1.1.0.md"));
        var start = notes.IndexOf("## AMD 处理器电压曲线优化（Beta）", StringComparison.Ordinal);
        Assert.True(start >= 0, "The V1.1.0 notes have no AMD Beta section.");
        var end = notes.IndexOf("\n### ", start, StringComparison.Ordinal);
        return end < 0 ? notes[start..] : notes[start..end];
    }
}
