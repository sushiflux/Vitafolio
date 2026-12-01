// Copyright (c) 2026 SushiFlux
// Licensed under the AGPL-3.0-only.

using System.Text.Json;
using Cv.Server.Data;
using Cv.Server.Errors;

namespace Cv.Server.Ai;

public static class AiResponseParser
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    public static string ExtractJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";

        var text = raw.Trim();

        // 1. Check for markdown code fences ```json ... ``` or ``` ... ```
        if (FencedContent(text) is { } fenced && !string.IsNullOrWhiteSpace(fenced))
        {
            text = fenced.Trim();
        }

        // 2. Locate outer JSON braces { ... }
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return text.Substring(start, end - start + 1);
        }

        return text;
    }

    private const string Fence = "```";

    /// <summary>
    /// The text between the first code fence (optionally tagged "json") and the next fence, or null without a closing fence. Plain index
    /// searches instead of a regex: the pasted answer is up to 200,000 characters of untrusted text, and a backtracking pattern with
    /// whitespace runs on both sides of a lazy group takes cubic time on a fence followed by blanks.
    /// </summary>
    internal static string? FencedContent(string text)
    {
        var open = text.IndexOf(Fence, StringComparison.Ordinal);
        if (open < 0) return null;
        var start = open + Fence.Length;
        if (string.Compare(text, start, "json", 0, 4, StringComparison.OrdinalIgnoreCase) == 0) start += 4;
        var close = text.IndexOf(Fence, start, StringComparison.Ordinal);
        return close < 0 ? null : text[start..close];
    }

    public static object ParseAndDePseudonymize(
        string task,
        string rawResponse,
        UserProfile? profile,
        bool pseudonymized
    )
    {
        var json = ExtractJson(rawResponse);
        if (string.IsNullOrWhiteSpace(json) || !json.TrimStart().StartsWith('{'))
        {
            throw ApiException.BadRequest(
                "ai.invalid_json",
                "Die KI-Antwort enthielt kein gültiges JSON. Bitte nutzen Sie die Schaltfläche 'Korrektur-Prompt kopieren'."
            );
        }

        var pMap = AiPseudonymizer.ExtractMap(profile);

        try
        {
            return task switch
            {
                AiTasks.GenerateCoverLetter => ParseCoverLetter(json, pMap, pseudonymized),
                AiTasks.AnalyzeJobPosting => ParseJobAnalysis(json, pMap, pseudonymized),
                AiTasks.GenerateSummary => ParseSummary(json, pMap, pseudonymized),
                AiTasks.ImproveBulletPoint => ParseImproveBullet(json, pMap, pseudonymized),
                AiTasks.TranslateContent => ParseTranslate(json, pMap, pseudonymized),
                _ => throw ApiException.BadRequest("ai.unsupported_task", $"Unbekannte KI-Aufgabe '{task}'.")
            };
        }
        catch (JsonException)
        {
            throw ApiException.BadRequest(
                "ai.parse_failed",
                "The structure of the AI answer could not be read. Ask the AI to answer with valid JSON only."
            );
        }
    }

    // The answer is untrusted text from an AI or pasted by hand: a missing list or field, or a null inside a list, is treated as empty
    // instead of failing with an unexpected error (and the UI always gets lists it can iterate)

    private static AiCoverLetterResult ParseCoverLetter(string json, AiPseudonymizer.ReplacementMap pMap, bool pseudonymized)
    {
        var res = JsonSerializer.Deserialize<AiCoverLetterResult>(json, JsonOptions)
                  ?? throw new JsonException("Parsed cover letter result was null.");

        if (string.IsNullOrWhiteSpace(res.Subject) || string.IsNullOrWhiteSpace(res.Body))
        {
            throw ApiException.BadRequest(
                "ai.missing_fields",
                "Das Anschreiben enthält keinen Betreff oder Textkörper. Bitte prüfen Sie die Eingabe."
            );
        }

        string T(string? value) => Text(value, pMap, pseudonymized);
        return new AiCoverLetterResult(
            Subject: T(res.Subject),
            Salutation: T(res.Salutation),
            Opening: T(res.Opening),
            Body: T(res.Body),
            Closing: T(res.Closing),
            KeyMatches: Texts(res.KeyMatches, pMap, pseudonymized)
        );
    }

    private static AiJobAnalysisResult ParseJobAnalysis(string json, AiPseudonymizer.ReplacementMap pMap, bool pseudonymized)
    {
        var res = JsonSerializer.Deserialize<AiJobAnalysisResult>(json, JsonOptions)
                  ?? throw new JsonException("Parsed job analysis result was null.");

        string T(string? value) => Text(value, pMap, pseudonymized);
        return new AiJobAnalysisResult(
            MatchScore: Math.Clamp(res.MatchScore, 0, 100),
            Summary: T(res.Summary),
            MatchedRequirements: (res.MatchedRequirements ?? []).OfType<MatchedRequirement>()
                .Select(m => new MatchedRequirement(Requirement: T(m.Requirement), CandidateMatch: T(m.CandidateMatch))).ToList(),
            MissingRequirements: (res.MissingRequirements ?? []).OfType<MissingRequirement>()
                .Select(m => new MissingRequirement(Requirement: T(m.Requirement), Suggestion: T(m.Suggestion))).ToList(),
            Tips: Texts(res.Tips, pMap, pseudonymized)
        );
    }

    private static AiSummaryResult ParseSummary(string json, AiPseudonymizer.ReplacementMap pMap, bool pseudonymized)
    {
        var res = JsonSerializer.Deserialize<AiSummaryResult>(json, JsonOptions)
                  ?? throw new JsonException("Parsed summary result was null.");

        return new AiSummaryResult(
            ShortSummary: Text(res.ShortSummary, pMap, pseudonymized),
            BulletPoints: Texts(res.BulletPoints, pMap, pseudonymized)
        );
    }

    private static AiImproveBulletResult ParseImproveBullet(string json, AiPseudonymizer.ReplacementMap pMap, bool pseudonymized)
    {
        var res = JsonSerializer.Deserialize<AiImproveBulletResult>(json, JsonOptions)
                  ?? throw new JsonException("Parsed bullet improvement was null.");

        return new AiImproveBulletResult(
            Improved: Text(res.Improved, pMap, pseudonymized),
            Alternatives: Texts(res.Alternatives, pMap, pseudonymized),
            Explanation: Text(res.Explanation, pMap, pseudonymized)
        );
    }

    private static AiTranslateResult ParseTranslate(string json, AiPseudonymizer.ReplacementMap pMap, bool pseudonymized)
    {
        var res = JsonSerializer.Deserialize<AiTranslateResult>(json, JsonOptions)
                  ?? throw new JsonException("Parsed translate result was null.");

        return new AiTranslateResult(
            TranslatedText: Text(res.TranslatedText, pMap, pseudonymized),
            Items: res.Items?.OfType<TranslatedItem>().Select(i => new TranslatedItem(i.Key ?? "", Text(i.Translation, pMap, pseudonymized))).ToList()
        );
    }

    private static string Text(string? value, AiPseudonymizer.ReplacementMap pMap, bool pseudonymized) =>
        pseudonymized ? AiPseudonymizer.DePseudonymize(value ?? "", pMap) : value ?? "";

    private static List<string> Texts(IEnumerable<string?>? values, AiPseudonymizer.ReplacementMap pMap, bool pseudonymized) =>
        (values ?? []).OfType<string>().Select(v => Text(v, pMap, pseudonymized)).ToList();
}
