using System.Net;
using System.Text;
using System.Text.Json;
using BiliNative.Subtitles.Audio;
using BiliNative.Subtitles.Cache;
using BiliNative.Subtitles.Pipeline;
using BiliNative.Subtitles.Recognition;
using BiliNative.Subtitles.Security;
using BiliNative.Subtitles.Services;
using BiliNative.Subtitles.Translation;

namespace BiliNative.Subtitles.Smoke;

internal static class OfflineChecks
{
    private static int s_failures;

    private static void Check(bool condition, string name)
    {
        if (!condition)
        {
            s_failures++;
        }

        Console.WriteLine($"  [{(condition ? "ok" : "FAIL")}] {name}");
    }

    private static void Section(string title)
    {
        Console.WriteLine();
        Console.WriteLine("== " + title);
    }

    private static async Task<SubtitleServiceException?> Fails(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (SubtitleServiceException ex)
        {
            return ex;
        }
    }

    public static async Task<int> RunAsync(string work)
    {
        s_failures = 0;
        await SegmentIndexAndClipsAsync(work);
        await OpenAiTranscriptionAsync();
        await DeepgramAsync();
        WordGrouping();
        await GeminiRecognitionAsync();
        ErrorMapping();
        await RetryAndRateLimitAsync();
        await DeepLAsync();
        await OpenAiChatAsync();
        await AnthropicAsync();
        await GeminiAsync();
        Cache(work);
        await SessionAsync(work);
        Credentials(work);
        return s_failures;
    }

    #region Audio

    private static async Task SegmentIndexAndClipsAsync(string work)
    {
        Section("DASH audio: segment index, range requests, clip remux");
        var dash = SyntheticDash.Create(fragments: 30);
        var index = SidxIndex.Parse(dash.File.AsSpan((int)dash.Index.Start, (int)(dash.Index.End - dash.Index.Start + 1)), dash.Index.Start);
        Check(index.Count == 30, $"sidx lists 30 subsegments ({index.Count})");
        Check(index.Select(r => r.Offset).SequenceEqual(dash.FragmentOffsets), "subsegment offsets match the fragment positions");
        Check(Math.Abs(index[5].Start - 10) < 1e-9 && Math.Abs(index[5].Duration - 2) < 1e-9, $"subsegment 5 spans 10-12 s ({index[5].Start}-{index[5].End})");

        var cdn = new FakeCdn(dash.File);
        using var http = new HttpClient(cdn);
        var stream = new DashAudioStream(["https://a.example/audio.m4s", "https://b.example/audio.m4s"], dash.Initialization, dash.Index);
        var headers = new[] { new KeyValuePair<string, string>("Referer", "https://www.bilibili.com/") };
        var source = new DashAudioClipSource(http, stream, headers, Path.Combine(work, "clips"));

        var clip = await source.GetClipAsync(10, 20, CancellationToken.None);
        var requests = cdn.Seen.ToArray();
        Check(requests.Length == 2, $"two range requests: init+index together, then the fragments ({requests.Length})");
        Check(requests[0].Range == $"bytes=0-{dash.Index.End}", $"first request covers init and sidx ({requests[0].Range})");
        var expectedFrom = dash.FragmentOffsets[5];
        var expectedTo = dash.FragmentOffsets[10] - 1;
        Check(requests[1].Range == $"bytes={expectedFrom}-{expectedTo}", $"second request covers subsegments 5-9 ({requests[1].Range})");
        Check(clip is not null && Math.Abs(clip.Start - 10) < 1e-9 && Math.Abs(clip.Clip.Duration - 10) < 1e-9,
            $"clip starts at 10 s and lasts 10 s ({clip?.Start}, {clip?.Clip.Duration})");
        Check(clip?.Clip.FileName == "clip.m4a" && clip.Clip.ContentType == "audio/mp4", "clip is sent as clip.m4a, audio/mp4");

        var facts = Mp4Inspect.Read(clip!.Clip.Data);
        Check(facts.MajorBrand == "M4A ", $"clip is a progressive M4A (brand '{facts.MajorBrand}')");
        Check(Math.Abs(facts.Duration - 10) < 0.001, $"clip media duration is 10 s ({facts.Duration})");
        Check(!facts.HasEmptyEdit, "decode times rebased: no leading empty edit");
        var expectedPayload = new List<byte>();
        for (var f = 5; f < 10; f++)
        {
            for (var s = 0; s < SyntheticDash.SamplesPerFragment; s++)
            {
                expectedPayload.AddRange(Enumerable.Repeat(SyntheticDash.Pattern(f, s), SyntheticDash.SampleSize));
            }
        }

        Check(facts.Payload.AsSpan().SequenceEqual(expectedPayload.ToArray()), $"samples copied unchanged ({facts.MdatPayload} bytes)");

        var overlapping = await source.GetClipAsync(9, 21, CancellationToken.None);
        Check(overlapping is not null && Math.Abs(overlapping.Start - 8) < 1e-9 && Math.Abs(overlapping.Clip.Duration - 14) < 1e-9,
            $"span 9-21 s rounds out to subsegment bounds 8-22 s ({overlapping?.Start}, {overlapping?.Clip.Duration})");
        Check(cdn.Seen.Count == 3, "index is read once and reused");
        Check(await source.GetClipAsync(100, 160, CancellationToken.None) is null, "a span past the end yields no clip");
        Check(!Directory.EnumerateFiles(Path.Combine(work, "clips")).Any(), "no temporary files left behind");

        var failover = new FakeCdn(dash.File);
        failover.ForbiddenHosts.Add("a.example");
        failover.RangeIgnoringHosts.Add("b.example");
        using var failoverHttp = new HttpClient(failover);
        var failoverStream = stream with { Urls = ["https://a.example/audio.m4s", "https://b.example/audio.m4s", "https://c.example/audio.m4s"] };
        var failoverSource = new DashAudioClipSource(failoverHttp, failoverStream, headers, Path.Combine(work, "clips"));
        var viaBackup = await failoverSource.GetClipAsync(0, 4, CancellationToken.None);
        var hosts = failover.Seen.Select(s => s.Host).ToArray();
        Check(viaBackup is not null && hosts[..3].SequenceEqual(["a.example", "b.example", "c.example"]),
            $"403 and range-ignoring hosts are skipped for the next URL ({string.Join(",", hosts)})");
        Check(hosts.Length == 4 && hosts[3] == "c.example", "the working URL is used first afterwards");

        var all = new FakeCdn(dash.File);
        all.ForbiddenHosts.Add("a.example");
        using var allHttp = new HttpClient(all);
        var broken = new DashAudioClipSource(allHttp, stream with { Urls = ["https://a.example/audio.m4s"] }, headers, Path.Combine(work, "clips"));
        var error = await Fails(() => broken.GetClipAsync(0, 4, CancellationToken.None));
        Check(error is { Kind: ServiceErrorKind.BadRequest, StatusCode: 403 }, $"all URLs failing surfaces the host's status ({error?.Kind} {error?.StatusCode})");
    }

    #endregion

    #region Recognition

    private static async Task OpenAiTranscriptionAsync()
    {
        Section("Recognition: OpenAI-compatible /audio/transcriptions");
        var server = new FakeServer();
        using var http = server.Client();
        var recognizer = new OpenAiTranscriptionRecognizer(http, new OpenAiTranscriptionOptions
        {
            Endpoint = "https://api.groq.com/openai/v1/",
            ApiKey = "gsk_secret_key",
            Model = "whisper-large-v3-turbo",
            Language = "zh",
        });
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """
            {"task":"transcribe","language":"chinese","duration":30.0,"text":"你好 世界 Hello there",
             "segments":[
               {"id":0,"start":0.0,"end":2.5,"text":" 你好 世界","no_speech_prob":0.01,"avg_logprob":-0.2},
               {"id":1,"start":3.0,"end":4.0,"text":" Thank you.","no_speech_prob":0.9,"avg_logprob":-1.5},
               {"id":2,"start":5.0,"end":7.25,"text":" Hello there ","no_speech_prob":0.1,"avg_logprob":-0.3}]}
            """);
        var clip = new AudioClip([1, 2, 3, 4], "clip.m4a", "audio/mp4", 30);
        var cues = await recognizer.TranscribeAsync(clip, CancellationToken.None);
        var request = server.Last;
        Check(request.Method == HttpMethod.Post && request.Uri.ToString() == "https://api.groq.com/openai/v1/audio/transcriptions",
            $"POST {request.Uri}");
        Check(request.Headers.Authorization?.ToString() == "Bearer gsk_secret_key", "Authorization: Bearer <key>");
        Check(request.ContentType?.StartsWith("multipart/form-data", StringComparison.Ordinal) == true, "multipart/form-data body");
        var body = request.BodyText;
        Check(Field(body, "model") == "whisper-large-v3-turbo", "model field");
        Check(Field(body, "response_format") == "verbose_json", "response_format=verbose_json");
        Check(Field(body, "timestamp_granularities[]") == "segment", "timestamp_granularities[]=segment");
        Check(Field(body, "language") == "zh", "language field");
        Check(body.Contains("name=file; filename=clip.m4a", StringComparison.Ordinal) && body.Contains("Content-Type: audio/mp4", StringComparison.Ordinal),
            "file part named clip.m4a with audio/mp4");
        Check(cues.Count == 2, $"no-speech segment dropped ({cues.Count} cues)");
        Check(cues[0].Text == "你好世界" && cues[1].Text == "Hello there", $"text normalised ('{cues[0].Text}', '{cues[1].Text}')");
        Check(cues[1].Start == 5.0 && cues[1].End == 7.25, "segment times kept");

        var inference = new OpenAiTranscriptionRecognizer(http, new OpenAiTranscriptionOptions { Endpoint = "http://127.0.0.1:8080/inference", Model = "default" });
        await inference.TranscribeAsync(clip, CancellationToken.None);
        Check(server.Last.Uri.ToString() == "http://127.0.0.1:8080/inference" && server.Last.Headers.Authorization is null,
            "whisper.cpp /inference address used as is, no key sent when none is set");

        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"text":"只有文本"}""");
        var noTimes = await Fails(() => recognizer.TranscribeAsync(clip, CancellationToken.None));
        Check(noTimes?.Kind == ServiceErrorKind.NoTimestamps && !noTimes.IsTransient, "text without segments fails as NoTimestamps (not retried)");
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"text":""}""");
        Check((await recognizer.TranscribeAsync(clip, CancellationToken.None)).Count == 0, "empty transcription is silence, not an error");
        var test = await Fails(() => recognizer.TestAsync(CancellationToken.None));
        Check(test?.Kind == ServiceErrorKind.NoTimestamps, "connection test reports a service without verbose_json");
        Check(server.Last.BodyText.Contains("filename=silence.wav", StringComparison.Ordinal), "connection test uploads generated silence only");

        server.Respond = _ => FakeServer.Json(HttpStatusCode.Unauthorized, """{"error":{"message":"Invalid API Key gsk_secret_key","type":"invalid_request_error","code":"invalid_api_key"}}""");
        var unauthorized = await Fails(() => recognizer.TranscribeAsync(clip, CancellationToken.None));
        Check(unauthorized?.Kind == ServiceErrorKind.Unauthorized, "401 maps to Unauthorized");
        Check(unauthorized?.Message.Contains("gsk_secret_key", StringComparison.Ordinal) == false, $"key redacted from the message ({unauthorized?.Message})");
    }

    private static string? Field(string multipart, string name)
    {
        var marker = $"name={name}";
        var quoted = $"name=\"{name}\"";
        var index = multipart.IndexOf(quoted + "\r\n", StringComparison.Ordinal);
        if (index < 0)
        {
            index = multipart.IndexOf(marker + "\r\n", StringComparison.Ordinal);
        }

        if (index < 0)
        {
            return null;
        }

        var valueStart = multipart.IndexOf("\r\n\r\n", index, StringComparison.Ordinal) + 4;
        var valueEnd = multipart.IndexOf("\r\n--", valueStart, StringComparison.Ordinal);
        return multipart[valueStart..valueEnd];
    }

    private static async Task DeepgramAsync()
    {
        Section("Recognition: Deepgram /v1/listen");
        var server = new FakeServer();
        using var http = server.Client();
        var recognizer = new DeepgramRecognizer(http, new DeepgramOptions { ApiKey = "dg_key", Model = "nova-3", Language = "zh" });
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """
            {"metadata":{"duration":30.0},"results":{"channels":[{"alternatives":[{"transcript":"你 好"}]}],
             "utterances":[{"start":1.5,"end":3.0,"transcript":"你 好 ， 世 界","confidence":0.9,"channel":0,"id":"a"},
                           {"start":10.0,"end":12.0,"transcript":"second line","confidence":0.9,"channel":0,"id":"b"}]}}
            """);
        var clip = new AudioClip([9, 8, 7], "clip.m4a", "audio/mp4", 30);
        var cues = await recognizer.TranscribeAsync(clip, CancellationToken.None);
        var request = server.Last;
        Check(request.Uri.GetLeftPart(UriPartial.Path) == "https://api.deepgram.com/v1/listen", $"POST {request.Uri.GetLeftPart(UriPartial.Path)}");
        var query = request.Uri.Query;
        Check(query.Contains("model=nova-3") && query.Contains("utterances=true") && query.Contains("language=zh") && query.Contains("smart_format=true"),
            $"query has model, language, utterances, smart_format ({query})");
        Check(request.Headers.Authorization?.ToString() == "Token dg_key", "Authorization: Token <key>");
        Check(request.ContentType == "audio/mp4" && request.Body.SequenceEqual(clip.Data), "raw audio body with its content type");
        Check(cues.Count == 2 && cues[0].Text == "你好，世界" && cues[0].Start == 1.5 && cues[0].End == 3.0, $"utterances become cues ('{cues[0].Text}')");

        var auto = new DeepgramRecognizer(http, new DeepgramOptions { ApiKey = "dg_key", Model = "nova-3" });
        await auto.TranscribeAsync(clip, CancellationToken.None);
        Check(server.Last.Uri.Query.Contains("detect_language=true") && !server.Last.Uri.Query.Contains("language=zh"), "no language set enables detection");

        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"results":{"channels":[]}}""");
        Check((await Fails(() => recognizer.TranscribeAsync(clip, CancellationToken.None)))?.Kind == ServiceErrorKind.NoTimestamps, "missing utterances fails as NoTimestamps");
        server.Respond = _ => FakeServer.Json(HttpStatusCode.PaymentRequired, """{"err_code":"ASR_PAYMENT_REQUIRED","err_msg":"Project does not have enough credits","request_id":"r"}""");
        var quota = await Fails(() => recognizer.TranscribeAsync(clip, CancellationToken.None));
        Check(quota?.Kind == ServiceErrorKind.QuotaExhausted && quota.Message.Contains("enough credits", StringComparison.Ordinal), $"402 maps to QuotaExhausted with err_msg ({quota?.Message})");
        var missingKey = await Fails(() => Task.FromResult(new DeepgramRecognizer(http, new DeepgramOptions { ApiKey = " ", Model = "nova-3" })));
        Check(missingKey?.Kind == ServiceErrorKind.Configuration, "a blank key is a configuration error");
    }

    private static TimedWord W(double start, double end, string text) => new(start, end, text);

    private static void WordGrouping()
    {
        Section("Recognition: word timestamps grouped into lines");
        var chinese = WordLines.Group([
            W(0.0, 0.4, "大家"), W(0.4, 0.8, "好，"), W(0.9, 1.2, "今天"), W(1.2, 1.5, "我们"), W(1.5, 1.6, "来"), W(1.6, 2.0, "聊聊"), W(2.0, 2.5, "字幕。"),
            W(2.6, 3.0, "首先"), W(4.0, 4.3, "然后"), W(4.3, 4.6, "再说"),
        ]);
        Check(chinese.Count == 3 && chinese[0] == (0.0, 2.5, "大家好，今天我们来聊聊字幕。"),
            $"sentence punctuation ends a line, CJK words joined without spaces ('{(chinese.Count > 0 ? chinese[0].Text : "")}')");
        Check(chinese.Count == 3 && chinese[1] == (2.6, 3.0, "首先") && chinese[2] == (4.0, 4.6, "然后再说"), "a 1 s pause ends a line");

        var english = WordLines.Group([
            W(0.0, 0.3, "Looking"), W(0.3, 0.4, "at"), W(0.4, 0.5, "the"), W(0.5, 0.9, "numbers"), W(0.9, 1.1, "from"), W(1.1, 1.3, "last"),
            W(1.3, 1.6, "year,"), W(1.6, 1.7, "the"), W(1.7, 2.0, "growth"), W(2.0, 2.2, "was"), W(2.2, 2.4, "very"), W(2.4, 2.7, "clear"),
            W(2.7, 3.1, "indeed"),
        ]);
        Check(english.Count == 2 && english[0].Text == "Looking at the numbers from last year," && english[1] == (1.6, 3.1, "the growth was very clear indeed"),
            $"an overlong line is cut at its last comma ({string.Join(" | ", english.Select(l => l.Text))})");

        var wide = WordLines.Group(Enumerable.Range(0, 25).Select(i => W(i * 0.2, i * 0.2 + 0.2, "字")));
        Check(wide.Count == 2 && wide[0].Text.Length == 20 && wide[1].Text.Length == 5, $"at most 20 CJK characters per line ({string.Join(",", wide.Select(l => l.Text.Length))})");
        var latin = WordLines.Group(Enumerable.Range(0, 12).Select(i => W(i * 0.3, i * 0.3 + 0.3, "word")));
        Check(latin.All(l => l.Text.Length <= 42) && latin[0].Text.Length == 39, $"at most 42 Latin characters per line ({string.Join(",", latin.Select(l => l.Text.Length))})");

        var slow = WordLines.Group(Enumerable.Range(0, 16).Select(i => W(i * 0.5, i * 0.5 + 0.5, "慢")));
        Check(slow.Count == 2 && slow.All(l => l.End - l.Start <= WordLines.MaxDuration) && slow[0].End == 6.0,
            $"a line lasts at most 6 s ({string.Join(",", slow.Select(l => $"{l.Start}-{l.End}"))})");

        var mixed = WordLines.Group([W(0, 0.5, "안녕하세요"), W(0.5, 1.0, "여러분."), W(1.0, 1.2, "我用"), W(1.2, 1.5, "Gemini"), W(1.5, 1.8, "测试"), W(1.8, 2.0, "OK"), W(2.0, 2.1, "!")]);
        Check(mixed.Count == 2 && mixed[0].Text == "안녕하세요 여러분." && mixed[1].Text == "我用Gemini测试OK!",
            $"Hangul keeps spaces, no space next to CJK or before punctuation ({string.Join(" | ", mixed.Select(l => l.Text))})");
        Check(WordLines.Group([W(0, 1, "  "), W(double.NaN, 1, "x")]).Count == 0, "blank and untimed words are skipped");
    }

    private const string GeminiReply = """
        {"id":"v1_abc","object":"interaction","model":"gemini-3.5-transcribe","status":"completed",
         "steps":[{"type":"model_output","content":[{"type":"text","text":"你好，世界。 Second line",
           "annotations":[
             {"type":"word_info","text":"你好，","start_offset":"0.480s","end_offset":"0.900s","start_index":0,"end_index":3},
             {"type":"word_info","text":"世界。","start_offset":"0.900s","end_offset":"1.600s","start_index":3,"end_index":6},
             {"type":"word_info","text":"Second","start_offset":"3s","end_offset":"3.400s"},
             {"type":"word_info","text":"line","start_offset":"3.400s","end_offset":"3.750s"}]}]}],
         "usage":{"total_tokens":10}}
        """;

    private static async Task GeminiRecognitionAsync()
    {
        Section("Recognition: Gemini Interactions API");
        var server = new FakeServer();
        using var http = server.Client();
        var recognizer = new GeminiRecognizer(http, new GeminiTranscriptionOptions { ApiKey = "AIza-recognition", Model = GeminiTranscriptionOptions.DefaultModel, Language = "zh" });
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, GeminiReply);
        var clip = new AudioClip([1, 2, 3, 250], "clip.m4a", "audio/mp4", 30);
        var cues = await recognizer.TranscribeAsync(clip, CancellationToken.None);
        var request = server.Last;
        Check(request.Method == HttpMethod.Post && request.Uri.ToString() == "https://generativelanguage.googleapis.com/v1beta/interactions", $"POST {request.Uri}");
        Check(request.Header("x-goog-api-key") == "AIza-recognition" && string.IsNullOrEmpty(request.Uri.Query) && request.Headers.Authorization is null,
            "key in x-goog-api-key only, not in the query");
        Check(request.ContentType?.StartsWith("application/json", StringComparison.Ordinal) == true, "JSON body");
        using (var body = JsonDocument.Parse(request.Body))
        {
            var root = body.RootElement;
            Check(root.GetProperty("model").GetString() == "gemini-3.5-transcribe", "model field");
            var input = root.GetProperty("input");
            Check(input.GetArrayLength() == 1 && input[0].GetProperty("type").GetString() == "audio", "one audio input");
            Check(input[0].GetProperty("mime_type").GetString() == "audio/m4a", "audio/mp4 clip sent as audio/m4a");
            Check(input[0].GetProperty("data").GetString() == Convert.ToBase64String(clip.Data), "audio inline as base64");
            var config = root.GetProperty("generation_config").GetProperty("transcription_config");
            Check(config.GetProperty("language_codes").EnumerateArray().Select(e => e.GetString()).SequenceEqual(["cmn-Hans-CN"]), "zh sent as cmn-Hans-CN");
            var mode = config.GetProperty("mode");
            Check(mode.GetProperty("type").GetString() == "verbatim" &&
                  mode.GetProperty("timestamp_granularities").EnumerateArray().Select(e => e.GetString()).SequenceEqual(["word"]),
                "verbatim mode with word timestamps");
            Check(!config.TryGetProperty("custom_vocabulary", out _), "no custom vocabulary (incompatible with timestamps)");
        }

        Check(cues.Count == 2 && cues[0] == new SubtitleCue(0.48, 1.6, "你好，世界。") && cues[1] == new SubtitleCue(3.0, 3.75, "Second line"),
            $"word offsets parsed and grouped ({string.Join(" | ", cues.Select(c => $"{c.Start}-{c.End} {c.Text}"))})");

        var auto = new GeminiRecognizer(http, new GeminiTranscriptionOptions { Endpoint = "https://proxy.example/gemini/v1beta/", ApiKey = "k", Model = "models/gemini-x" });
        await auto.TranscribeAsync(clip, CancellationToken.None);
        using (var body = JsonDocument.Parse(server.Last.Body))
        {
            Check(server.Last.Uri.ToString() == "https://proxy.example/gemini/v1beta/interactions" && body.RootElement.GetProperty("model").GetString() == "gemini-x",
                $"a gateway address ending in /v1beta gets /interactions, models/ prefix dropped ({server.Last.Uri})");
            Check(!body.RootElement.GetProperty("generation_config").GetProperty("transcription_config").TryGetProperty("language_codes", out _),
                "no language set leaves detection to the model");
        }

        var exact = new GeminiRecognizer(http, new GeminiTranscriptionOptions { Endpoint = "https://relay.example/x/interactions", ApiKey = "k", Model = "m" });
        Check(exact.RequestUri.ToString() == "https://relay.example/x/interactions", "an address ending in /interactions is used as is");
        Check(recognizer.CacheKey != auto.CacheKey && !recognizer.CacheKey.Contains("AIza", StringComparison.Ordinal), "cache key differs by setup and has no key");

        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":"只有文本"}]}]}""");
        var noTimes = await Fails(() => recognizer.TranscribeAsync(clip, CancellationToken.None));
        Check(noTimes?.Kind == ServiceErrorKind.NoTimestamps && !noTimes.IsTransient, "text without word_info fails as NoTimestamps (not retried)");
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"status":"completed","steps":[{"type":"model_output","content":[]}]}""");
        Check((await recognizer.TranscribeAsync(clip, CancellationToken.None)).Count == 0, "an empty transcript is silence, not an error");
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"status":"failed","errors":[{"code":"x","message":"backend error"}]}""");
        var failed = await Fails(() => recognizer.TranscribeAsync(clip, CancellationToken.None));
        Check(failed is { Kind: ServiceErrorKind.Server, IsTransient: true } && failed.Message.Contains("backend error", StringComparison.Ordinal), "a failed interaction is a transient server failure");
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, "{}");
        Check((await Fails(() => recognizer.TranscribeAsync(clip, CancellationToken.None)))?.Kind == ServiceErrorKind.InvalidResponse, "a body that is no interaction is invalid");

        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":""}]}]}""");
        await recognizer.TestAsync(CancellationToken.None);
        using (var body = JsonDocument.Parse(server.Last.Body))
        {
            var input = body.RootElement.GetProperty("input")[0];
            var silence = SilentClip.Create();
            Check(input.GetProperty("mime_type").GetString() == "audio/wav" && input.GetProperty("data").GetString() == Convert.ToBase64String(silence.Data),
                "connection test uploads one second of generated silence");
        }

        async Task<SubtitleServiceException?> Status(int status, string json)
        {
            server.Respond = _ => FakeServer.Json((HttpStatusCode)status, json);
            return await Fails(() => recognizer.TranscribeAsync(clip, CancellationToken.None));
        }

        Check(await Status(429, """{"error":{"code":"quota_exceeded","message":"You have exceeded your daily quota."}}""") is { Kind: ServiceErrorKind.QuotaExhausted, IsTransient: false },
            "429 quota_exceeded → QuotaExhausted, stops");
        Check(await Status(402, """{"error":{"code":"payment_required","message":"Prepay credits depleted"}}""") is { Kind: ServiceErrorKind.QuotaExhausted, IsTransient: false },
            "402 payment_required → QuotaExhausted, stops");
        var invalidKey = await Status(400, """{"error":{"code":400,"message":"API key not valid. Please pass a valid API key. AIza-recognition","status":"INVALID_ARGUMENT","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"API_KEY_INVALID","domain":"googleapis.com"}]}}""");
        Check(invalidKey is { Kind: ServiceErrorKind.Unauthorized, IsTransient: false } && !invalidKey.Message.Contains("AIza-recognition", StringComparison.Ordinal),
            $"400 API_KEY_INVALID → Unauthorized, key redacted ({invalidKey?.Message})");
        var wrapped = await Status(400, """[{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"API_KEY_INVALID","domain":"googleapis.com"}]}}]""");
        Check(wrapped is { Kind: ServiceErrorKind.Unauthorized, IsTransient: false } && wrapped.Message.Contains("API key not valid", StringComparison.Ordinal),
            $"400 API_KEY_INVALID in an array → Unauthorized with the message ({wrapped?.Message})");
        Check(await Status(403, """{"error":{"code":"permission_denied","message":"Your project has been denied access"}}""") is { Kind: ServiceErrorKind.Unauthorized }, "403 permission_denied → Unauthorized");
        Check(await Status(400, """{"error":{"code":"invalid_request","message":"custom_vocabulary is incompatible with timestamps."}}""") is { Kind: ServiceErrorKind.BadRequest, IsTransient: false },
            "400 invalid_request → BadRequest, not retried");
        Check(await Status(404, """{"error":{"code":"model_not_found","message":"model not found"}}""") is { Kind: ServiceErrorKind.NotFound }, "404 model_not_found → NotFound");
        var limited = await Status(429, """{"error":{"code":"rate_limit_exceeded","message":"Slow down","details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"12.5s"}]}}""");
        Check(limited is { Kind: ServiceErrorKind.RateLimited, IsTransient: true } && limited.RetryAfter == TimeSpan.FromSeconds(12.5),
            $"429 rate_limit_exceeded → RateLimited with RetryInfo 12.5 s ({limited?.RetryAfter?.TotalSeconds})");
        Check(await Status(503, """{"error":{"code":"service_unavailable","message":"Overloaded"}}""") is { Kind: ServiceErrorKind.Server, IsTransient: true }, "503 → Server (transient)");
        Check(await Status(504, """{"error":{"code":"deadline_exceeded","message":"Deadline"}}""") is { Kind: ServiceErrorKind.Server, IsTransient: true }, "504 → Server (transient)");

        var waits = new List<TimeSpan>();
        var policy = new RetryPolicy
        {
            Delay = (d, _) =>
            {
                waits.Add(d);
                return Task.CompletedTask;
            },
            Random = () => 0.5,
        };
        var calls = 0;
        server.Respond = _ => ++calls switch
        {
            1 => FakeServer.Json((HttpStatusCode)429, """{"error":{"code":"rate_limit_exceeded","message":"Slow down","details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"7s"}]}}"""),
            2 => FakeServer.Json(HttpStatusCode.ServiceUnavailable, """{"error":{"code":"service_unavailable","message":"Overloaded"}}"""),
            _ => FakeServer.Json(HttpStatusCode.OK, GeminiReply),
        };
        var retried = await policy.ExecuteAsync(ct => recognizer.TranscribeAsync(clip, ct), CancellationToken.None);
        Check(calls == 3 && retried.Count == 2, $"rate limit and 503 retried, then success ({calls} requests)");
        Check(waits.Select(w => w.TotalSeconds).SequenceEqual([7d, 2d]), $"waits RetryInfo 7 s, then 2 s backoff ({string.Join(", ", waits.Select(w => w.TotalSeconds))})");

        calls = 0;
        server.Respond = _ =>
        {
            calls++;
            return FakeServer.Json((HttpStatusCode)429, """{"error":{"code":"quota_exceeded","message":"daily quota"}}""");
        };
        var stopped = await Fails(() => policy.ExecuteAsync(ct => recognizer.TranscribeAsync(clip, ct), CancellationToken.None));
        Check(stopped?.Kind == ServiceErrorKind.QuotaExhausted && calls == 1, $"exhausted quota is not retried ({calls} request)");

        var missingKey = await Fails(() => Task.FromResult(new GeminiRecognizer(http, new GeminiTranscriptionOptions { ApiKey = "", Model = "m" })));
        Check(missingKey?.Kind == ServiceErrorKind.Configuration, "a blank key is a configuration error");
        Check(GeminiRecognizer.Offset(JsonDocument.Parse("""{"a":"1.25s","b":2,"c":"bad"}""").RootElement, "a") == 1.25 &&
              GeminiRecognizer.Offset(JsonDocument.Parse("""{"b":2}""").RootElement, "b") == 2 &&
              GeminiRecognizer.Offset(JsonDocument.Parse("""{"c":"bad"}""").RootElement, "c") is null,
            "offsets read as durations or seconds");
    }

    #endregion

    #region Errors, retry, rate limit

    private static void ErrorMapping()
    {
        Section("Error mapping");
        static SubtitleServiceException Map(int status, string body, Action<HttpResponseMessage>? configure = null)
        {
            using var response = new HttpResponseMessage((HttpStatusCode)status);
            configure?.Invoke(response);
            return ServiceHttp.Classify((HttpStatusCode)status, response.Headers, Encoding.UTF8.GetBytes(body), "sk-123");
        }

        var limited = Map(429, """{"error":{"message":"Rate limit reached","type":"requests","code":"rate_limit_exceeded"}}""",
            r => r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7)));
        Check(limited is { Kind: ServiceErrorKind.RateLimited, IsTransient: true } && limited.RetryAfter == TimeSpan.FromSeconds(7), "429 + Retry-After: 7 → RateLimited, 7 s");
        Check(Map(429, """{"error":{"message":"You exceeded your current quota","type":"insufficient_quota","code":"insufficient_quota"}}""").Kind == ServiceErrorKind.QuotaExhausted,
            "429 insufficient_quota → QuotaExhausted");
        var gemini = Map(429, """{"error":{"code":429,"message":"Quota exceeded","status":"RESOURCE_EXHAUSTED","details":[{"@type":"type.googleapis.com/google.rpc.RetryInfo","retryDelay":"41s"}]}}""");
        Check(gemini.Kind == ServiceErrorKind.RateLimited && gemini.RetryAfter == TimeSpan.FromSeconds(41), "Gemini RetryInfo.retryDelay 41s → 41 s");
        Check(Map(456, """{"message":"Quota exceeded"}""").Kind == ServiceErrorKind.QuotaExhausted, "DeepL 456 → QuotaExhausted");
        Check(Map(403, """{"message":"Wrong endpoint"}""").Kind == ServiceErrorKind.Unauthorized, "403 → Unauthorized");
        Check(Map(529, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""") is { Kind: ServiceErrorKind.Server, IsTransient: true },
            "Anthropic 529 overloaded → Server (transient)");
        Check(Map(404, "{}").Kind == ServiceErrorKind.NotFound, "404 → NotFound");
        Check(Map(400, """{"type":"error","error":{"type":"invalid_request_error","message":"max_tokens: field required"}}""").Message.Contains("max_tokens", StringComparison.Ordinal),
            "Anthropic error.message is surfaced");
        Check(Map(415, """{"status":415,"title":"Unsupported Media Type","detail":"bad audio"}""").Message.Contains("bad audio", StringComparison.Ordinal),
            "problem+json detail is surfaced");
        Check(!Map(401, """{"error":{"message":"Incorrect API key provided: sk-123"}}""").Message.Contains("sk-123", StringComparison.Ordinal), "echoed key is redacted");
    }

    private static async Task RetryAndRateLimitAsync()
    {
        Section("Retry with backoff, rate limit");
        var waits = new List<TimeSpan>();
        var policy = new RetryPolicy
        {
            Delay = (d, _) =>
            {
                waits.Add(d);
                return Task.CompletedTask;
            },
            Random = () => 0.5,
        };
        var attempts = 0;
        var result = await policy.ExecuteAsync(_ =>
        {
            attempts++;
            return attempts switch
            {
                1 => throw new SubtitleServiceException(ServiceErrorKind.Server, "HTTP 503", 503),
                2 => throw new SubtitleServiceException(ServiceErrorKind.RateLimited, "HTTP 429", 429, TimeSpan.FromSeconds(9)),
                _ => Task.FromResult("done"),
            };
        }, CancellationToken.None);
        Check(result == "done" && attempts == 3, $"two transient failures, then success ({attempts} attempts)");
        Check(waits.Count == 2 && waits[0] == TimeSpan.FromSeconds(1) && waits[1] == TimeSpan.FromSeconds(9),
            $"backoff 1 s, then Retry-After 9 s over the 2 s backoff ({string.Join(", ", waits.Select(w => w.TotalSeconds))})");

        attempts = 0;
        var permanent = await Fails(() => policy.ExecuteAsync<string>(_ =>
        {
            attempts++;
            throw new SubtitleServiceException(ServiceErrorKind.Unauthorized, "HTTP 401", 401);
        }, CancellationToken.None));
        Check(permanent?.Kind == ServiceErrorKind.Unauthorized && attempts == 1, "a permanent failure is not retried");

        attempts = 0;
        waits.Clear();
        var exhausted = await Fails(() => policy.ExecuteAsync<string>(_ =>
        {
            attempts++;
            throw new SubtitleServiceException(ServiceErrorKind.Network, "down");
        }, CancellationToken.None));
        Check(exhausted?.Kind == ServiceErrorKind.Network && attempts == 4, $"gives up after 4 attempts ({attempts})");
        Check(waits.Select(w => w.TotalSeconds).SequenceEqual([1d, 2d, 4d]), $"exponential delays 1, 2, 4 s ({string.Join(", ", waits.Select(w => w.TotalSeconds))})");
        Check(policy.DelayFor(10, new SubtitleServiceException(ServiceErrorKind.Network, "x")) == TimeSpan.FromSeconds(30), "delay capped at 30 s");

        var clock = TimeSpan.Zero;
        var limiterWaits = new List<TimeSpan>();
        var limiter = new RequestRateLimiter(20, () => clock, (d, _) =>
        {
            limiterWaits.Add(d);
            clock += d;
            return Task.CompletedTask;
        });
        await limiter.WaitAsync(CancellationToken.None);
        clock += TimeSpan.FromSeconds(1);
        await limiter.WaitAsync(CancellationToken.None);
        clock += TimeSpan.FromSeconds(10);
        await limiter.WaitAsync(CancellationToken.None);
        Check(limiterWaits.Count == 1 && limiterWaits[0] == TimeSpan.FromSeconds(2),
            $"20 per minute: second request waits 2 s, a later one does not ({string.Join(", ", limiterWaits.Select(w => w.TotalSeconds))})");
    }

    #endregion

    #region Translation

    private static async Task DeepLAsync()
    {
        Section("Translation: DeepL /v2/translate");
        var server = new FakeServer();
        using var http = server.Client();
        var free = new DeepLTranslator(http, new DeepLOptions { ApiKey = "abc-123:fx" });
        var pro = new DeepLTranslator(http, new DeepLOptions { ApiKey = "abc-123" });
        Check(free.BaseAddress.Host == "api-free.deepl.com" && pro.BaseAddress.Host == "api.deepl.com", "':fx' keys use api-free.deepl.com, others api.deepl.com");

        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"translations":[{"detected_source_language":"EN","text":"你好"},{"detected_source_language":"EN","text":"再见"}]}""");
        var target = TranslationLanguage.Find("zh-Hans");
        var result = await free.TranslateAsync(["Hello", "Bye"], ["Earlier line"], target, CancellationToken.None);
        var request = server.Last;
        Check(request.Method == HttpMethod.Post && request.Uri.ToString() == "https://api-free.deepl.com/v2/translate", $"POST {request.Uri}");
        Check(request.Header("Authorization") == "DeepL-Auth-Key abc-123:fx", $"Authorization: DeepL-Auth-Key <key> ({request.Header("Authorization")})");
        Check(request.ContentType?.StartsWith("application/json", StringComparison.Ordinal) == true && !request.Uri.Query.Contains("auth_key"),
            "JSON body, no auth_key parameter");
        using (var body = JsonDocument.Parse(request.Body))
        {
            var root = body.RootElement;
            Check(root.GetProperty("text").EnumerateArray().Select(e => e.GetString()).SequenceEqual(["Hello", "Bye"]), "text array in order");
            Check(root.GetProperty("target_lang").GetString() == "ZH-HANS", "target_lang ZH-HANS");
            Check(root.GetProperty("context").GetString() == "Earlier line", "previous lines sent as context");
        }

        Check(result.SequenceEqual(["你好", "再见"]), "translations in order");
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"character_count":180118,"character_limit":500000}""");
        await free.TestAsync(CancellationToken.None);
        Check(server.Last.Method == HttpMethod.Get && server.Last.Uri.AbsolutePath == "/v2/usage", "connection test calls GET /v2/usage");
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"translations":[{"text":"你好"}]}""");
        Check((await Fails(() => free.TranslateAsync(["a", "b"], [], target, CancellationToken.None)))?.Kind == ServiceErrorKind.InvalidResponse,
            "a count mismatch is an invalid response");
    }

    private const string ModelReply = """{"translations":[{"id":2,"text":"再见"},{"id":1,"text":"你好"}]}""";

    private static async Task OpenAiChatAsync()
    {
        Section("Translation: OpenAI Chat Completions");
        var server = new FakeServer();
        using var http = server.Client();
        var translator = new OpenAiChatTranslator(http, new LanguageModelOptions { Endpoint = "https://gateway.example/v1", ApiKey = "sk-chat", Model = "gpt-test" });
        var reply = $$"""{"choices":[{"index":0,"message":{"role":"assistant","content":"{{JsonEncodedText.Encode(ModelReply)}}","refusal":null},"finish_reason":"stop"}]}""";
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, reply);
        var result = await translator.TranslateAsync(["Hello", "Bye"], ["Before"], TranslationLanguage.Find("zh-Hans"), CancellationToken.None);
        var request = server.Last;
        Check(request.Uri.ToString() == "https://gateway.example/v1/chat/completions", $"POST {request.Uri}");
        Check(request.Headers.Authorization?.ToString() == "Bearer sk-chat", "Authorization: Bearer <key>");
        using (var body = JsonDocument.Parse(request.Body))
        {
            var root = body.RootElement;
            var messages = root.GetProperty("messages").EnumerateArray().ToArray();
            Check(root.GetProperty("model").GetString() == "gpt-test", "model field");
            Check(messages.Length == 2 && messages[0].GetProperty("role").GetString() == "system" && messages[1].GetProperty("role").GetString() == "user",
                "system + user messages");
            Check(root.GetProperty("response_format").GetProperty("type").GetString() == "json_object", "response_format json_object");
            Check(!root.TryGetProperty("temperature", out _) && !root.TryGetProperty("max_tokens", out _), "no temperature or max_tokens");
            using var user = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
            Check(user.RootElement.GetProperty("context")[0].GetString() == "Before" && user.RootElement.GetProperty("lines").GetArrayLength() == 2,
                "user message carries context and numbered lines");
        }

        Check(result.SequenceEqual(["你好", "再见"]), "reply mapped back by id");
        var official = new OpenAiChatTranslator(http, new LanguageModelOptions { ApiKey = "k", Model = "m" });
        Check(official.RequestUri.ToString() == "https://api.openai.com/v1/chat/completions", "default address is api.openai.com/v1");
        Check(TranslationPrompt.ParseReply("```json\n{\"translations\":[{\"id\":1,\"text\":\"甲\"}]}\n```", 1)[0] == "甲", "a fenced reply is accepted");
        var missing = await Fails(() => Task.FromResult(TranslationPrompt.ParseReply("""{"translations":[{"id":1,"text":"甲"}]}""", 2)));
        Check(missing?.Kind == ServiceErrorKind.InvalidResponse, "a missing line is an invalid response");
        server.Respond = _ => FakeServer.Json((HttpStatusCode)429, """{"error":{"message":"quota","type":"insufficient_quota","code":"insufficient_quota"}}""");
        Check((await Fails(() => translator.TranslateAsync(["x"], [], TranslationLanguage.Find("en"), CancellationToken.None)))?.Kind == ServiceErrorKind.QuotaExhausted,
            "insufficient_quota is not retried");
    }

    private static async Task AnthropicAsync()
    {
        Section("Translation: Anthropic Messages");
        var server = new FakeServer();
        using var http = server.Client();
        var translator = new AnthropicTranslator(http, new LanguageModelOptions { ApiKey = "sk-ant", Model = "claude-haiku-5-5" });
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """
            {"id":"msg_1","type":"message","role":"assistant","model":"claude-haiku-5-5",
             "content":[{"type":"thinking","thinking":"reasoning","signature":"s"},{"type":"text","text":"```json\n"},{"type":"text","text":"{\"translations\":[{\"id\":1,\"text\":\"你好\"}]}\n```"}],
             "stop_reason":"end_turn","usage":{"input_tokens":1,"output_tokens":1}}
            """);
        var result = await translator.TranslateAsync(["Hello"], [], TranslationLanguage.Find("zh-Hans"), CancellationToken.None);
        var request = server.Last;
        Check(request.Uri.ToString() == "https://api.anthropic.com/v1/messages", $"POST {request.Uri}");
        Check(request.Header("x-api-key") == "sk-ant" && request.Header("anthropic-version") == AnthropicTranslator.ApiVersion,
            $"x-api-key and anthropic-version {AnthropicTranslator.ApiVersion}");
        Check(request.Headers.Authorization is null, "no Authorization header alongside x-api-key");
        using (var body = JsonDocument.Parse(request.Body))
        {
            var root = body.RootElement;
            Check(root.GetProperty("max_tokens").GetInt32() > 0 && root.GetProperty("system").ValueKind == JsonValueKind.String,
                "max_tokens and top-level system");
            var messages = root.GetProperty("messages").EnumerateArray().ToArray();
            Check(messages.Length == 1 && messages[0].GetProperty("role").GetString() == "user", "one user message");
            Check(!root.TryGetProperty("temperature", out _), "no temperature");
        }

        Check(result.SequenceEqual(["你好"]), "thinking block skipped, text blocks joined");
        var gateway = new AnthropicTranslator(http, new LanguageModelOptions { Endpoint = "https://relay.example/anthropic/v1", ApiKey = "k", Model = "m" });
        Check(gateway.RequestUri.ToString() == "https://relay.example/anthropic/v1/messages", $"a gateway address ending in /v1 gets /messages ({gateway.RequestUri})");
        server.Respond = _ => FakeServer.Json((HttpStatusCode)529, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"},"request_id":"req_1"}""");
        var overloaded = await Fails(() => translator.TranslateAsync(["x"], [], TranslationLanguage.Find("en"), CancellationToken.None));
        Check(overloaded is { Kind: ServiceErrorKind.Server, StatusCode: 529 } && overloaded.Message.Contains("Overloaded", StringComparison.Ordinal), "529 overloaded is transient");
    }

    private static async Task GeminiAsync()
    {
        Section("Translation: Gemini generateContent");
        var server = new FakeServer();
        using var http = server.Client();
        var translator = new GeminiTranslator(http, new LanguageModelOptions { ApiKey = "AIza-key", Model = "models/gemini-3.5-flash-lite" });
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """
            {"candidates":[{"content":{"role":"model","parts":[{"text":"thinking summary","thought":true},{"text":"{\"translations\":[{\"id\":1,\"text\":\"你好\"}]}"}]},"finishReason":"STOP"}]}
            """);
        var result = await translator.TranslateAsync(["Hello"], [], TranslationLanguage.Find("zh-Hans"), CancellationToken.None);
        var request = server.Last;
        Check(request.Uri.ToString() == "https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent", $"POST {request.Uri}");
        Check(request.Header("x-goog-api-key") == "AIza-key" && string.IsNullOrEmpty(request.Uri.Query), "key in x-goog-api-key, not in the query");
        using (var body = JsonDocument.Parse(request.Body))
        {
            var root = body.RootElement;
            Check(root.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString()!.Contains("Simplified Chinese", StringComparison.Ordinal),
                "systemInstruction names the target language");
            Check(root.GetProperty("contents")[0].GetProperty("role").GetString() == "user", "one user turn");
            Check(root.GetProperty("generationConfig").GetProperty("responseMimeType").GetString() == "application/json", "responseMimeType application/json");
        }

        Check(result.SequenceEqual(["你好"]), "thought parts skipped");
        server.Respond = _ => FakeServer.Json(HttpStatusCode.OK, """{"promptFeedback":{"blockReason":"SAFETY"}}""");
        var blocked = await Fails(() => translator.TranslateAsync(["x"], [], TranslationLanguage.Find("en"), CancellationToken.None));
        Check(blocked?.Kind == ServiceErrorKind.BadRequest && blocked.Message.Contains("SAFETY", StringComparison.Ordinal), "a blocked prompt is reported, not retried");
        var custom = new GeminiTranslator(http, new LanguageModelOptions { Endpoint = "https://proxy.example/v1beta", ApiKey = "k", Model = "gemini-x" });
        Check(custom.RequestUri.ToString() == "https://proxy.example/v1beta/models/gemini-x:generateContent", "a gateway address ending in /v1beta keeps it");
    }

    #endregion

    #region Cache

    private static void Cache(string work)
    {
        Section("Cache");
        var cache = new SubtitleCache(Path.Combine(work, "cache"), 1024 * 1024);
        IReadOnlyList<SubtitleCue> cues = [new(1, 2, "第一句"), new(3, 4.5, "second \"quoted\"")];
        cache.WriteCues("BV1-100", "setup-a", 0, cues);
        var read = cache.ReadCues("BV1-100", "setup-a", 0);
        Check(read is not null && read.SequenceEqual(cues), "cues round-trip");
        Check(cache.ReadCues("BV1-100", "setup-b", 0) is null, "another recognition setup misses");
        Check(cache.ReadCues("BV1-200", "setup-a", 0) is null, "another media item misses");
        cache.WriteTranslations("BV1-100", "setup-a", 0, "deepl|zh-Hans", ["一", "二"]);
        Check(cache.ReadTranslations("BV1-100", "setup-a", 0, "deepl|zh-Hans")?.SequenceEqual(["一", "二"]) == true, "translations round-trip");
        Check(cache.ReadTranslations("BV1-100", "setup-a", 0, "deepl|ja") is null, "another target language misses");
        var files = Directory.EnumerateFiles(Path.Combine(work, "cache"), "*", SearchOption.AllDirectories).ToList();
        Check(files.All(f => !File.ReadAllText(f).Contains("setup-a", StringComparison.Ordinal)), "keys are hashed, not written in clear");
        Check(cache.GetSize() > 0, $"size reported ({cache.GetSize()} bytes)");

        var small = new SubtitleCache(Path.Combine(work, "small"), 600);
        var text = new string('字', 40);
        for (var block = 0; block < 6; block++)
        {
            small.WriteCues("m", "s", block, [new SubtitleCue(block, block + 1, text)]);
            Thread.Sleep(20);
        }

        Check(small.GetSize() <= 600, $"size kept under the limit ({small.GetSize()} bytes)");
        Check(small.ReadCues("m", "s", 5) is not null && small.ReadCues("m", "s", 0) is null, "least recently used blocks are evicted first");
        small.Clear();
        Check(small.GetSize() == 0 && small.ReadCues("m", "s", 5) is null, "clear empties the cache");
    }

    #endregion

    #region Session

    private sealed class FakeAudio : IAudioClipSource
    {
        public List<(double Start, double End)> Requests { get; } = [];

        public double Length { get; set; } = 600;

        public Task<TimedClip?> GetClipAsync(double start, double end, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add((start, end));
            }

            if (start >= Length)
            {
                return Task.FromResult<TimedClip?>(null);
            }

            // Subsegments of 2 s: the clip widens to even boundaries.
            var from = Math.Floor(start / 2) * 2;
            var to = Math.Min(Length, Math.Ceiling(end / 2) * 2);
            return Task.FromResult<TimedClip?>(new TimedClip(new AudioClip([1], "clip.m4a", "audio/mp4", to - from), from));
        }
    }

    /// <summary>Speaks one line every 10 s of media, 2 s long, named after its start; one spans each block boundary.</summary>
    private sealed class FakeRecognizer : ISpeechRecognizer
    {
        public int Calls;
        public Func<int, SubtitleServiceException?> FailOnCall { get; set; } = _ => null;
        public TaskCompletionSource? Gate { get; set; }

        public string CacheKey => "fake-recognizer|v1";

        public int RequestsPerMinute => 6000;

        public double ClipStart { get; set; }

        public async Task<IReadOnlyList<SubtitleCue>> TranscribeAsync(AudioClip clip, CancellationToken cancellationToken)
        {
            var call = Interlocked.Increment(ref Calls);
            if (Gate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            if (FailOnCall(call) is { } failure)
            {
                throw failure;
            }

            return [];
        }

        public Task TestAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>Wraps the fake recognizer so that cue times depend on where the clip starts.</summary>
    private sealed class TimelineRecognizer(FakeRecognizer inner, FakeAudio audio) : ISpeechRecognizer
    {
        public string CacheKey => inner.CacheKey;

        public int RequestsPerMinute => inner.RequestsPerMinute;

        public async Task<IReadOnlyList<SubtitleCue>> TranscribeAsync(AudioClip clip, CancellationToken cancellationToken)
        {
            await inner.TranscribeAsync(clip, cancellationToken);
            (double Start, double End) request;
            lock (audio.Requests)
            {
                request = audio.Requests[^1];
            }

            var clipStart = Math.Floor(request.Start / 2) * 2;
            var clipEnd = clipStart + clip.Duration;
            var cues = new List<SubtitleCue>();
            // Lines start at 9, 19, 29, ... s and last 2 s, so the one at 59-61 s straddles the 60 s block boundary.
            for (var t = 9.0; t < clipEnd; t += 10)
            {
                if (t + 2 > clipStart && t < clipEnd)
                {
                    cues.Add(new SubtitleCue(t - clipStart, t + 2 - clipStart, $"line {t:0}"));
                }
            }

            return cues;
        }

        public Task TestAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeTranslator : ITranslator
    {
        public List<(IReadOnlyList<string> Lines, IReadOnlyList<string> Context)> Calls { get; } = [];
        public SubtitleServiceException? Failure { get; set; }

        public string CacheKey => "fake-translator";

        public int RequestsPerMinute => 6000;

        public int MaxBatchSize => 4;

        public Task<IReadOnlyList<string>> TranslateAsync(IReadOnlyList<string> lines, IReadOnlyList<string> context, TranslationLanguage target, CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                Calls.Add((lines, context));
            }

            if (Failure is { } failure)
            {
                throw failure;
            }

            return Task.FromResult<IReadOnlyList<string>>([.. lines.Select(l => "译:" + l)]);
        }

        public Task TestAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static async Task<bool> WaitUntil(Func<bool> condition, int milliseconds = 5000)
    {
        var deadline = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(10);
        }

        return condition();
    }

    private static RetryPolicy NoWait => new() { Delay = (_, _) => Task.CompletedTask };

    private static async Task SessionAsync(string work)
    {
        Section("Session: blocks, prefetch, merge, seek, cache, translation, failures");
        var cache = new SubtitleCache(Path.Combine(work, "session-cache"), 10 * 1024 * 1024);
        var audio = new FakeAudio();
        var recognizer = new FakeRecognizer();
        var translator = new FakeTranslator();
        var problems = new List<SubtitleProblem>();
        var options = new RecognitionSessionOptions
        {
            MediaKey = "BV1-1",
            Audio = audio,
            Recognizer = new TimelineRecognizer(recognizer, audio),
            Translator = translator,
            TargetLanguage = TranslationLanguage.Find("zh-Hans"),
            Cache = cache,
            MediaDuration = 600,
            Retry = NoWait,
        };
        using (var session = new RecognitionSession(options))
        {
            session.ProblemOccurred += p => { lock (problems) { problems.Add(p); } };
            session.Start(5);
            Check(await WaitUntil(() => session.Track.HasBlock(2) && session.Track.Lines.Count(l => l.Translation is not null) == 17),
                "blocks 0-2 recognised and translated ahead of playback");
            Check(audio.Requests.Take(3).SequenceEqual([(0d, 62d), (58d, 122d), (118d, 182d)]),
                $"clips cover each block with 2 s overlap ({string.Join(" ", audio.Requests.Take(3))})");
            var lines = session.Track.Lines;
            Check(lines.Count == 17 && lines.Select(l => l.Original).Distinct().Count() == 17,
                $"overlapping clips merged without duplicates ({lines.Count} lines)");
            Check(lines.Any(l => l.Original == "line 59" && l.Start == 59 && l.End == 61), "a line across the 60 s boundary is kept once, with media times");
            Check(session.Track.At(59.5).Select(l => l.Original).SequenceEqual(["line 59"]), "lookup by position finds the line on screen");
            Check(session.Track.At(62).Count == 0, "no line between two lines");
            var firstCall = translator.Calls[0];
            Check(firstCall.Lines.Count == 4 && firstCall.Context.Count == 0, "translation batched by the translator's limit, no context at the start");
            var secondBlockCall = translator.Calls.First(c => c.Lines[0] == "line 59");
            Check(secondBlockCall.Context.SequenceEqual(["line 29", "line 39", "line 49"]), $"next block gets the previous lines as context ({string.Join(",", secondBlockCall.Context)})");
            Check(session.Track.At(19.5)[0].Translation == "译:line 19", "translation attached to its line");
            Check(recognizer.Calls == 3, $"only the needed blocks are requested ({recognizer.Calls})");

            recognizer.Gate = new TaskCompletionSource();
            session.SetPosition(125);
            Check(await WaitUntil(() => recognizer.Calls == 4), "moving into block 2 starts block 3");
            session.SetPosition(400);
            recognizer.Gate.SetResult();
            Check(await WaitUntil(() => session.Track.HasBlock(6) && session.Track.HasBlock(8)), "after a seek, blocks 6-8 are prepared");
            Check(!session.Track.HasBlock(3), "the block abandoned by the seek is not kept");
            Check(problems.Count == 0, "no problem reported");
        }

        var cachedRecognizer = new FakeRecognizer();
        var cachedTranslator = new FakeTranslator();
        using (var again = new RecognitionSession(options with { Recognizer = new TimelineRecognizer(cachedRecognizer, audio), Translator = cachedTranslator }))
        {
            again.Start(0);
            Check(await WaitUntil(() => again.Track.HasBlock(2) && again.Track.Lines.Count(l => l.Translation is not null) == 17), "a new session fills from the cache");
            Check(cachedRecognizer.Calls == 0 && cachedTranslator.Calls.Count == 0, "no service is called for cached blocks");
        }

        var flaky = new FakeRecognizer { FailOnCall = call => call == 1 ? new SubtitleServiceException(ServiceErrorKind.Server, "HTTP 503", 503) : null };
        using (var retried = new RecognitionSession(options with { MediaKey = "BV1-2", Recognizer = new TimelineRecognizer(flaky, audio), Translator = null }))
        {
            retried.Start(0);
            Check(await WaitUntil(() => retried.Track.HasBlock(0)), "a transient failure is retried within the block");
            Check(flaky.Calls >= 2, $"recognizer called again after the failure ({flaky.Calls})");
        }

        var cooled = new FakeRecognizer { FailOnCall = call => call <= 4 ? new SubtitleServiceException(ServiceErrorKind.Network, "down") : null };
        var cooledProblems = new List<SubtitleProblem>();
        var recovered = false;
        using (var later = new RecognitionSession(options with
        {
            MediaKey = "BV1-3", Recognizer = new TimelineRecognizer(cooled, audio), Translator = null, PrefetchBlocks = 0, FailureCooldown = TimeSpan.FromMilliseconds(200),
        }))
        {
            later.ProblemOccurred += p => { lock (cooledProblems) { cooledProblems.Add(p); } };
            later.Recovered += () => recovered = true;
            later.Start(0);
            Check(await WaitUntil(() => cooledProblems.Count == 1), "exhausted retries report a problem");
            Check(cooledProblems.FirstOrDefault() is { Stage: SubtitleStage.Recognition, WillRetry: true }, "the problem says it will be retried");
            Check(await WaitUntil(() => later.Track.HasBlock(0) && recovered), "the block succeeds after the cooldown and recovery is reported");
        }

        var denied = new FakeRecognizer { FailOnCall = _ => new SubtitleServiceException(ServiceErrorKind.Unauthorized, "HTTP 401", 401) };
        var deniedProblems = new List<SubtitleProblem>();
        using (var stopped = new RecognitionSession(options with { MediaKey = "BV1-4", Recognizer = new TimelineRecognizer(denied, audio), Translator = null }))
        {
            stopped.ProblemOccurred += p => { lock (deniedProblems) { deniedProblems.Add(p); } };
            stopped.Start(0);
            Check(await WaitUntil(() => stopped.IsStopped), "an unauthorized key stops recognition");
            Check(denied.Calls == 1 && deniedProblems.Single() is { WillRetry: false, Error.Kind: ServiceErrorKind.Unauthorized }, "reported once, never retried");
        }

        var badTranslator = new FakeTranslator { Failure = new SubtitleServiceException(ServiceErrorKind.QuotaExhausted, "HTTP 456", 456) };
        var translationProblems = new List<SubtitleProblem>();
        using (var untranslated = new RecognitionSession(options with { MediaKey = "BV1-5", Recognizer = new TimelineRecognizer(new FakeRecognizer(), audio), Translator = badTranslator }))
        {
            untranslated.ProblemOccurred += p => { lock (translationProblems) { translationProblems.Add(p); } };
            untranslated.Start(0);
            Check(await WaitUntil(() => untranslated.Track.HasBlock(2)), "recognition goes on when translation runs out of quota");
            Check(translationProblems.Count == 1 && translationProblems[0] is { Stage: SubtitleStage.Translation, WillRetry: false } && badTranslator.Calls.Count == 1,
                "translation stops after one quota failure");
            Check(untranslated.Track.Lines.All(l => l.Translation is null), "lines stay untranslated");
        }
    }

    #endregion

    #region Credentials

    private static void Credentials(string work)
    {
        Section("Credentials (DPAPI)");
        var path = Path.Combine(work, "credentials.bin");
        var store = new CredentialStore(path);
        var changed = new List<string>();
        store.Changed += changed.Add;
        Check(store.Set("recognition.openai", "  sk-very-secret  "), "key saved");
        Check(store.Get("recognition.openai") == "sk-very-secret", "key read back trimmed");
        var raw = File.ReadAllBytes(path);
        Check(!Encoding.UTF8.GetString(raw).Contains("sk-very-secret", StringComparison.Ordinal) &&
              !Encoding.Unicode.GetString(raw).Contains("sk-very-secret", StringComparison.Ordinal), "file does not contain the key in clear");
        Check(new CredentialStore(path).Get("recognition.openai") == "sk-very-secret", "another instance decrypts it");
        store.Set("recognition.openai", "");
        Check(!new CredentialStore(path).Has("recognition.openai"), "a blank value removes the key");
        Check(changed.SequenceEqual(["recognition.openai", "recognition.openai"]) && changed.All(c => !c.Contains("secret", StringComparison.Ordinal)),
            "change notifications carry the name only");
        File.WriteAllBytes(path, [1, 2, 3]);
        Check(new CredentialStore(path).Get("recognition.openai") is null, "an unreadable file reads as empty");
    }

    #endregion
}
