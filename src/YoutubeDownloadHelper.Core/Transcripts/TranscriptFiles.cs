using System.Text;
using YoutubeDownloadHelper.Core.Runner;

namespace YoutubeDownloadHelper.Core.Transcripts;

/// <summary>Where transcript and caption files go (PLAN.md §5.8).</summary>
public static class TranscriptFiles
{
    /// <summary>Replaces the video's extension: <c>2005-04-24 - Me at the zoo.transcript.md</c>.</summary>
    public const string Suffix = ".transcript.md";

    /// <summary>UTF-8 without a byte order mark.</summary>
    public static Encoding Encoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>The transcript next to <paramref name="videoPath"/>, with the same name and <see cref="Suffix"/>.</summary>
    public static string PathFor(string videoPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);

        return Path.Combine(Path.GetDirectoryName(videoPath) ?? "", Path.GetFileNameWithoutExtension(videoPath) + Suffix);
    }

    /// <summary>
    /// The caption file yt-dlp writes with <c>-P subtitle:&lt;workDir&gt;</c> and
    /// <c>-o subtitle:</c><see cref="YtDlpTemplates.CaptionOutput"/>: <c>&lt;workDir&gt;\captions.&lt;key&gt;.vtt</c>
    /// (spike #114: yt-dlp's own <c>requested_subtitles</c> paths are not where the file ends up).
    /// </summary>
    public static string CaptionPath(string workDir, string trackKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(trackKey);

        return Path.Combine(workDir, "captions." + trackKey + ".vtt");
    }
}
