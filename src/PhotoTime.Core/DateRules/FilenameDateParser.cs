using System.Globalization;
using System.Text.RegularExpressions;

namespace PhotoTime.Core.DateRules;

public enum RecognitionStatus { NoMatch, Success, Invalid, Ambiguous, InputTooLong }
public enum DatePrecision { DateOnly, Second }

public sealed record DateCandidate(string RawText, int Position, DateTime? Value, DatePrecision Precision);
public sealed record DateRecognition(RecognitionStatus Status, IReadOnlyList<DateCandidate> Candidates);

/// <summary>Recognizes filename wall-clock dates. Values have Unspecified kind; no timezone is inferred.</summary>
public sealed class FilenameDateParser
{
    // Consume the whole timestamp before validating, so invalid times cannot fall back to date-only.
    private static readonly Regex Pattern = new(
        @"(?<![0-9])(?:[0-9]{8}(?:[_ -]?[0-9]{6})?|[0-9]{4}(?<sep>[-_])[0-9]{2}\k<sep>[0-9]{2}(?:[T_ ][0-9]{2}[:\-][0-9]{2}[:\-][0-9]{2})?)(?![0-9])",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    public DateRecognition Parse(string? filename)
    {
        if (string.IsNullOrWhiteSpace(filename))
            return new(RecognitionStatus.NoMatch, Array.Empty<DateCandidate>());
        if (filename.Length > 4096)
            return new(RecognitionStatus.InputTooLong, Array.Empty<DateCandidate>());

        // Normalize both path separators: directories must never supply a filename date.
        var name = filename.Replace('\\', '/').Split('/')[^1];
        var candidates = new List<DateCandidate>();
        foreach (Match match in Pattern.Matches(name))
        {
            var digits = new string(match.Value.Where(char.IsAsciiDigit).ToArray());
            var precision = digits.Length == 14 ? DatePrecision.Second : DatePrecision.DateOnly;
            var format = precision == DatePrecision.Second ? "yyyyMMddHHmmss" : "yyyyMMdd";
            DateTime? value = DateTime.TryParseExact(digits, format, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed) ? DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified) : null;
            candidates.Add(new(match.Value, match.Index, value, precision));
        }

        var status = candidates.Count switch
        {
            0 => RecognitionStatus.NoMatch,
            > 1 => RecognitionStatus.Ambiguous,
            _ => candidates[0].Value.HasValue ? RecognitionStatus.Success : RecognitionStatus.Invalid
        };
        return new(status, candidates.AsReadOnly());
    }
}
