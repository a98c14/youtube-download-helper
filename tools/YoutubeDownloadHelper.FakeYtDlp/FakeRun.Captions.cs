using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace YoutubeDownloadHelper.FakeYtDlp;

/// <summary>
/// Caption tracks (spike #114): the <c>captions</c> parameter picks what the video has, and <c>--write-subs</c> /
/// <c>--write-auto-subs</c> with <c>--sub-langs</c> write the matching tracks as VTT (the spike's real captures).
/// </summary>
internal sealed partial class FakeRun
{
    /// <summary>
    /// <c>manual</c> (manual <c>en</c>, automatic <c>en-orig</c> and <c>de</c>), <c>auto</c> (automatic only),
    /// <c>429</c> (as <c>auto</c>, but every caption request fails with HTTP 429) or <c>none</c> (the default). A
    /// <c>captionsfile</c> holding one of these wins, read on every run, so a test can change it between runs.
    /// </summary>
    private string CaptionMode
    {
        get
        {
            if (request.Text("captionsfile") is { Length: > 0 } file && File.Exists(file))
            {
                return File.ReadAllText(file).Trim();
            }

            return request.Text("captions", "none");
        }
    }

    private IReadOnlyList<string> CaptionKeys(bool manual) => (CaptionMode, manual) switch
    {
        ("manual", true) => ["en"],
        ("manual" or "auto" or "429", false) => ["en-orig", "de"],
        _ => [],
    };

    private PyDict CaptionTracks(bool manual)
    {
        var tracks = new PyDict();
        foreach (var key in CaptionKeys(manual))
        {
            tracks.Add(key, new[]
            {
                new PyDict { { "ext", "json3" }, { "url", $"https://fake.test/captions/{key}.json3" } },
                new PyDict { { "ext", "vtt" }, { "url", $"https://fake.test/captions/{key}.vtt" }, { "name", key } },
            });
        }

        return tracks;
    }

    /// <summary>
    /// Writes the requested caption tracks to <c>-P subtitle:</c> with the <c>-o subtitle:</c> template
    /// (<c>&lt;name&gt;.&lt;key&gt;.vtt</c>). A failed request is a <c>WARNING:</c> under <c>-i</c>, otherwise an
    /// <c>ERROR:</c> that ends the run (the returned exit code). Null: carry on.
    /// </summary>
    private int? WriteCaptions(VideoInfo info)
    {
        if (!options.WriteSubs && !options.WriteAutoSubs)
        {
            return null;
        }

        var patterns = options.SubLangs.Select(p => new Regex("^(?:" + p + ")$", RegexOptions.CultureInvariant)).ToList();
        var chosen = new List<(string Key, bool Manual)>();
        foreach (var (manual, wanted) in new[] { (true, options.WriteSubs), (false, options.WriteAutoSubs) })
        {
            foreach (var key in wanted ? CaptionKeys(manual) : [])
            {
                if (patterns.Any(p => p.IsMatch(key)) && !chosen.Exists(c => c.Key == key))
                {
                    chosen.Add((key, manual));
                }
            }
        }

        if (chosen.Count == 0)
        {
            Screen($"[info] There are no subtitles for the requested languages");
            return null;
        }

        var template = options.SubtitleTemplate ?? "%(title)s [%(id)s].%(ext)s";
        var rendered = OutputTemplate.Render(template, Fields(new Plan(info, [], "", "vtt", 0), "vtt", null), sanitize: true);
        var stem = rendered.EndsWith(".vtt", StringComparison.Ordinal) ? rendered[..^4] : rendered;
        var folder = Path.GetFullPath(options.SubtitlePath ?? options.HomePath ?? Environment.CurrentDirectory);
        foreach (var (key, manual) in chosen)
        {
            if (CaptionMode == "429")
            {
                var message = $"Unable to download video subtitles for '{key}': HTTP Error 429: Too Many Requests";
                if (!options.IgnoreErrors)
                {
                    return Fail("ERROR: " + message);
                }

                console.Err("WARNING: " + message);
                continue;
            }

            var path = Path.Combine(folder, $"{stem}.{key}.vtt");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Screen($"[info] Writing video subtitles to: {path}");
            File.WriteAllText(path, Caption(manual), new UTF8Encoding(false));
        }

        return null;
    }

    /// <summary>A real manual track (plain cues) or a real automatic one (rolling, with word timings).</summary>
    private static string Caption(bool manual)
    {
        var name = manual ? "captions.manual.vtt" : "captions.automatic.vtt";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The resource {name} is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
