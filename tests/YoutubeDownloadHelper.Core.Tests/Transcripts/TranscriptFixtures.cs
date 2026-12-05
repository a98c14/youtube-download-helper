using System.Text;
using System.Text.Json.Nodes;
using YoutubeDownloadHelper.Core.Transcripts;

namespace YoutubeDownloadHelper.Core.Tests.Transcripts;

/// <summary>
/// The real captures of spike #114 in <c>Transcripts/Fixtures/</c>: VTT tracks (each with a <c>NOTE</c> naming its
/// source) and resolve JSON trimmed to the fields the transcript code reads (<c>_fixture_note</c>).
/// </summary>
internal static class TranscriptFixtures
{
    public static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Transcripts", "Fixtures", name), Encoding.UTF8);

    public static TranscriptInfo Info(string name) =>
        TranscriptInfo.Parse(Read(name + ".json")) ?? throw new InvalidOperationException(name + " is not a video.");

    /// <summary>A fixture's resolve JSON, changed by <paramref name="edit"/>.</summary>
    public static TranscriptInfo Info(string name, Action<JsonObject> edit)
    {
        var json = JsonNode.Parse(Read(name + ".json"))!.AsObject();
        edit(json);
        return TranscriptInfo.Parse(json.ToJsonString()) ?? throw new InvalidOperationException(name + " is not a video.");
    }

    public static VttDocument Vtt(string name) => VttParser.Parse(Read(name));
}
