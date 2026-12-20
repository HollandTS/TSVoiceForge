using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace TSVoiceForge.Audio;

public record AudioDevice(string Id, string Name);

public static class Devices
{
    public static List<AudioDevice> Inputs() => List(DataFlow.Capture);
    public static List<AudioDevice> Outputs() => List(DataFlow.Render);

    static List<AudioDevice> List(DataFlow flow)
    {
        var list = new List<AudioDevice>();
        try
        {
            using var en = new MMDeviceEnumerator();
            try
            {
                var def = en.GetDefaultAudioEndpoint(flow, Role.Multimedia);
                list.Add(new AudioDevice("", "Windows default (" + def.FriendlyName + ")"));
            }
            catch { list.Add(new AudioDevice("", "Windows default")); }
            foreach (var d in en.EnumerateAudioEndPoints(flow, DeviceState.Active))
                list.Add(new AudioDevice(d.ID, d.FriendlyName));
        }
        catch { if (list.Count == 0) list.Add(new AudioDevice("", "Windows default")); }
        return list;
    }

    public static MMDevice Get(string id, DataFlow flow)
    {
        var en = new MMDeviceEnumerator();
        if (!string.IsNullOrEmpty(id))
        {
            try { return en.GetDevice(id); } catch { }
        }
        return en.GetDefaultAudioEndpoint(flow, Role.Multimedia);
    }
}

/// <summary>WASAPI microphone capture into a mono float buffer with live level.</summary>
public class Recorder : IDisposable
{
    WasapiCapture? _cap;
    readonly List<float> _buf = new();
    readonly object _lock = new();
    public int SampleRate { get; private set; } = 48000;
    public bool IsRecording { get; private set; }
    public float InputGain { get; set; } = 1f;
    public float Level { get; private set; }  // recent peak 0..1
    public bool Clipped { get; private set; }
    public event Action? Stopped;

    /// <summary>Monitors the level without keeping audio (for the meter before recording).</summary>
    public bool Armed { get; private set; }

    public void Start(string deviceId, bool keep = true)
    {
        StopInternal();
        var dev = Devices.Get(deviceId, DataFlow.Capture);
        _cap = new WasapiCapture(dev, true, 20);
        var fmt = _cap.WaveFormat;
        SampleRate = fmt.SampleRate;
        lock (_lock) _buf.Clear();
        Clipped = false;
        IsRecording = keep;
        Armed = !keep;
        _cap.DataAvailable += (s, e) => OnData(e.Buffer, e.BytesRecorded, fmt);
        _cap.RecordingStopped += (s, e) => { IsRecording = false; Armed = false; Stopped?.Invoke(); };
        _cap.StartRecording();
    }

    void OnData(byte[] data, int count, WaveFormat fmt)
    {
        int ch = fmt.Channels;
        int bps = fmt.BitsPerSample / 8;
        int frames = count / (bps * ch);
        bool isFloat = fmt.Encoding == WaveFormatEncoding.IeeeFloat || (fmt.Encoding == WaveFormatEncoding.Extensible && fmt.BitsPerSample == 32);
        float peak = 0;
        var local = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float s = 0;
            for (int c = 0; c < ch; c++)
            {
                int o = (i * ch + c) * bps;
                float v = isFloat
                    ? BitConverter.ToSingle(data, o)
                    : bps == 2 ? BitConverter.ToInt16(data, o) / 32768f
                    : bps == 3 ? ((data[o] << 8 | data[o + 1] << 16 | data[o + 2] << 24) >> 8) / 8388608f
                    : BitConverter.ToInt32(data, o) / 2147483648f;
                s += v;
            }
            s = s / ch * InputGain;
            local[i] = s;
            peak = Math.Max(peak, Math.Abs(s));
        }
        if (peak >= 0.999f) Clipped = true;
        Level = Math.Max(peak, Level * 0.85f);
        if (IsRecording) lock (_lock) _buf.AddRange(local);
    }

    public double SecondsRecorded { get { lock (_lock) return _buf.Count / (double)SampleRate; } }

    public float[] Snapshot() { lock (_lock) return _buf.ToArray(); }

    /// <summary>Last N seconds of the recording (for silence auto-stop).</summary>
    public float[] Tail(double seconds)
    {
        lock (_lock)
        {
            int n = Math.Min(_buf.Count, (int)(seconds * SampleRate));
            return _buf.GetRange(_buf.Count - n, n).ToArray();
        }
    }

    public float[] Stop()
    {
        var data = Snapshot();
        StopInternal();
        return data;
    }

    void StopInternal()
    {
        IsRecording = false; Armed = false;
        if (_cap != null)
        {
            try { _cap.StopRecording(); } catch { }
            _cap.Dispose();
            _cap = null;
        }
    }

    public void Dispose() => StopInternal();
}

/// <summary>Plays a float clip and exposes the playhead.</summary>
public class Player : IDisposable
{
    WasapiOut? _out;
    ClipProvider? _prov;
    public bool IsPlaying => _out?.PlaybackState == PlaybackState.Playing;
    public event Action? Finished;

    public int PositionSample => _prov?.Position ?? -1;
    public int ClipRate => _prov?.WaveFormat.SampleRate ?? 0;
    public object? Tag { get; private set; }

    public void Play(float[] clip, int rate, string deviceId, int start = 0, int end = -1, object? tag = null)
    {
        Stop();
        if (end < 0 || end > clip.Length) end = clip.Length;
        if (start >= end) return;
        Tag = tag;
        _prov = new ClipProvider(clip, rate, start, end);
        var dev = Devices.Get(deviceId, DataFlow.Render);
        _out = new WasapiOut(dev, AudioClientShareMode.Shared, true, 60);
        var conv = new NAudio.Wave.SampleProviders.WdlResamplingSampleProvider(_prov, dev.AudioClient.MixFormat.SampleRate);
        _out.Init(conv.ToStereo());
        var me = _out;
        _out.PlaybackStopped += (s, e) => { if (ReferenceEquals(me, _out)) Finished?.Invoke(); };
        _out.Play();
    }

    public void Stop()
    {
        var o = _out;
        _out = null;
        if (o != null) { try { o.Stop(); } catch { } o.Dispose(); }
        _prov = null;
        Tag = null;
    }

    public void Dispose() => Stop();

    class ClipProvider : ISampleProvider
    {
        readonly float[] _clip; readonly int _end;
        public int Position;
        public WaveFormat WaveFormat { get; }
        public ClipProvider(float[] clip, int rate, int start, int end)
        { _clip = clip; Position = start; _end = end; WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 1); }
        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _end - Position);
            if (n <= 0) return 0;
            for (int i = 0; i < n; i++) buffer[offset + i] = Math.Clamp(_clip[Position + i], -1f, 1f);
            Position += n;
            return n;
        }
    }
}

public static class WavIO
{
    public static void Save(string path, float[] x, int rate)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var w = new WaveFileWriter(path, WaveFormat.CreateIeeeFloatWaveFormat(rate, 1));
        w.WriteSamples(x, 0, x.Length);
    }

    public static void Save16(string path, short[] x, int rate)
    {
        using var w = new WaveFileWriter(path, new WaveFormat(rate, 16, 1));
        w.WriteSamples(x, 0, x.Length);
    }

    /// <summary>Loads any WAV/MP3/AIFF Windows can decode, mixed to mono.</summary>
    public static float[] Load(string path, out int rate)
    {
        using var r = new AudioFileReader(path);
        rate = r.WaveFormat.SampleRate;
        int ch = r.WaveFormat.Channels;
        var all = new List<float>();
        var buf = new float[rate * ch];
        int n;
        while ((n = r.Read(buf, 0, buf.Length)) > 0)
            for (int i = 0; i + ch <= n; i += ch)
            {
                float s = 0;
                for (int c = 0; c < ch; c++) s += buf[i + c];
                all.Add(s / ch);
            }
        return all.ToArray();
    }
}
