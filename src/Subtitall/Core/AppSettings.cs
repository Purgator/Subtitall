namespace Subtitall.Core;

/// <summary>User settings, persisted as JSON in %APPDATA%/Subtitall.</summary>
public sealed class AppSettings
{
    /// <summary>Subtitle languages to fetch, as ISO 639-1 codes, in priority order.</summary>
    public List<string> Languages { get; set; } = ["en"];

    /// <summary>Enabled out of the box when the build ships a built-in key.</summary>
    public ProviderSettings OpenSubtitles { get; set; } = new() { Enabled = BuiltInKeys.OpenSubtitles.Length > 0 };

    public ProviderSettings SubDl { get; set; } = new();

    /// <summary>SubSource (former Subscene archive) — free API key.</summary>
    public ProviderSettings SubSource { get; set; } = new();

    /// <summary>TMDB — optional metadata source for renaming (free API key); TVMaze stays keyless.</summary>
    public ProviderSettings Tmdb { get; set; } = new() { Enabled = BuiltInKeys.Tmdb.Length > 0 };

    /// <summary>Gestdown (Addic7ed proxy) — keyless, TV shows only.</summary>
    public ProviderSettings Gestdown { get; set; } = new() { Enabled = true };

    /// <summary>Template used by the rename feature.</summary>
    public string RenameTemplate { get; set; } = "{Show} - S{Season}E{Episode} - {Title}";

    /// <summary>Template used when renaming movies.</summary>
    public string MovieRenameTemplate { get; set; } = "{Title} ({Year})";

    /// <summary>Re-download and overwrite subtitle files that already exist.</summary>
    public bool OverwriteExisting { get; set; }

    /// <summary>How the Re-encode tab shrinks videos.</summary>
    public ReencodeSettings Reencode { get; set; } = new();
}

public sealed class ReencodeSettings
{
    /// <summary>Folder (or file) of an ffmpeg the user wants used instead of the app's or the PATH's.</summary>
    public string FfmpegPath { get; set; } = "";

    public Reencode.TargetCodec Codec { get; set; } = Subtitall.Core.Reencode.TargetCodec.Hevc;

    public Reencode.QualityLevel Quality { get; set; } = Subtitall.Core.Reencode.QualityLevel.Balanced;

    public Reencode.EncodeSpeed Speed { get; set; } = Subtitall.Core.Reencode.EncodeSpeed.Normal;

    public Reencode.EncoderChoice Encoder { get; set; } = Subtitall.Core.Reencode.EncoderChoice.Auto;

    public bool HardwareDecoding { get; set; }

    public bool FullPower { get; set; }

    /// <summary>Scale taller videos down to this height; 0 keeps the resolution.</summary>
    public int MaxHeight { get; set; }

    /// <summary>Keep the original file when accepting a re-encoded copy.</summary>
    public bool KeepOriginal { get; set; }
}

public sealed class ProviderSettings
{
    public bool Enabled { get; set; }

    public string ApiKey { get; set; } = "";

    /// <summary>Optional account login — OpenSubtitles uses it for the per-user download quota.</summary>
    public string Username { get; set; } = "";

    public string Password { get; set; } = "";

    /// <summary>The user's own key when entered, else the key baked into the official build.</summary>
    public string ResolveApiKey(string builtIn) =>
        ApiKey.Trim() is { Length: > 0 } own ? own : builtIn;
}
