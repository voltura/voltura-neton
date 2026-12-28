using NAudio.Wave;

namespace Voltura.NetOn;

// Never ends the stream between clips: reopening an idle endpoint can swallow speech starts.
internal sealed class AnnouncementAudio : IWaveProvider
{
    private readonly object gate = new();
    private byte[]? recording;
    private int position;
    private long bytesRead;
    private long? endPosition;
    public long? EndPosition { get { lock (gate) return endPosition; } }
    public WaveFormat WaveFormat { get; } = new(Speech.SampleRate, 16, 1);

    public void Play(byte[] pcm)
    {
        lock (gate) { recording = pcm; position = 0; endPosition = null; }
    }

    public void Clear()
    {
        lock (gate) { recording = null; position = 0; endPosition = null; }
    }

    public int Read(Span<byte> buffer)
    {
        int count = buffer.Length;
        lock (gate)
        {
            ReadOnlySpan<byte> idle = [1, 0, 255, 255];
            int written = 0;
            if (recording is not null)
            {
                // Complete an idle sample before starting a 16-bit recording.
                if (position == 0 && count != 0 && (bytesRead & 1) != 0)
                    buffer[written++] = idle[(int)(bytesRead & 3)];
                int length = Math.Min(count - written, recording.Length - position);
                recording.AsSpan(position, length).CopyTo(buffer[written..]);
                written += length;
                position += length;
                if (position == recording.Length) { endPosition = bytesRead + written; recording = null; position = 0; }
            }
            // +1, -1 at 16 bits keeps silence-gated outputs awake. Continue at the
            // exact byte offset even when a read splits an idle sample in two.
            for (int i = written; i < count; i++) buffer[i] = idle[(int)((bytesRead + i) & 3)];
            bytesRead += count;
        }
        return count;
    }
}
