namespace ArgumentMap.AI;

public sealed record SourceSentence(string Id, string Text, int Start, int Length);

public static class SourceSentences
{
    // Preserve exact UTF-16 offsets/text. Commas do not split conditions from their conclusions.
    // Punctuation inside quotes/brackets does not end the enclosing sentence.
    public static IReadOnlyList<SourceSentence> Split(string input)
    {
        var result = new List<SourceSentence>();
        var closing = new Stack<char>();
        var start = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (closing.TryPeek(out var end) && c == end) closing.Pop();
            else if (c == '“') closing.Push('”');
            else if (c == '‘') closing.Push('’');
            else if (c == '「') closing.Push('」');
            else if (c == '『') closing.Push('』');
            else if (c == '(') closing.Push(')');
            else if (c == '（') closing.Push('）');
            else if (c == '"') closing.Push('"');

            var period = c == '.' && (i + 1 == input.Length || char.IsWhiteSpace(input[i + 1]));
            if ((closing.Count == 0 && (c is '。' or '！' or '？' or '!' or '?' || period)) || c is '\r' or '\n')
            {
                if (c is '\r' or '\n') closing.Clear();
                Add(i + 1);
            }
        }
        Add(input.Length);
        return result;

        void Add(int end)
        {
            var a = start;
            var b = end;
            while (a < b && char.IsWhiteSpace(input[a])) a++;
            while (b > a && char.IsWhiteSpace(input[b - 1])) b--;
            if (b > a) result.Add(new SourceSentence($"S{result.Count + 1}", input[a..b], a, b - a));
            start = end;
        }
    }
}
