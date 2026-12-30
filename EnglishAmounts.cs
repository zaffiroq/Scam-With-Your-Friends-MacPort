using System;
using System.Globalization;
using System.Text.RegularExpressions;

// Qwen can collapse repeated digits when it formats spoken amounts. Check
// a disputed amount against two more decodes of the same audio, preserving
// the original wording, dates and reference numbers.
internal static class EnglishAmounts {
    static readonly Regex Dollar = new Regex(
        @"\$\s*(?<number>\d{1,3}(?:,\d{3})+|\d+)(?!\d|[.,]\d|\s*(?:million|thousand|billion|[kmb])\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Spoken = new Regex(
        @"\b(?<number>(?:(?:zero|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|thirteen|fourteen|fifteen|sixteen|seventeen|eighteen|nineteen|twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|hundred|thousand|million|and)[ ,\-]+)+)dollars?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly string[] Units = {
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine",
        "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen",
        "seventeen", "eighteen", "nineteen"
    };
    static readonly string[] Tens = {
        "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"
    };

    static long? ReadAmount(string text) {
        if (string.IsNullOrEmpty(text)) return null;
        var digits = Dollar.Matches(text);
        var words = Spoken.Matches(text);
        if (digits.Count + words.Count != 1) return null;
        if (digits.Count == 1) {
            string value = digits[0].Groups["number"].Value.Replace(",", "");
            return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long amount)
                ? amount : (long?)null;
        }
        string[] tokens = words[0].Groups["number"].Value.ToLowerInvariant()
            .Split(new[] { ' ', ',', '-' }, StringSplitOptions.RemoveEmptyEntries);
        long total = 0, group = 0, lastScale = long.MaxValue;
        foreach (string token in tokens) {
            if (token == "and") continue;
            if (token == "million" || token == "thousand") {
                long scale = token == "million" ? 1000000 : 1000;
                if (group == 0 || scale >= lastScale) return null;
                total += group * scale;
                group = 0;
                lastScale = scale;
            } else if (token == "hundred") {
                if (group < 1 || group > 9) return null;
                group *= 100;
            } else {
                int unit = Array.IndexOf(Units, token);
                int value = unit >= 0 ? unit : Array.IndexOf(Tens, token) * 10;
                long remainder = group % 100;
                if (value < 0 || (remainder != 0 && (remainder < 20 || remainder % 10 != 0 || value >= 10)))
                    return null;
                group += value;
            }
        }
        return total + group;
    }

    static float[] ChangeRate(float[] samples, double rate) {
        var result = new float[(int)((samples.Length - 1) / rate)];
        for (int i = 0; i < result.Length; ++i) {
            double position = i * rate;
            int left = (int)position;
            result[i] = samples[left] + (float)(position - left) * (samples[left + 1] - samples[left]);
        }
        return result;
    }

    internal static string Verify(string text, float[] samples, Func<float[], string> recognize) {
        if (string.IsNullOrEmpty(text) || samples.Length < 2 || samples.Length > 27 * 16000) return text;
        var matches = Dollar.Matches(text);
        if (matches.Count != 1 || text.IndexOf("cents", StringComparison.OrdinalIgnoreCase) >= 0) return text;
        long? original = ReadAmount(text);
        if (!original.HasValue) return text;
        long? faster = ReadAmount(recognize(ChangeRate(samples, 1.04)));
        if (!faster.HasValue || faster == original) return text;
        if (ReadAmount(recognize(ChangeRate(samples, 0.92))) != faster) return text;
        var number = matches[0].Groups["number"];
        return text.Remove(number.Index, number.Length).Insert(number.Index,
            faster.Value.ToString("N0", CultureInfo.InvariantCulture));
    }
}
