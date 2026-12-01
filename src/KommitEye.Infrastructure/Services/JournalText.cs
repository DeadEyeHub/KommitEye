using System.Text.RegularExpressions;

namespace KommitEye.Services;

public static class JournalText
{
    // Display compatibility for 4.2.0/4.2.1 journal entries. Never strip arbitrary
    // Cyrillic text from model responses, Git content or error details.
    public static string ForDisplay(string text) => Regex.Replace(text,
        @"(?m)(^| \| )(Review started / Ревью начато(?= \| run=)|Tool error / Ошибка инструмента(?= [^\r\n]* \| call_id=))",
        match => match.Groups[1].Value + (match.Groups[2].Value.StartsWith("Review", StringComparison.Ordinal) ? "Review started" : "Tool error"));
}
