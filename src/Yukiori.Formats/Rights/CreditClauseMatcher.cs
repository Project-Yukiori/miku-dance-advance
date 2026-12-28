// Copyright (c) 2026 luochen Yukitsune.
// SPDX-License-Identifier: MPL-2.0
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Globalization;

namespace Yukiori.Formats.Rights;

/// <summary>
/// Scan both kinds of credit evidence together in the analyzer's bounded input.
/// Two independent regex timeouts could otherwise hide just the required clause.
/// Keep the first index of each kind for the existing sanitized excerpt path.
/// </summary>
internal static class CreditClauseMatcher
{
    public static (int Required, int Optional) Find(ReadOnlySpan<char> text)
    {
        int required = -1, optional = -1;
        for (int i = 0; i < text.Length && (required < 0 || optional < 0); i++)
        {
            ReadOnlySpan<char> tail = text[i..];
            TermPolicyState state = tail[0] switch
            {
                '无' or '不' when tail[1..].StartsWith("需署名") => TermPolicyState.Allowed,
                '需' when tail.StartsWith("需署名") && (i == 0 || text[i - 1] is not ('无' or '不'))
                    => TermPolicyState.Conditional,
                '署' when tail.StartsWith("署名任意") => TermPolicyState.Allowed,
                '必' when tail.StartsWith("必須署名") || tail.StartsWith("必须署名") => TermPolicyState.Conditional,
                '借' when tail.StartsWith("借物表必写") => TermPolicyState.Conditional,
                '请' when tail.StartsWith("请标注作者") => TermPolicyState.Conditional,
                '作' when tail.StartsWith("作者名記載必須") || tail.StartsWith("作者名の記載必須")
                    => TermPolicyState.Conditional,
                'ク' when tail.StartsWith("クレジット") => Japanese(tail["クレジット".Length..]),
                'c' or 'C' or 'm' or 'M' or 'a' or 'A' when i == 0 || !IsWord(text[i - 1])
                    => English(text[..i], tail),
                _ => TermPolicyState.Unknown,
            };
            if (state == TermPolicyState.Conditional && required < 0) required = i;
            if (state == TermPolicyState.Allowed && optional < 0) optional = i;
        }

        return (required, optional);
    }

    private static TermPolicyState Japanese(ReadOnlySpan<char> suffix)
    {
        if (suffix.StartsWith("不要") || suffix.StartsWith("任意") || suffix.StartsWith("表記任意"))
            return TermPolicyState.Allowed;
        if (suffix.StartsWith("記載") || suffix.StartsWith("表記")) suffix = suffix[2..];
        if (!suffix.StartsWith("必須")) return TermPolicyState.Unknown;
        return suffix.StartsWith("必須ではない") ? TermPolicyState.Allowed : TermPolicyState.Conditional;
    }

    private static TermPolicyState English(ReadOnlySpan<char> before, ReadOnlySpan<char> tail)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        if (Phrase(tail, "must", "credit") || Phrase(tail, "attribution", "required"))
            return TermPolicyState.Conditional;
        if (!tail.StartsWith("credit", comparison)) return TermPolicyState.Unknown;

        var suffix = tail["credit".Length..].TrimStart();
        if (suffix.StartsWith("notation", comparison)) suffix = suffix["notation".Length..].TrimStart();
        else if (suffix.Length < tail.Length - "credit".Length && Phrase(suffix, "is", "required"))
            suffix = suffix["is".Length..].TrimStart();
        else
        {
            var option = suffix.StartsWith("is", comparison) ? suffix[2..].TrimStart() : suffix;
            if (EndsCue(option, "optional") || EndsCue(option, "unnecessary") || Phrase(option, "not", "required"))
                return TermPolicyState.Allowed;
        }

        if (!EndsCue(suffix, "required")) return TermPolicyState.Unknown;
        var prefix = before.TrimEnd(" \t");
        if (prefix.Length < before.Length && prefix.EndsWith("no", comparison) &&
            (prefix.Length == 2 || !IsWord(prefix[^3])))
            return TermPolicyState.Allowed;
        return TermPolicyState.Conditional;
    }

    private static bool Phrase(ReadOnlySpan<char> text, string first, string last) =>
        text.StartsWith(first, StringComparison.OrdinalIgnoreCase) &&
        text.Length > first.Length && char.IsWhiteSpace(text[first.Length]) &&
        EndsCue(text[first.Length..].TrimStart(), last);

    private static bool EndsCue(ReadOnlySpan<char> text, string word) =>
        text.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
        (text.Length == word.Length || !IsWord(text[word.Length]));

    // Same Unicode word boundaries as the previous culture-invariant English cues.
    private static bool IsWord(char c) =>
        char.IsLetterOrDigit(c) || c is '\u200C' or '\u200D' ||
        char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.ConnectorPunctuation;
}
