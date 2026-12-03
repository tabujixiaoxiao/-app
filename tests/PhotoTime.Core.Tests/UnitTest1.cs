using PhotoTime.Core.DateRules;

namespace PhotoTime.Core.Tests;

public class FilenameDateParserTests
{
    private readonly FilenameDateParser _parser = new();

    [Theory]
    [InlineData("IMG_20260612.jpg", 2026, 6, 12, 0, 0, 0, DatePrecision.DateOnly)]
    [InlineData("2026-06-12.jpg", 2026, 6, 12, 0, 0, 0, DatePrecision.DateOnly)]
    [InlineData("2026_06_12.jpg", 2026, 6, 12, 0, 0, 0, DatePrecision.DateOnly)]
    [InlineData("IMG_20260612_143025.jpg", 2026, 6, 12, 14, 30, 25, DatePrecision.Second)]
    [InlineData("20260612143025.jpg", 2026, 6, 12, 14, 30, 25, DatePrecision.Second)]
    [InlineData("2026-06-12T14:30:25.jpg", 2026, 6, 12, 14, 30, 25, DatePrecision.Second)]
    [InlineData("20240229.jpg", 2024, 2, 29, 0, 0, 0, DatePrecision.DateOnly)]
    [InlineData("20000229.jpg", 2000, 2, 29, 0, 0, 0, DatePrecision.DateOnly)]
    public void RecognizesValidDates(string input, int y, int m, int d, int h, int min, int sec, DatePrecision precision)
    {
        var result = _parser.Parse(input);
        Assert.Equal(RecognitionStatus.Success, result.Status);
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(new DateTime(y, m, d, h, min, sec), candidate.Value);
        Assert.Equal(DateTimeKind.Unspecified, candidate.Value!.Value.Kind);
        Assert.Equal(precision, candidate.Precision);
    }

    [Theory]
    [InlineData("20260230.jpg")]
    [InlineData("19000229.jpg")]
    [InlineData("20261301.jpg")]
    [InlineData("20260001.jpg")]
    [InlineData("00000101.jpg")]
    [InlineData("12320260612999.jpg")]
    [InlineData("20260612_240000.jpg")]
    [InlineData("2026-06-12T14:60:00.jpg")]
    public void RejectsInvalidDatesWithoutFallback(string input)
    {
        var result = _parser.Parse(input);
        Assert.Equal(RecognitionStatus.Invalid, result.Status);
        Assert.Null(Assert.Single(result.Candidates).Value);
    }

    [Theory]
    [InlineData("20260612_20260613.jpg")]
    [InlineData("20260612-copy-20260612.jpg")]
    [InlineData("20260230-copy-20260612.jpg")]
    public void MultipleCandidatesRequireResolution(string input) =>
        Assert.Equal(RecognitionStatus.Ambiguous, _parser.Parse(input).Status);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("photo.jpg")]
    [InlineData("123202606129999.jpg")]
    [InlineData("2026-06_12.jpg")]
    [InlineData("D:\\20260612\\photo.jpg")]
    [InlineData("/20260612/photo.jpg")]
    public void DoesNotInferDateFromOtherText(string? input) =>
        Assert.Equal(RecognitionStatus.NoMatch, _parser.Parse(input).Status);

    [Fact]
    public void LimitsInputLength() =>
        Assert.Equal(RecognitionStatus.InputTooLong, _parser.Parse(new string('a', 4097)).Status);

    [Fact]
    public void PreservesMatchedTextAndPosition()
    {
        var candidate = Assert.Single(_parser.Parse("IMG_20260612.jpg").Candidates);
        Assert.Equal("20260612", candidate.RawText);
        Assert.Equal(4, candidate.Position);
    }
}
