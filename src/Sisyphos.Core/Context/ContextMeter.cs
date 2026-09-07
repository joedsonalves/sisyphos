using System.Text.Json;

namespace Sisyphos.Core.Context;

/// <param name="Window">Tokens the model is carrying: input plus both cache numbers.</param>
/// <param name="Input">Fresh input on the last request.</param>
/// <param name="CacheCreated">What was written to cache on the last request.</param>
/// <param name="CacheRead">What was read from cache. Dominates a long session.</param>
/// <param name="Transcript">Where this was read from, so the number can be checked by hand.</param>
/// <param name="Read">When.</param>
public sealed record ContextReading(
    int Window,
    int Input,
    int CacheCreated,
    int CacheRead,
    string Transcript,
    DateTimeOffset Read)
{
    public static ContextReading None { get; } = new(0, 0, 0, 0, string.Empty, DateTimeOffset.MinValue);

    /// <summary>False when no transcript could be read. Not the same as "the window is empty".</summary>
    public bool Measured => Transcript.Length > 0;
}

/// <summary>
/// Reads how full a session's context window is, out of the transcript Claude Code writes.
/// </summary>
/// <remarks>
/// ⚠️ <b>The window is <c>input_tokens</c> plus <b>both</b> cache numbers.</b> Output is excluded;
/// cache read is included, and including it is the whole point — measured on this project's own
/// session on 07/09/2026: input 2, cache created 3,019, cache read 746,514. Leaving cache read out
/// would have reported a window of three thousand tokens for a session carrying three quarters of
/// a million. That is not a rounding error, it is two orders of magnitude, and it would mean the
/// ceiling never fires and a chair never rotates.
///
/// ⚠️ <b>No transcript is not a full window and not an empty one — it is no reading.</b> The
/// ceiling must not fire on it. Guessing would rotate a chair on its first turn, throwing away a
/// session that had done nothing wrong, for ever, every time.
/// </remarks>
public static class ContextMeter
{
    /// <summary>Where Claude Code keeps transcripts for a project.</summary>
    /// <remarks>
    /// The folder name is the project path with every character that is not a letter or a digit
    /// replaced by a hyphen — so <c>C:\A\B C</c> becomes <c>C--A-B-C</c>. Derived by reading the
    /// real folder rather than from documentation, and worth re-checking if Claude Code ever
    /// changes it, because the failure is silent: no folder means no reading means no ceiling.
    /// </remarks>
    public static string FolderFor(string projectRoot, string? home = null)
    {
        var encoded = new string([.. Path.GetFullPath(projectRoot).Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-')]);

        return Path.Combine(
            home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude",
            "projects",
            encoded);
    }

    /// <summary>The transcript most recently written for this project, or null when there is none.</summary>
    /// <remarks>
    /// By modification time rather than by session id, because SISYPHOS does not know the id: the
    /// session picks its own, and the only thing tying a transcript to a chair is that the chair's
    /// window was the last thing writing in that folder. Fragile enough to be worth saying: with
    /// two chairs open on one project, the newest file belongs to whichever spoke last.
    /// </remarks>
    public static string? NewestTranscript(string projectRoot, string? home = null)
    {
        var folder = FolderFor(projectRoot, home);

        if (!Directory.Exists(folder))
        {
            return null;
        }

        return Directory.EnumerateFiles(folder, "*.jsonl")
            .Select(f => new FileInfo(f))
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }

    /// <summary>Reads the last usage line out of a transcript.</summary>
    /// <remarks>
    /// From the end backwards, and stopping at the first line that has one. A transcript is
    /// megabytes of JSON and the answer is almost always in the last few lines; parsing the whole
    /// file to find it would make the ceiling check expensive enough to run rarely, which is the
    /// same as not having one.
    /// </remarks>
    public static ContextReading Read(string transcript, TimeProvider? clock = null)
    {
        if (!File.Exists(transcript))
        {
            return ContextReading.None;
        }

        try
        {
            foreach (var line in Tail(transcript, 400))
            {
                if (Usage(line) is not { } usage)
                {
                    continue;
                }

                var input = Number(usage, "input_tokens");
                var created = Number(usage, "cache_creation_input_tokens");
                var read = Number(usage, "cache_read_input_tokens");

                return new ContextReading(
                    input + created + read,
                    input,
                    created,
                    read,
                    transcript,
                    (clock ?? TimeProvider.System).GetUtcNow());
            }
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            // A transcript being written while it is read is the ordinary case, not a failure. No
            // reading this second is fine; the ceiling simply does not fire until the next one.
            return ContextReading.None;
        }

        return ContextReading.None;
    }

    /// <summary>Reads the newest transcript for a project.</summary>
    public static ContextReading ReadNewest(string projectRoot, string? home = null, TimeProvider? clock = null) =>
        NewestTranscript(projectRoot, home) is { } transcript
            ? Read(transcript, clock)
            : ContextReading.None;

    private static JsonElement? Usage(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);

            if (document.RootElement.ValueKind is not JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("message", out var message) ||
                message.ValueKind is not JsonValueKind.Object ||
                !message.TryGetProperty("usage", out var usage))
            {
                return null;
            }

            // Cloned: the document is disposed on the way out of this method and the element would
            // point at freed memory.
            return usage.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int Number(JsonElement usage, string name) =>
        usage.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.Number
            ? value.GetInt32()
            : 0;

    /// <summary>The last <paramref name="lines"/> lines, newest first, without reading the whole file.</summary>
    private static IEnumerable<string> Tail(string file, int lines)
    {
        var all = new LinkedList<string>();

        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);

        while (reader.ReadLine() is { } line)
        {
            all.AddLast(line);
            if (all.Count > lines)
            {
                all.RemoveFirst();
            }
        }

        return all.Reverse();
    }
}
