namespace Subtitall.Core.Reencode;

/// <summary>Knows which ffmpeg hardware encoders exist and which ones pass a real encode test.</summary>
public static class HardwareEncoders
{
    private static readonly (HardwareKind Hardware, TargetCodec Codec, string Name)[] Encoders =
    [
        (HardwareKind.Nvidia, TargetCodec.Hevc, "hevc_nvenc"),
        (HardwareKind.Nvidia, TargetCodec.Av1, "av1_nvenc"),
        (HardwareKind.Nvidia, TargetCodec.H264, "h264_nvenc"),
        (HardwareKind.Intel, TargetCodec.Hevc, "hevc_qsv"),
        (HardwareKind.Intel, TargetCodec.Av1, "av1_qsv"),
        (HardwareKind.Intel, TargetCodec.H264, "h264_qsv"),
        (HardwareKind.Amd, TargetCodec.Hevc, "hevc_amf"),
        (HardwareKind.Amd, TargetCodec.Av1, "av1_amf"),
        (HardwareKind.Amd, TargetCodec.H264, "h264_amf"),
        (HardwareKind.Apple, TargetCodec.Hevc, "hevc_videotoolbox"),
        (HardwareKind.Apple, TargetCodec.H264, "h264_videotoolbox"),
    ];

    private static readonly HardwareKind[] Preference =
        [HardwareKind.Nvidia, HardwareKind.Intel, HardwareKind.Amd, HardwareKind.Apple];

    public static IReadOnlyList<string> Compiled(string encodersOutput)
    {
        var known = Encoders.Select(encoder => encoder.Name).ToHashSet(StringComparer.Ordinal);
        return encodersOutput
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault())
            .Where(name => name is not null && known.Contains(name))
            .Select(name => name!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public static List<string> ProbeArgs(string encoder)
    {
        var (hardware, codec, _) = Encoders.FirstOrDefault(entry => entry.Name == encoder);
        if (hardware == HardwareKind.None)
            throw new ArgumentException($"Unknown hardware encoder: {encoder}", nameof(encoder));

        var info = new VideoInfo { VideoCodec = "h264", Width = 128, Height = 72, PixelFormat = "yuv420p" };
        var options = new EncodeOptions(codec, QualityLevel.Balanced, EncodeSpeed.Normal, 0) { Hardware = hardware };
        var args = new List<string>
        {
            "-hide_banner", "-nostdin", "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=128x72:rate=30", "-frames:v", "8",
        };
        args.AddRange(EncodePlanner.VideoArgs(info, options));
        args.AddRange(["-f", "null", "-"]);
        return args;
    }

    public static IReadOnlyDictionary<TargetCodec, HardwareKind> Pick(IEnumerable<string> working)
    {
        var available = working.ToHashSet(StringComparer.Ordinal);
        var selected = new Dictionary<TargetCodec, HardwareKind>();
        foreach (var codec in Enum.GetValues<TargetCodec>())
            foreach (var hardware in Preference)
            {
                if (!Encoders.Any(entry => entry.Hardware == hardware && entry.Codec == codec && available.Contains(entry.Name)))
                    continue;
                selected[codec] = hardware;
                break;
            }
        return selected;
    }

    public static HardwareKind For(
        EncoderChoice choice, TargetCodec codec, IReadOnlyDictionary<TargetCodec, HardwareKind> detected) =>
        choice == EncoderChoice.Auto && detected.TryGetValue(codec, out var hardware) ? hardware : HardwareKind.None;

    public static string Encoder(HardwareKind hardware, TargetCodec codec) =>
        Encoders.FirstOrDefault(entry => entry.Hardware == hardware && entry.Codec == codec) is var entry && entry.Name is not null
            ? entry.Name
            : throw new ArgumentOutOfRangeException(nameof(hardware), $"No {hardware} encoder for {codec}");
}