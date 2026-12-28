namespace Voltura.NetOn;

internal static class RecordedVoice
{
    internal const string Id = "recorded-offline";
    internal static readonly IReadOnlyDictionary<string, string> Phrases = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Internet enabled"] = "internet-on", ["Internet disabled"] = "internet-off",
        ["NetOn by Voltura AB"] = "about", ["NetOn set to start with Windows"] = "startup-on",
        ["NetOn will not start with Windows"] = "startup-off", ["Colors reset"] = "colors-reset",
        ["Please select foreground color"] = "foreground", ["Please select background color"] = "background"
    };

    internal static byte[]? ReadPcm(string text)
    {
        if (!Phrases.TryGetValue(text, out string? id)) return null;
        using var stream = typeof(RecordedVoice).Assembly.GetManifestResourceStream($"Voltura.NetOn.Voice.{id}.wav");
        return stream is null ? null : ReadWave(stream);
    }

    // Missing or damaged embedded audio uses the same Windows speech fallback.
    internal static byte[]? ReadWave(Stream stream)
    {
        if (stream.Length < 12) return null;
        using var reader = new BinaryReader(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        string FourCc() => System.Text.Encoding.ASCII.GetString(reader.ReadBytes(4));
        if (FourCc() != "RIFF") return null;
        long end = 8L + reader.ReadUInt32();
        if (end < 12 || end > stream.Length || FourCc() != "WAVE") return null;
        bool validFormat = false;
        long dataOffset = 0;
        int dataLength = 0;
        while (stream.Position + 8 <= end)
        {
            string chunk = FourCc();
            int length = reader.ReadInt32();
            long next = stream.Position + length + (length & 1);
            if (length < 0 || next > end) return null;
            if (chunk == "fmt ")
            {
                if (length < 16 || validFormat) return null;
                int format = reader.ReadUInt16(), channels = reader.ReadUInt16(), rate = reader.ReadInt32();
                int bytesPerSecond = reader.ReadInt32(), block = reader.ReadUInt16(), bits = reader.ReadUInt16();
                if (format != 1 || channels != 1 || rate != Speech.SampleRate || bytesPerSecond != rate * 2 || block != 2 || bits != 16)
                    return null;
                validFormat = true;
            }
            if (chunk == "data")
            {
                if (length == 0 || length % 2 != 0 || dataLength != 0) return null;
                dataOffset = stream.Position;
                dataLength = length;
            }
            stream.Position = next;
        }
        if (stream.Position != end || !validFormat || dataLength == 0) return null;
        stream.Position = dataOffset;
        byte[] pcm = reader.ReadBytes(dataLength);
        return pcm.Length == dataLength ? pcm : null;
    }
}
