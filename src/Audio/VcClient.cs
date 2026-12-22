using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TSVoiceForge.Audio;

public class VcException : Exception
{
    public string Code { get; }
    public VcException(string code, string message) : base(message) { Code = code; }
}

public record VcModel(string Id, string Name, int SampleRate, bool HasF0, bool HasIndex, int Speakers)
{
    public override string ToString() => Name + (HasIndex ? "" : "  (no index)") + (HasF0 ? "" : "  (no pitch)");
}

public record VcRequest(string ModelId, int PitchShift, double IndexRatio, double Protect, int SpeakerId = 0);

/// <summary>
/// Client for w-okada's VCClient v3 server (REST /api/v1 + WebSocket /ws/audio, default http://127.0.0.1:18888).
/// VCClient has no file-conversion call, so a clip is streamed through /ws/audio with flow control,
/// the reply is collected and lined up with the input again. The user's own route / model / running
/// state is put back afterwards.
/// </summary>
public sealed class VcClient : IDisposable
{
    public string BaseUrl { get; }
    public string? Token { get; }
    readonly HttpClient _http;
    static readonly SemaphoreSlim Gate = new(1, 1);   // VCClient allows one audio client

    public VcClient(string baseUrl, string? token)
    {
        BaseUrl = baseUrl.TrimEnd('/');
        Token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
        if (Token != null) _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
    }

    public void Dispose() => _http.Dispose();

    // ---------------------------------------------------------------- REST

    async Task<JsonNode?> Call(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, BaseUrl + path);
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        try { resp = await _http.SendAsync(req, ct).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new VcException("offline", $"VCClient is not running (nothing answers at {BaseUrl}). Start VCClient, then try again." + (ex.InnerException is System.Net.Sockets.SocketException ? "" : $" ({ex.Message})")); }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                string code = ((int)resp.StatusCode).ToString(), msg = text;
                try
                {
                    var err = JsonNode.Parse(text)?["error"];
                    if (err != null) { code = (string?)err["code"] ?? code; msg = (string?)err["message"] ?? msg; }
                }
                catch { }
                throw new VcException(code, $"VCClient: {msg} ({(int)resp.StatusCode} {code})");
            }
            return text.Length == 0 ? null : JsonNode.Parse(text);
        }
    }

    /// <summary>Stops live conversion and takes VCClient off the microphone / speakers.</summary>
    public async Task QuietAsync(CancellationToken ct = default)
    {
        await Call(HttpMethod.Post, "/api/v1/stop", null, ct).ConfigureAwait(false);
        await Call(HttpMethod.Put, "/api/v1/route", new { input = "ws", output = "ws" }, ct).ConfigureAwait(false);
    }

    public async Task<(string name, string version)> InfoAsync(CancellationToken ct = default)
    {
        var j = await Call(HttpMethod.Get, "/api/v1/info", null, ct).ConfigureAwait(false);
        return ((string?)j?["name"] ?? "VCClient", (string?)j?["version"] ?? "?");
    }

    public async Task<(List<VcModel> models, string? selected)> ModelsAsync(CancellationToken ct = default)
    {
        var j = await Call(HttpMethod.Get, "/api/v1/models", null, ct).ConfigureAwait(false);
        var list = new List<VcModel>();
        if (j?["models"] is JsonArray arr)
            foreach (var m in arr)
            {
                if (m == null) continue;
                list.Add(new VcModel((string?)m["id"] ?? "", (string?)m["name"] ?? "?", (int?)m["sample_rate"] ?? 40000,
                    (bool?)m["has_f0"] ?? true, (bool?)m["has_index"] ?? false, (int?)m["n_speakers"] ?? 1));
            }
        return (list, (string?)j?["selected"]);
    }

    /// <summary>Whether the shared AI models (HuBERT, RMVPE) are downloaded and ready.</summary>
    public async Task<string> SharedModelsStateAsync(CancellationToken ct = default)
    {
        var j = await Call(HttpMethod.Get, "/api/v1/shared-models", null, ct).ConfigureAwait(false);
        return j?["shared_models"]?["status"]?.ToJsonString() ?? "?";
    }

    // ---------------------------------------------------------------- conversion

    /// <summary>Converts a mono clip. Returns audio at the same rate and length as the input.</summary>
    public async Task<float[]> ConvertAsync(float[] clip, int rate, VcRequest r, CancellationToken ct = default)
    {
        await Gate.WaitAsync(ct).ConfigureAwait(false);
        double? oldBacklog = null;
        try
        {
            var settings = (await Call(HttpMethod.Get, "/api/v1/settings", null, ct).ConfigureAwait(false))?["settings"];
            oldBacklog = (double?)settings?["global"]?["max_backlog_sec"];
            string? selected = (string?)settings?["model_id"];

            if (selected != r.ModelId)
                await Call(HttpMethod.Post, $"/api/v1/models/{Uri.EscapeDataString(r.ModelId)}/select?wait_ms=120000", null, ct).ConfigureAwait(false);
            await Call(HttpMethod.Patch, "/api/v1/settings?wait_ms=120000", new
            {
                model = new { pitch_shift = r.PitchShift, index_ratio = Math.Round(r.IndexRatio, 2), protect = Math.Round(Math.Clamp(r.Protect, 0, 0.5), 2), speaker_id = r.SpeakerId },
                global = new { max_backlog_sec = 10.0 }
            }, ct).ConfigureAwait(false);
            await Call(HttpMethod.Put, "/api/v1/route?wait_ms=30000", new { input = "ws", output = "ws" }, ct).ConfigureAwait(false);
            var st = await Call(HttpMethod.Post, "/api/v1/start?wait_ms=120000", null, ct).ConfigureAwait(false);
            var state = (string?)(st?["status"]?["state"] ?? st?["state"]);
            if (state == "error") throw new VcException("engine", "VCClient could not start: " + ((string?)(st?["status"]?["last_error"] ?? st?["last_error"]) ?? "unknown error"));

            // VCClient wants a rate that is a multiple of 100 Hz
            int sendRate = rate % 100 == 0 ? rate : 48000;
            var x = sendRate == rate ? clip : DspUtil.Resample(clip, rate, sendRate);
            var y = await StreamAsync(x, sendRate, ct).ConfigureAwait(false);
            return sendRate == rate ? y : FitLength(DspUtil.Resample(y, sendRate, rate), clip.Length);
        }
        finally
        {
            // leave VCClient idle: stopped, and NOT listening to the microphone (the route stays on our stream)
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await Call(HttpMethod.Post, "/api/v1/stop", null, cts.Token).ConfigureAwait(false);
                if (oldBacklog != null)
                    await Call(HttpMethod.Patch, "/api/v1/settings", new { global = new { max_backlog_sec = oldBacklog.Value } }, cts.Token).ConfigureAwait(false);
            }
            catch { }
            Gate.Release();
        }
    }

    const double PreSec = 0.4, PostSec = 1.2;

    async Task<float[]> StreamAsync(float[] x, int rate, CancellationToken ct)
    {
        // silence around the clip: gives the engine context and flushes its last block out
        int pre = (int)(PreSec * rate), post = (int)(PostSec * rate);
        var input = new float[pre + x.Length + post];
        Array.Copy(x, 0, input, pre, x.Length);

        using var ws = new ClientWebSocket();
        if (Token != null) ws.Options.SetRequestHeader("Authorization", "Bearer " + Token);
        var wsUrl = (BaseUrl.StartsWith("https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws") + BaseUrl[BaseUrl.IndexOf("://", StringComparison.Ordinal)..] + "/ws/audio";
        try { await ws.ConnectAsync(new Uri(wsUrl), ct).ConfigureAwait(false); }
        catch (Exception ex) { throw new VcException("ws", $"Could not open the VCClient audio stream ({ex.Message}). Is the VCClient window's own audio stream in use by a browser tab? Close it and retry."); }

        await SendText(ws, JsonSerializer.Serialize(new { type = "hello", sample_rate = rate, format = "f32", channels = 1, out_sample_rate = rate, out_format = "f32" }), ct).ConfigureAwait(false);
        var ready = JsonNode.Parse(await ReceiveText(ws, ct).ConfigureAwait(false));
        if ((string?)ready?["type"] == "error") throw new VcException((string?)ready?["code"] ?? "ws", "VCClient: " + (string?)ready?["message"]);
        if ((string?)ready?["type"] != "ready") throw new VcException("ws", "VCClient did not answer the audio handshake.");
        double chunkSec = (double?)ready?["chunk_sec"] ?? 0.08;

        var output = new List<float>(input.Length + rate);
        long inputEnd = 0, dropped = 0;
        var lastFrame = DateTime.UtcNow;
        Exception? recvError = null;

        var receiver = Task.Run(async () =>
        {
            var buf = new byte[1 << 16];
            var msg = new MemoryStream();
            try
            {
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    msg.SetLength(0);
                    WebSocketReceiveResult res;
                    do
                    {
                        res = await ws.ReceiveAsync(buf, ct).ConfigureAwait(false);
                        if (res.MessageType == WebSocketMessageType.Close) return;
                        msg.Write(buf, 0, res.Count);
                    } while (!res.EndOfMessage);
                    var data = msg.GetBuffer().AsSpan(0, (int)msg.Length);
                    if (res.MessageType == WebSocketMessageType.Text)
                    {
                        var j = JsonNode.Parse(Encoding.UTF8.GetString(data));
                        if ((string?)j?["type"] == "error") { recvError = new VcException((string?)j?["code"] ?? "ws", "VCClient: " + (string?)j?["message"]); return; }
                        continue;
                    }
                    if (data.Length < 24) continue;
                    int n = (int)BinaryPrimitives.ReadUInt32LittleEndian(data[4..]);
                    long end = (long)BinaryPrimitives.ReadUInt64LittleEndian(data[8..]);
                    long drop = (long)BinaryPrimitives.ReadUInt64LittleEndian(data[16..]);
                    var pcm = data[24..];
                    lock (output)
                    {
                        if (pcm.Length >= n * 4)
                            for (int i = 0; i < n; i++) output.Add(BinaryPrimitives.ReadSingleLittleEndian(pcm[(i * 4)..]));
                        else // server sent int16 after all
                            for (int i = 0; i < Math.Min(n, pcm.Length / 2); i++) output.Add(BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * 2)..]) / 32768f);
                        inputEnd = end; dropped = drop; lastFrame = DateTime.UtcNow;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { recvError ??= ex; }
        }, ct);

        // send in 40 ms pieces; never let more than ~3 s wait unconverted (the server drops old audio on backlog)
        int piece = Math.Max(1, rate / 25), maxAhead = rate * 3;
        var bytes = new byte[piece * 4];
        long sent = 0;
        var waitStart = DateTime.UtcNow;
        while (sent < input.Length)
        {
            ct.ThrowIfCancellationRequested();
            if (recvError != null) throw recvError;
            long ahead; lock (output) ahead = sent - inputEnd;
            if (ahead > maxAhead)
            {
                if ((DateTime.UtcNow - lastFrame).TotalSeconds > 20) throw new VcException("timeout", "VCClient stopped returning audio (is the voice model loaded? check the VCClient window).");
                await Task.Delay(5, ct).ConfigureAwait(false);
                continue;
            }
            int n = (int)Math.Min(piece, input.Length - sent);
            for (int i = 0; i < n; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), input[sent + i]);
            await ws.SendAsync(bytes.AsMemory(0, n * 4), WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
            sent += n;
        }

        // wait until (almost) everything came back
        long goal = input.Length - (long)(chunkSec * rate) - 1;
        lastFrame = DateTime.UtcNow;
        while (true)
        {
            if (recvError != null) throw recvError;
            long got; lock (output) got = inputEnd;
            if (got >= goal) break;
            if ((DateTime.UtcNow - lastFrame).TotalSeconds > 15) break;
            await Task.Delay(10, ct).ConfigureAwait(false);
        }
        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None).ConfigureAwait(false); } catch { }
        try { await receiver.ConfigureAwait(false); } catch { }
        if (dropped > 0) throw new VcException("dropped", $"VCClient skipped {dropped / (double)rate:0.00} s of audio (the PC was too slow). Try the GPU backend in VCClient, or close other programs.");

        float[] y; lock (output) y = output.ToArray();
        if (y.Length < x.Length / 2) throw new VcException("short", "VCClient returned too little audio. Check that a voice model is selected and the shared models finished downloading.");
        return Align(input, y, pre, x.Length, rate);
    }

    /// <summary>The converted stream is delayed by the engine's latency: find the delay from the loudness envelopes and cut the clip back out.</summary>
    internal static float[] Align(float[] input, float[] output, int pre, int len, int rate)
    {
        int win = Math.Max(1, rate / 200); // 5 ms
        var a = Env(input, win); var b = Env(output, win);
        int maxLag = Math.Min(b.Length - 1, (int)(1.5 * rate / win));
        int bestLag = 0; double best = double.MinValue;
        for (int lag = 0; lag <= maxLag; lag++)
        {
            double acc = 0, ea = 0, eb = 0;
            int n = Math.Min(a.Length, b.Length - lag);
            for (int i = 0; i < n; i++) { acc += a[i] * b[i + lag]; ea += a[i] * a[i]; eb += b[i + lag] * b[i + lag]; }
            double c = acc / Math.Sqrt(ea * eb + 1e-12);
            if (c > best) { best = c; bestLag = lag; }
        }
        // refine: 1 ms envelope steps around the coarse lag, then samples if the waveforms really match
        int d = bestLag * win;
        int fine = Math.Max(1, rate / 1000);
        d = Refine(Env(input, fine), Env(output, fine), d / fine, win / fine + 2) * fine;
        d = RefineSamples(input, output, pre, len, d, fine + 2);
        int start = pre + d;
        var o = new float[len];
        for (int i = 0; i < len; i++) { int k = start + i; o[i] = k >= 0 && k < output.Length ? output[k] : 0f; }
        return o;
    }

    static int Refine(double[] a, double[] b, int center, int radius)
    {
        int best = center; double bc = double.MinValue;
        for (int lag = Math.Max(0, center - radius); lag <= center + radius; lag++)
        {
            double acc = 0, ea = 0, eb = 0;
            int n = Math.Min(a.Length, b.Length - lag);
            for (int i = 0; i < n; i++) { acc += a[i] * b[i + lag]; ea += a[i] * a[i]; eb += b[i + lag] * b[i + lag]; }
            double c = acc / Math.Sqrt(ea * eb + 1e-12);
            if (c > bc) { bc = c; best = lag; }
        }
        return best;
    }

    static int RefineSamples(float[] a, float[] b, int pre, int len, int center, int radius)
    {
        int best = center; double bc = 0.6; // only when the shapes really match (AI output usually does not)
        for (int lag = Math.Max(0, center - radius); lag <= center + radius; lag++)
        {
            double acc = 0, ea = 0, eb = 0;
            for (int i = pre; i < pre + len && i + lag < b.Length; i++) { acc += a[i] * b[i + lag]; ea += a[i] * a[i]; eb += b[i + lag] * b[i + lag]; }
            double c = acc / Math.Sqrt(ea * eb + 1e-12);
            if (c > bc) { bc = c; best = lag; }
        }
        return best;
    }

    static double[] Env(float[] x, int win)
    {
        int n = x.Length / win;
        var e = new double[n];
        for (int i = 0; i < n; i++)
        {
            double s = 0;
            for (int j = 0; j < win; j++) { double v = x[i * win + j]; s += v * v; }
            e[i] = Math.Sqrt(s / win);
        }
        double mean = n > 0 ? e.Average() : 0;
        for (int i = 0; i < n; i++) e[i] -= mean;
        return e;
    }

    static float[] FitLength(float[] y, int len) { if (y.Length == len) return y; var o = new float[len]; Array.Copy(y, o, Math.Min(len, y.Length)); return o; }

    static Task SendText(ClientWebSocket ws, string s, CancellationToken ct) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(s), WebSocketMessageType.Text, true, ct);

    static async Task<string> ReceiveText(ClientWebSocket ws, CancellationToken ct)
    {
        var buf = new byte[8192];
        var ms = new MemoryStream();
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
        to.CancelAfter(TimeSpan.FromSeconds(30));
        while (true)
        {
            var res = await ws.ReceiveAsync(buf, to.Token).ConfigureAwait(false);
            if (res.MessageType == WebSocketMessageType.Close) throw new VcException("ws", "VCClient closed the audio stream.");
            ms.Write(buf, 0, res.Count);
            if (res.EndOfMessage)
            {
                if (res.MessageType == WebSocketMessageType.Text) return Encoding.UTF8.GetString(ms.ToArray());
                ms.SetLength(0);
            }
        }
    }
}
