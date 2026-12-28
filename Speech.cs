using System.Diagnostics;
using NAudio.Wave;
using System.Runtime.InteropServices;
using System.Text;
using System.Security;
using System.Text.RegularExpressions;

namespace Voltura.NetOn;

internal sealed class Speech : IDisposable
{
    internal sealed record VoiceChoice(string Id, string Name);
    private readonly Func<string?> preferredVoice;
    private readonly Func<IWavePlayer> createOutput;
    public Speech(Func<string?>? preferredVoice = null, Func<IWavePlayer>? createOutput = null)
    {
        this.preferredVoice = preferredVoice ?? (() => null);
        // NAudio 3 sizes each buffer individually: three 50 ms buffers retain 150 ms total.
        this.createOutput = createOutput ?? (() => new WaveOut { BufferMilliseconds = 50, NumberOfBuffers = 3 });
    }
    internal const int SampleRate = 22050;
    private string? pending;
    private bool requested;
    private AnnouncementAudio? activeSource;
    private readonly ManualResetEventSlim shutdown = new();
    private readonly object gate = new();
    private bool disposed;
    private volatile bool muted;
    private int playbackGeneration;
    private Thread? worker;

    public void SetMuted(bool value)
    {
        lock (gate)
        {
            if (disposed || (muted == value && worker is not null)) return;
            muted = value;
            if (value)
            {
                Interlocked.Increment(ref playbackGeneration);
                pending = null;
                activeSource?.Clear();
            }
            else EnsureWorker();
            WakeWorker();
        }
    }

    private void WakeWorker()
    {
        requested = true;
        Monitor.Pulse(gate);
    }

    private void EnsureWorker()
    {
        if (worker is not null) return;
        worker = new Thread(PlayAnnouncements) { IsBackground = true, Name = "NetOn speech" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    public void Say(string text)
    {
        lock (gate)
        {
            if (disposed || muted) return;
            EnsureWorker();
            // Finish the current recording; retain only the newest waiting announcement.
            pending = text;
            WakeWorker();
        }
    }

    private void PlayAnnouncements()
    {
        IWavePlayer? output = null;
        AnnouncementAudio? source = null;
        int openedGeneration = -1;
        try
        {
            while (true)
            {
                int generation;
                lock (gate)
                {
                    while (!disposed && !requested) Monitor.Wait(gate);
                    if (disposed) break;
                    generation = playbackGeneration;
                    requested = false;
                }
                // A quick mute/unmute still needs to flush any queued device buffers.
                if (openedGeneration != generation) CloseOutput(ref output);
                if (muted) continue;
                try
                {
                    if (output is null || output.PlaybackState != PlaybackState.Playing)
                    {
                        CloseOutput(ref output);
                        source = new AnnouncementAudio();
                        openedGeneration = generation;
                        output = createOutput();
                        output.Init(source);
                        output.Play();
                        // Warm the endpoint once, without a beep, before sending any speech.
                        for (int i = 0; i < 24 && IsCurrent(generation); i++) shutdown.Wait(50);
                    }
                    string? text;
                    lock (gate)
                    {
                        if (!IsCurrent(generation)) continue;
                        // Coalesce any changes made while opening or warming this endpoint.
                        text = pending;
                        pending = null;
                        requested = false;
                    }
                    if (output.PlaybackState != PlaybackState.Playing) { CloseOutput(ref output); continue; }
                    if (text is null) continue;
                    byte[] pcm = RenderWave(text, preferredVoice())[44..];
                    lock (gate)
                    {
                        // A slow synthesizer can finish after a newer network change.
                        // Only already-playing announcements should finish in full.
                        if (!IsCurrent(generation) || pending is not null) continue;
                        activeSource = source!;
                        activeSource.Play(pcm);
                    }
                    // Wait for the actual device position, not a guessed recording duration.
                    // Compare modulo 32 bits because WinMM's byte counter wraps on long-running sessions.
                    long started = Stopwatch.GetTimestamp();
                    TimeSpan limit = TimeSpan.FromSeconds(2 + pcm.Length / (2d * SampleRate));
                    while (IsCurrent(generation))
                    {
                        if (output.PlaybackState != PlaybackState.Playing) { CloseOutput(ref output); break; }
                        if (source!.EndPosition is long end &&
                            (output is not IWavePosition position || unchecked((int)((uint)position.GetPosition() - (uint)end)) >= 0)) break;
                        // A disconnected device can stay "Playing" but stop pulling buffers or reporting progress.
                        if (Stopwatch.GetElapsedTime(started) >= limit) { CloseOutput(ref output); break; }
                        shutdown.Wait(25);
                    }
                }
                catch (Exception ex) when (Recoverable(ex))
                {
                    // Audio failure must never block network controls or Exit. Retry on the next request.
                    CloseOutput(ref output);
                }
                finally
                {
                    lock (gate) { activeSource?.Clear(); activeSource = null; }
                }
            }
        }
        finally
        {
            CloseOutput(ref output);
            lock (gate) shutdown.Dispose();
        }
    }

    private bool IsCurrent(int generation) =>
        !shutdown.IsSet && !muted && generation == Volatile.Read(ref playbackGeneration);

    // Audio drivers and third-party SAPI voices can throw different managed errors.
    // Isolate those optional components at their boundaries, retaining fatal runtime errors.
    private static bool Recoverable(Exception error) =>
        error is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    private static void CloseOutput(ref IWavePlayer? output)
    {
        var previous = output;
        output = null;
        try { previous?.Dispose(); }
        catch (Exception ex) when (Recoverable(ex)) { }
    }

    private static object CreateSapi(string name) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(name, throwOnError: true)!)!;

    private static void Release(object? instance)
    {
        if (instance is null || !Marshal.IsComObject(instance)) return;
        try { Marshal.FinalReleaseComObject(instance); }
        catch (Exception ex) when (Recoverable(ex)) { }
    }

    // A single broken language pack must not hide or block the voices following it.
    private static bool VisitVoices(object voice, Func<dynamic, bool> visit)
    {
        object? tokens = null;
        try
        {
            tokens = ((dynamic)voice).GetVoices();
            int count = ((dynamic)tokens).Count;
            for (int i = 0; i < count; i++)
            {
                object? token = null;
                try
                {
                    token = ((dynamic)tokens).Item(i);
                    if (token is not null && visit(token)) return true;
                }
                catch (Exception ex) when (Recoverable(ex)) { }
                finally { Release(token); }
            }
            return false;
        }
        finally { Release(tokens); }
    }

    internal static IReadOnlyList<VoiceChoice> ListVoices() => ListVoices(CreateSapi);

    internal static IReadOnlyList<VoiceChoice> ListVoices(Func<string, object> create)
    {
        object? voice = null;
        var choices = new List<VoiceChoice>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase) { "Recorded voice - English" };
        try
        {
            voice = create("SAPI.SpVoice");
            VisitVoices(voice, token =>
            {
                string? id = token.Id, name = token.GetDescription();
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || !ids.Add(id)) return false;
                string label = name.Trim();
                for (int suffix = 2; !names.Add(label); suffix++) label = $"{name.Trim()} ({suffix})";
                choices.Add(new VoiceChoice(id, label));
                return false;
            });
        }
        catch (Exception ex) when (Recoverable(ex)) { }
        finally { Release(voice); }
        return choices;
    }

    internal static string PronunciationMarkup(string text, bool english)
    {
        string escaped = SecurityElement.Escape(text) ?? "";
        string brand = english
            ? "<pron sym=\"v ao l - t uw 1 - r aa\">Voltura</pron><silence msec=\"100\"/><pron sym=\"aa 1 - b eh 1\">AB</pron>"
            : "Voltuura, Aabe";
        return Regex.Replace(escaped, @"\bVoltura\s+AB\b", _ => brand, RegexOptions.IgnoreCase);
    }

    internal static byte[] RenderWave(string text, string? voiceId = null) => RenderWave(text, voiceId, CreateSapi);

    internal static byte[] RenderWave(string text, string? voiceId, Func<string, object> create)
    {
        if (voiceId is null or RecordedVoice.Id && RecordedVoice.ReadPcm(text) is { } recording) return WrapPcm(recording);
        object? voice = null, memory = null, format = null;
        try
        {
            voice = create("SAPI.SpVoice");
            bool matchedVoice = VisitVoices(voice, token =>
            {
                bool matches = voiceId is not null ? string.Equals((string?)token.Id, voiceId, StringComparison.OrdinalIgnoreCase)
                    : ((string?)token.GetDescription())?.Contains("Zira", StringComparison.OrdinalIgnoreCase) == true;
                if (matches) ((dynamic)voice).Voice = token;
                return matches;
            });
            if (voiceId is not null && !matchedVoice && RecordedVoice.ReadPcm(text) is { } fallback) return WrapPcm(fallback);
            ((dynamic)voice).Rate = -1;
            memory = create("SAPI.SpMemoryStream");
            dynamic output = memory;
            format = output.Format;
            ((dynamic)format).Type = 22; // 22.05 kHz, 16-bit mono PCM.
            ((dynamic)voice).AllowAudioOutputFormatChangesOnNextSet = false;
            ((dynamic)voice).AudioOutputStream = output;
            object selected = ((dynamic)voice).Voice;
            string? language = null;
            try { language = ((dynamic)selected).GetAttribute("Language"); }
            catch (Exception ex) when (Recoverable(ex)) { } // Missing metadata need not disable a working voice.
            finally { Release(selected); }
            bool english = language?.Split(';').Any(part => int.TryParse(part, System.Globalization.NumberStyles.HexNumber, null, out int id) && (id & 0x3ff) == 9) == true;
            ((dynamic)voice).Speak(PronunciationMarkup(text, english), 8);
            byte[] speech = (byte[])output.GetData();
            if (speech is not { Length: > 0 } || speech.Length % 2 != 0) throw new InvalidDataException("Voice returned incomplete PCM audio.");
            return WrapPcm(speech);
        }
        catch (Exception ex) when (Recoverable(ex))
        {
            // Installed engines may disappear or fail after enumeration.
            if (RecordedVoice.ReadPcm(text) is { } fallback) return WrapPcm(fallback);
            throw;
        }
        finally
        {
            Release(voice);
            Release(format);
            Release(memory);
        }
    }

    internal static byte[] WrapPcm(byte[] speech)
    {
        using var wave = new MemoryStream(44 + speech.Length);
        using var writer = new BinaryWriter(wave, Encoding.ASCII, leaveOpen: true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + speech.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(SampleRate);
        writer.Write(SampleRate * 2); writer.Write((short)2); writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(speech.Length);
        writer.Write(speech);
        return wave.ToArray();
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            shutdown.Set();
            pending = null;
            activeSource?.Clear();
            if (worker is null) shutdown.Dispose();
            else WakeWorker();
        }
    }
}
