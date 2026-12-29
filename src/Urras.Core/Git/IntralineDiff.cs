using System.Text.RegularExpressions;

namespace Urras.Core.Git;

// A piece of a changed line; Changed marks the words that differ from the paired line
public readonly record struct InlineSegment(string Text, bool Changed);

// How much of a changed line is marked: only the characters that differ, or each whole word holding a change
public enum InlineHighlight
{
    Characters,
    Words
}

// Finds the words that changed between a removed line and the added line that replaced it
public static partial class IntralineDiff
{
    // Longer lines are compared by common start and end only, to keep large diffs fast
    private const int MAX_TOKENS = 400;

    // Below this share of unchanged text the lines are treated as unrelated, and nothing is highlighted
    private const double MIN_SIMILARITY = 0.3;

    [GeneratedRegex(@"\w+|\s+|.", RegexOptions.CultureInvariant)]
    private static partial Regex TokenRegex();

    public static (List<InlineSegment> Old, List<InlineSegment> New) Compare(
        string oldText, string newText, InlineHighlight highlight = InlineHighlight.Words)
    {
        List<string> oldTokens = highlight == InlineHighlight.Words ? Tokenize(oldText) : Characters(oldText);
        List<string> newTokens = highlight == InlineHighlight.Words ? Tokenize(newText) : Characters(newText);

        bool[] oldKept;
        bool[] newKept;
        if (oldTokens.Count > MAX_TOKENS || newTokens.Count > MAX_TOKENS)
            (oldKept, newKept) = CommonEnds(oldTokens, newTokens);
        else
            (oldKept, newKept) = LongestCommonSubsequence(oldTokens, newTokens);

        int keptLength = oldTokens.Where((_, index) => oldKept[index]).Sum(token => token.Length);
        int longest = Math.Max(oldText.Length, newText.Length);
        if (longest == 0 || (double)keptLength / longest < MIN_SIMILARITY)
            return (Whole(oldText), Whole(newText));

        if (highlight == InlineHighlight.Characters)
            JoinScraps(oldTokens, oldKept, newTokens, newKept);
        return (Merge(oldTokens, oldKept), Merge(newTokens, newKept));
    }

    // Each character on its own; a pair of surrogates stays together
    private static List<string> Characters(string text)
    {
        List<string> characters = new List<string>(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            if (char.IsHighSurrogate(text[index]) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
                characters.Add(text.Substring(index++, 2));
            else
                characters.Add(text[index].ToString());
        }

        return characters;
    }

    // A kept run no longer than the changes on both sides joins them, so changes read as pieces, not letters
    private static void JoinScraps(List<string> oldTokens, bool[] oldKept, List<string> newTokens, bool[] newKept)
    {
        bool changed = true;
        while (changed)
        {
            changed = false;
            List<(int OldStart, int NewStart, int Length)> runs = KeptRuns(oldKept, newKept);
            for (int index = 1; index < runs.Count - 1; index++)
            {
                (int oldStart, int newStart, int length) = runs[index];
                (int beforeOld, int beforeNew, int beforeLength) = runs[index - 1];
                (int afterOld, int afterNew, int _) = runs[index + 1];
                int before = Math.Max(oldStart - (beforeOld + beforeLength), newStart - (beforeNew + beforeLength));
                int after = Math.Max(afterOld - (oldStart + length), afterNew - (newStart + length));
                if (length > before || length > after)
                    continue;
                for (int offset = 0; offset < length; offset++)
                {
                    oldKept[oldStart + offset] = false;
                    newKept[newStart + offset] = false;
                }

                changed = true;
                break;
            }
        }
    }

    // The unchanged runs both lines share, in order, with a zero-length run at each end to measure against
    private static List<(int OldStart, int NewStart, int Length)> KeptRuns(bool[] oldKept, bool[] newKept)
    {
        List<(int, int, int)> runs = new List<(int, int, int)> { (0, 0, 0) };
        int a = 0;
        int b = 0;
        while (a < oldKept.Length && b < newKept.Length)
        {
            if (!oldKept[a])
            {
                a++;
                continue;
            }

            if (!newKept[b])
            {
                b++;
                continue;
            }

            int start = a;
            int startNew = b;
            while (a < oldKept.Length && b < newKept.Length && oldKept[a] && newKept[b])
            {
                a++;
                b++;
            }

            runs.Add((start, startNew, a - start));
        }

        runs.Add((oldKept.Length, newKept.Length, 0));
        return runs;
    }

    private static List<string> Tokenize(string text)
    {
        return TokenRegex().Matches(text).Select(match => match.Value).ToList();
    }

    private static (bool[], bool[]) LongestCommonSubsequence(List<string> first, List<string> second)
    {
        int[,] lengths = new int[first.Count + 1, second.Count + 1];
        for (int i = first.Count - 1; i >= 0; --i)
        {
            for (int j = second.Count - 1; j >= 0; --j)
            {
                lengths[i, j] = first[i] == second[j] ? lengths[i + 1, j + 1] + 1
                                                      : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
            }
        }

        bool[] firstKept = new bool[first.Count];
        bool[] secondKept = new bool[second.Count];
        int a = 0;
        int b = 0;
        while (a < first.Count && b < second.Count)
        {
            if (first[a] == second[b])
            {
                firstKept[a++] = true;
                secondKept[b++] = true;
            }
            else if (lengths[a + 1, b] >= lengths[a, b + 1])
                ++a;
            else
                ++b;
        }

        return (firstKept, secondKept);
    }

    private static (bool[], bool[]) CommonEnds(List<string> first, List<string> second)
    {
        bool[] firstKept = new bool[first.Count];
        bool[] secondKept = new bool[second.Count];

        int start = 0;
        while (start < first.Count && start < second.Count && first[start] == second[start])
        {
            firstKept[start] = true;
            secondKept[start] = true;
            ++start;
        }

        int end = 0;
        while (end < first.Count - start && end < second.Count - start &&
               first[first.Count - 1 - end] == second[second.Count - 1 - end])
        {
            firstKept[first.Count - 1 - end] = true;
            secondKept[second.Count - 1 - end] = true;
            ++end;
        }

        return (firstKept, secondKept);
    }

    private static List<InlineSegment> Merge(List<string> tokens, bool[] kept)
    {
        List<InlineSegment> segments = new List<InlineSegment>();
        for (int i = 0; i < tokens.Count; ++i)
        {
            bool changed = !kept[i];
            if (segments.Count > 0 && segments[^1].Changed == changed)
                segments[^1] = segments[^1] with { Text = segments[^1].Text + tokens[i] };
            else
                segments.Add(new InlineSegment(tokens[i], changed));
        }

        return segments;
    }

    private static List<InlineSegment> Whole(string text)
    {
        List<InlineSegment> segments = new List<InlineSegment>();
        if (text.Length > 0)
            segments.Add(new InlineSegment(text, false));
        return segments;
    }
}
