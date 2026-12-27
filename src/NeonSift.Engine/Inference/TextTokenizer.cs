using Microsoft.ML.Tokenizers;

namespace NeonSift.Engine.Inference;

/// <summary>
/// Turns search text into the token ids the text encoder takes. Lives above the backends, so
/// every backend is fed the same ids.
/// </summary>
internal sealed class TextTokenizer
{
    private readonly SentencePieceTokenizer _tokenizer;
    private readonly TextInput _text;

    private TextTokenizer(SentencePieceTokenizer tokenizer, TextInput text)
    {
        _tokenizer = tokenizer;
        _text = text;
    }

    /// <summary>Ids per text.</summary>
    public int Length => _text.Length;

    /// <summary>Loads the SentencePiece model the manifest names.</summary>
    public static TextTokenizer Load(string path, TextInput text)
    {
        using var stream = File.OpenRead(path);

        // No start token; the end token is added below, where the cut to length is made.
        return new TextTokenizer(SentencePieceTokenizer.Create(stream, addBeginningOfSentence: false, addEndOfSentence: false), text);
    }

    /// <summary>
    /// The text's tokens, then the end token, then padding, exactly <see cref="Length"/> ids.
    /// Text too long for the model is cut, keeping the end token, as the reference tokenizer does.
    /// </summary>
    public int[] Encode(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var prepared = _text.LowerCase ? text.ToLowerInvariant() : text;
        var ids = _tokenizer.EncodeToIds(prepared, addBeginningOfSentence: false, addEndOfSentence: false);

        var result = new int[_text.Length];
        var kept = Math.Min(ids.Count, _text.Length - 1);
        for (var i = 0; i < kept; i++)
        {
            result[i] = ids[i];
        }

        result[kept] = _text.EndToken;
        if (_text.PadToken != 0)
        {
            result.AsSpan(kept + 1).Fill(_text.PadToken);
        }

        return result;
    }
}
