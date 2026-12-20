using System.IO;
using NAudio.Wave;

namespace SideDock.Whiteboard.Standalone;

/// <summary>16k/16-bit/mono WAV in memory. Hard capped at 40 seconds.</summary>
public sealed class VoiceRecorder : IDisposable
{
    public const int SampleRate = 16000;
    public const int MaxSeconds = 40;
    WaveInEvent? _input;
    WaveFileWriter? _writer;
    MemoryStream? _memory;
    int _bytes;
    public bool Recording { get; private set; }
    public int Seconds => _bytes / (SampleRate * 2);
    public event Action? AutoStopped;

    public void Start()
    {
        if (Recording) return;
        _memory = new MemoryStream();
        var format = new WaveFormat(SampleRate, 16, 1);
        _writer = new WaveFileWriter(_memory, format);
        _bytes = 0;
        _input = new WaveInEvent { WaveFormat = format, BufferMilliseconds = 200, NumberOfBuffers = 4 };
        _input.DataAvailable += (_, e) =>
        {
            try
            {
                _writer?.Write(e.Buffer, 0, e.BytesRecorded);
                _bytes += e.BytesRecorded;
                if (_bytes >= SampleRate * 2 * MaxSeconds)
                {
                    Recording = false;
                    AutoStopped?.Invoke();
                }
            }
            catch { }
        };
        _input.StartRecording();
        Recording = true;
    }

    public (byte[] Bytes, int Seconds)? Stop()
    {
        if (!Recording && _writer == null) return null;
        Recording = false;
        try { _input?.StopRecording(); } catch { }
        try { _input?.Dispose(); } catch { }
        _input = null;
        int sec = Math.Max(1, Seconds);
        byte[]? bytes = null;
        try
        {
            _writer?.Flush();
            _writer?.Dispose();
            _writer = null;
            bytes = _memory?.ToArray();
        }
        catch { }
        _memory = null;
        if (bytes == null || bytes.Length < 100) return null;
        return (bytes, sec);
    }

    public void Dispose()
    {
        Recording = false;
        try { _input?.StopRecording(); } catch { }
        try { _input?.Dispose(); } catch { }
        try { _writer?.Dispose(); } catch { }
        try { _memory?.Dispose(); } catch { }
        _input = null; _writer = null; _memory = null;
    }
}
