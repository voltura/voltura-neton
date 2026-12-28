using System.Runtime.InteropServices;
using NAudio.Wave;
using Voltura.NetOn;

// Public fixture types let the app exercise the same dynamic dispatch as SAPI.
public static class AudioRegressionChecks
{
    internal static void Run()
    {
        var source = new AnnouncementAudio();
        var idle = new byte[8];
        for (int i = 0; i < idle.Length; i++) source.Read(idle.AsSpan(i, 1));
        Check(idle.SequenceEqual(new byte[] { 1, 0, 255, 255, 1, 0, 255, 255 }),
            "split reads preserve the inaudible 16-bit idle signal");
        source.Read(idle.AsSpan(0, 1));
        source.Play([1, 2, 3, 4]);
        source.Read(idle.AsSpan(1, 2));
        source.Read(idle.AsSpan(3));
        Check(idle.SequenceEqual(new byte[] { 1, 0, 1, 2, 3, 4, 255, 255 }) && source.EndPosition == 14,
            "a clip starts on the next sample boundary after a partial idle read");
        CheckWaveResources();

        var engine = new Engine();
        var memory = new MemoryOutput();
        object Activate(string name) => name == "SAPI.SpVoice" ? engine : memory;
        var voices = Speech.ListVoices(Activate);
        Check(voices.Select(v => v.Id).SequenceEqual(["selected", "other", "third"]),
            "a broken voice does not hide later voices, duplicate IDs and blank names are skipped");
        Check(voices.Select(v => v.Name).SequenceEqual(["Windows voice", "Windows voice (2)", "Recorded voice - English (2)"]),
            "different voices with matching names can be distinguished from each other and the offline option");
        const string text = "Internet enabled";
        byte[] Render() => Speech.RenderWave(text, "SELECTED", Activate);
        Check(Render().AsSpan(44).SequenceEqual(memory.Data) && memory.Format.Type == 22,
            "the selected Windows voice renders past a corrupt token in the format used by the player");
        engine.NoLanguage = true;
        Check(Render().AsSpan(44).SequenceEqual(memory.Data), "a missing language tag does not suppress a working selected voice");
        engine.NoLanguage = false;
        byte[] recorded = RecordedVoice.ReadPcm(text)!;
        engine.Fail = true;
        Check(Render().AsSpan(44).SequenceEqual(recorded), "failed synthesis falls back to the corresponding offline announcement");
        engine.Fail = false;
        memory.Data = [];
        Check(Render().AsSpan(44).SequenceEqual(recorded), "empty speech does not silently consume an announcement");
        memory.Data = [1];
        Check(Render().AsSpan(44).SequenceEqual(recorded), "truncated PCM cannot misalign the output stream");
        Check(Speech.ListVoices(_ => throw new UnauthorizedAccessException()).Count == 0 &&
            Speech.RenderWave(text, "selected", _ => throw new UnauthorizedAccessException()).AsSpan(44).SequenceEqual(recorded),
            "a restricted SAPI installation leaves the recorded voice available");
        CheckPlayers();
    }

    private static void CheckWaveResources()
    {
        static byte[]? Parse(byte[] data)
        {
            using var stream = new MemoryStream(data);
            return RecordedVoice.ReadWave(stream);
        }
        byte[] pcm = [1, 2, 3, 4];
        byte[] wave = Speech.WrapPcm(pcm);
        byte[] reversed = [.. wave[..12], .. wave[36..], .. wave[12..36]];
        Check(Parse(reversed) is { } clip && clip.SequenceEqual(pcm), "the format and data chunks are resolved independent of physical order");
        byte[] damaged = [.. wave];
        damaged[4] = 4;
        Check(Parse(damaged) is null && Parse(wave[..^1]) is null, "truncated RIFF containers cannot expose audio beyond their declared boundaries");
        // A 12-byte fmt header used to borrow the sample alignment and bit depth
        // from the next chunk ID (02 00 10 00) and pass as a complete format.
        byte[] shortHeader = [.. wave[..36], 0, 0, 0, 0, .. wave[36..]];
        shortHeader[4] += 4;
        shortHeader[16] = 12;
        Check(Parse(shortHeader) is null, "a short format chunk cannot borrow fields from the next chunk");
        damaged = [.. wave];
        damaged[32] = 1;
        Check(Parse(damaged) is null, "inconsistent 16-bit sample alignment is rejected");
        damaged = [.. wave];
        damaged[40] = 3;
        Check(Parse(damaged) is null && Parse(Speech.WrapPcm([])) is null,
            "an empty or incomplete resource is unavailable for playback and can fall back to speech");
    }

    private static void CheckPlayers()
    {
        // All players are local doubles. No hardware, system mute, or speaker volume changes.
        int opens = 0, attempts = 0;
        var failed = new Player { StopOnPlay = true };
        var stalled = new Player();
        var retry = new Player();
        var beforeMute = new Player { FailDisposal = true };
        var afterMute = new Player();
        var paused = new Player();
        var replacement = new Player();
        var superseded = new Player();
        using var synthesizing = new ManualResetEventSlim();
        using var rendering = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var idle = new Speech(createOutput: () => { Interlocked.Increment(ref opens); return failed; });
        using var blocked = new Speech(createOutput: () => stalled.Closed.IsSet ? retry : stalled);
        using var suspended = new Speech(createOutput: () => paused.Closed.IsSet ? replacement : paused);
        using var latest = new Speech(() => { synthesizing.Set(); resume.Wait(5000); return null; }, () => superseded);
        using var mute = new Speech(() => { rendering.Set(); resume.Wait(5000); return null; },
            () => beforeMute.Closed.IsSet ? afterMute : beforeMute);
        using var denied = new Speech(createOutput: () =>
        {
            Interlocked.Increment(ref attempts);
            throw new UnauthorizedAccessException("Audio endpoint unavailable");
        });
        idle.SetMuted(false);
        denied.SetMuted(false);
        suspended.SetMuted(false);
        blocked.Say("Internet enabled");
        latest.Say("Internet enabled");
        mute.Say("Internet enabled");
        Check(stalled.ReadClip("Internet enabled") && rendering.Wait(5000) && synthesizing.Wait(5000),
            "audio workers reached the simulated voice renderer");
        blocked.Say("Internet disabled");
        latest.Say("Internet disabled");
        if (!paused.StateRead.Wait(5000)) throw new InvalidOperationException("The simulated endpoint did not finish warming up.");
        paused.Pause();
        suspended.Say("Internet disabled");
        mute.SetMuted(true);
        mute.SetMuted(false);
        resume.Set();
        Check(superseded.ReadClip("Internet disabled"), "obsolete network state is discarded when synthesis finishes after another toggle");
        Check(afterMute.Started.Wait(3000), "rapid mute and unmute discard buffered audio even if device cleanup throws");
        Check(replacement.ReadClip("Internet disabled"), "a paused device is replaced before the next announcement");
        Check(Volatile.Read(ref attempts) == 1, "access-denied audio failures stay isolated and do not spin");
        denied.Say("Internet enabled");
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref attempts) == 2, 2000), "the next announcement retries a failed audio device");
        Check(retry.Started.Wait(8000), "a stalled endpoint is retired and the waiting state change gets a new device");
        Check(failed.Closed.IsSet && Volatile.Read(ref opens) == 1, "an endpoint that stops immediately does not reopen repeatedly while idle");
    }

    public sealed record Token(string Id, string Name, bool NoLanguage = false)
    {
        public string GetDescription() => Name;
        public string GetAttribute(string name) => NoLanguage ? throw new COMException("Missing language") : "409";
    }

    public sealed class Engine
    {
        public Engine GetVoices() => this;
        public bool NoLanguage { get; set; }
        public int Count => 6;
        public Token Item(int index) => index switch
        {
            0 => throw new COMException("Broken voice registration"),
            1 => new("invalid", " "),
            2 => new("selected", "Windows voice", NoLanguage),
            3 => new("other", "Windows voice"),
            4 => new("third", "Recorded voice - English"),
            _ => new("SELECTED", "Duplicate voice")
        };
        public Token? Voice { get; set; }
        public int Rate { get; set; }
        public bool AllowAudioOutputFormatChangesOnNextSet { get; set; } = true;
        public MemoryOutput AudioOutputStream
        {
            set { if (AllowAudioOutputFormatChangesOnNextSet) value.Format.Type = 18; }
        }
        public bool Fail { get; set; }
        public void Speak(string markup, int flags) { if (Fail) throw new COMException("Voice engine failed"); }
    }

    public sealed class MemoryOutput
    {
        public MemoryOutput Format => this;
        public int Type { get; set; }
        public byte[] Data { get; set; } = [1, 2, 3, 4];
        public byte[] GetData() => Data;
    }

    private sealed class Player : IWavePlayer, IWavePosition
    {
        internal readonly ManualResetEventSlim Started = new(), Closed = new(), StateRead = new();
        internal bool StopOnPlay, FailDisposal;
        private volatile PlaybackState state;
        public PlaybackState PlaybackState
        {
            get { var value = state; StateRead.Set(); return value; }
            private set => state = value;
        }
        public WaveFormat OutputWaveFormat { get; } = new(Speech.SampleRate, 16, 1);
        public float Volume { get; set; } = 1;
        public event EventHandler<StoppedEventArgs>? PlaybackStopped { add { } remove { } }
        private IWaveProvider? source;
        public void Init(IWaveProvider provider) => source = provider;
        internal bool ReadClip(string phrase)
        {
            byte[] expected = RecordedVoice.ReadPcm(phrase)!;
            byte[] bytes = new byte[expected.Length];
            if (!Started.Wait(5000)) return false;
            return SpinWait.SpinUntil(() =>
            {
                source!.Read(bytes);
                return bytes.AsSpan().SequenceEqual(expected);
            }, 5000);
        }
        public void Play() { PlaybackState = StopOnPlay ? PlaybackState.Stopped : PlaybackState.Playing; Started.Set(); }
        public void Stop() => PlaybackState = PlaybackState.Stopped;
        public void Pause() => PlaybackState = PlaybackState.Paused;
        public long GetPosition() => 0;
        public void Dispose()
        {
            Closed.Set();
            if (FailDisposal) throw new NotSupportedException("Device removed");
        }
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine("PASS: " + message);
    }
}
