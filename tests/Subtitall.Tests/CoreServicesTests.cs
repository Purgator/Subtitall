using Subtitall.Core;

namespace Subtitall.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        System.IO.Path.GetTempPath(), "subtitall-tests-" + Guid.NewGuid().ToString("N")[..8]);

    public TempDir() => Directory.CreateDirectory(Path);

    public string CreateFile(string relativePath, string content = "x")
    {
        var full = System.IO.Path.Combine(Path, relativePath);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
    }
}

public class LibraryServiceTests
{
    [Fact]
    public void Adds_folder_recursively_and_dedupes()
    {
        using var dir = new TempDir();
        var v1 = dir.CreateFile("Show.S01E01.mkv");
        dir.CreateFile(@"nested\Show.S01E02.mp4");
        dir.CreateFile("notes.txt");
        dir.CreateFile("cover.jpg");

        var library = new LibraryService();
        var added = library.AddPaths([dir.Path]);
        Assert.Equal(2, added.Count);

        // Re-adding the same folder or file adds nothing.
        Assert.Empty(library.AddPaths([dir.Path]));
        Assert.Empty(library.AddPaths([v1]));
        Assert.Equal(2, library.GetAll().Count);
    }

    [Fact]
    public void Skips_small_sample_files()
    {
        using var dir = new TempDir();
        dir.CreateFile("Movie.2020.1080p-sample.mkv");
        dir.CreateFile("Movie.2020.1080p.mkv");

        var library = new LibraryService();
        var added = library.AddPaths([dir.Path]);
        Assert.Single(added);
        Assert.DoesNotContain("sample", added[0].FileName);
    }

    [Fact]
    public void Remove_and_clear_work()
    {
        using var dir = new TempDir();
        var v1 = dir.CreateFile("a.S01E01.mkv");
        var library = new LibraryService();
        var added = library.AddPaths([v1]);

        Assert.True(library.Remove(added[0].Id));
        Assert.Empty(library.GetAll());

        // Removed file can be re-added.
        Assert.Single(library.AddPaths([v1]));
    }

    [Fact]
    public void AddPaths_keeps_sorted_order_and_Get_tracks_remove_and_clear()
    {
        using var dir = new TempDir();
        dir.CreateFile("z.mkv");
        dir.CreateFile("a.mkv");
        dir.CreateFile("m.mkv");
        var library = new LibraryService();

        var added = library.AddPaths([dir.Path]);

        Assert.Equal(["a.mkv", "m.mkv", "z.mkv"], added.Select(i => i.FileName));
        Assert.All(added, item => Assert.Same(item, library.Get(item.Id)));
        Assert.True(library.Remove(added[1].Id));
        Assert.Null(library.Get(added[1].Id));
        Assert.Same(added[0], library.Get(added[0].Id));

        library.Clear();

        Assert.All(added, item => Assert.Null(library.Get(item.Id)));
    }

    [Fact]
    public void RefreshSubtitleStatus_detects_existing_subtitles()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("Show.S01E01.mkv");
        dir.CreateFile("Show.S01E01.en.srt");

        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        library.RefreshSubtitleStatus(["en", "fr"]);

        Assert.True(item.Subtitles["en"]);
        Assert.False(item.Subtitles["fr"]);
    }

    [Fact]
    public void RefreshSubtitleStatus_checks_each_folder_and_only_companion_subtitles()
    {
        using var dir = new TempDir();
        dir.CreateFile(Path.Combine("one", "first.S01E01.mkv"));
        dir.CreateFile(Path.Combine("one", "first.S01E01.en.srt"));
        dir.CreateFile(Path.Combine("two", "first.S01E02.mkv"));
        dir.CreateFile(Path.Combine("two", "first.S01E02.ass"));
        dir.CreateFile(Path.Combine("two", "first.S01E03.mkv"));
        dir.CreateFile(Path.Combine("two", "first.S01E03.1080p.en.srt"));
        var library = new LibraryService();
        var items = library.AddPaths([dir.Path]);

        library.RefreshSubtitleStatus(["en", "fr"]);

        Assert.True(items.Single(i => i.FileName == "first.S01E01.mkv").Subtitles["en"]);
        Assert.False(items.Single(i => i.FileName == "first.S01E01.mkv").Subtitles["fr"]);
        Assert.True(items.Single(i => i.FileName == "first.S01E02.mkv").Subtitles["en"]);
        Assert.True(items.Single(i => i.FileName == "first.S01E02.mkv").Subtitles["fr"]);
        Assert.False(items.Single(i => i.FileName == "first.S01E03.mkv").Subtitles["en"]);
    }
}

public class SubtitleNamingTests
{
    [Fact]
    public void Builds_language_suffixed_path()
    {
        var path = SubtitleNaming.GetSubtitlePath(@"C:\videos\movie.mkv", "fr");
        Assert.Equal(@"C:\videos\movie.fr.srt", path);
    }

    [Fact]
    public void Finds_companion_subtitles()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("Show.S01E01.mkv");
        var srt = dir.CreateFile("Show.S01E01.en.srt");
        dir.CreateFile("Show.S01E02.en.srt"); // different episode — not a companion

        var companions = SubtitleNaming.FindCompanionFiles(video).ToList();
        Assert.Equal([srt], companions);
    }

    [Fact]
    public void Companions_of_longer_named_siblings_are_not_hijacked()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("My Show - 03.mkv");
        var own = dir.CreateFile("My Show - 03.en.srt");
        dir.CreateFile("My Show - 03.5.mkv");
        dir.CreateFile("My Show - 03.5.en.srt");   // the OVA's subtitle — not ours
        dir.CreateFile("My Show - 03.PROPER.en.srt"); // another release's subtitle

        var companions = SubtitleNaming.FindCompanionFiles(video).ToList();
        Assert.Equal([own], companions);
    }

    [Fact]
    public void Bare_subtitle_counts_for_any_language()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("Show.S01E01.mkv");
        dir.CreateFile("Show.S01E01.srt");

        Assert.True(SubtitleNaming.HasSubtitle(video, "en"));
        Assert.True(SubtitleNaming.HasSubtitle(video, "fr"));
    }
}

public class SettingsServiceTests
{
    [Fact]
    public void Roundtrips_and_normalizes()
    {
        using var dir = new TempDir();
        var service = new SettingsService(dir.Path);
        service.Save(new AppSettings { Languages = ["EN", "fr ", "en", ""] });

        var reloaded = new SettingsService(dir.Path);
        Assert.Equal(["en", "fr"], reloaded.Current.Languages);
    }

    [Fact]
    public void Corrupt_file_falls_back_to_defaults()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "settings.json"), "{not json!");
        var service = new SettingsService(dir.Path);
        Assert.Equal(["en"], service.Current.Languages);
    }
}

public class RenameServiceTests
{
    private static readonly List<TvEpisode> Episodes =
    [
        new(1, 1, "Pilot", "2020-01-01"),
        new(1, 2, "Second: One?", "2020-01-08"),
        new(2, 1, "Return", "2021-01-01"),
    ];

    [Fact]
    public void Proposes_template_names_and_applies_rename_with_companions()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("show.s01e02.720p.mkv");
        var sub = dir.CreateFile("show.s01e02.720p.en.srt");

        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        var service = new RenameService(library);

        var proposals = service.BuildProposals([item], "My Show", Episodes,
            "{Show} - S{Season}E{Episode} - {Title}");
        Assert.Single(proposals);
        // Invalid chars from the episode title must be stripped.
        Assert.Equal("My Show - S01E02 - Second One.mkv", proposals[0].NewName);
        Assert.True(proposals[0].CanApply);

        var outcomes = service.Apply(proposals);
        Assert.True(outcomes[0].Renamed);
        Assert.True(File.Exists(Path.Combine(dir.Path, "My Show - S01E02 - Second One.mkv")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "My Show - S01E02 - Second One.en.srt")));
        Assert.False(File.Exists(video));
        Assert.False(File.Exists(sub));
        Assert.Equal("My Show - S01E02 - Second One.mkv", item.FileName);
    }

    [Fact]
    public void Maps_absolute_numbering_onto_seasons()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("My Show - 03.mkv"); // 3rd episode overall → S02E01

        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        var service = new RenameService(library);

        var proposals = service.BuildProposals([item], "My Show", Episodes,
            "{Show} - S{Season}E{Episode} - {Title}");
        Assert.Equal("My Show - S02E01 - Return.mkv", proposals[0].NewName);
    }

    [Fact]
    public void Flags_unknown_episode_and_existing_target()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("show.s09e09.mkv");
        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        var service = new RenameService(library);

        var proposals = service.BuildProposals([item], "My Show", Episodes,
            "{Show} - S{Season}E{Episode} - {Title}");
        Assert.False(proposals[0].CanApply);
        Assert.Contains("not found", proposals[0].Problem);

        // Existing target file blocks the rename.
        var video2 = dir.CreateFile("show.s01e01.mkv");
        dir.CreateFile("My Show - S01E01 - Pilot.mkv");
        var item2 = library.AddPaths([video2])[0];
        var proposals2 = service.BuildProposals([item2], "My Show", Episodes,
            "{Show} - S{Season}E{Episode} - {Title}");
        Assert.False(proposals2[0].CanApply);
        Assert.Contains("already exists", proposals2[0].Problem);
    }

    [Fact]
    public void Multi_episode_files_keep_both_markers()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("show.s01e01e02.mkv");
        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        var service = new RenameService(library);

        var proposals = service.BuildProposals([item], "My Show", Episodes,
            "{Show} - S{Season}E{Episode} - {Title}");
        Assert.Equal("My Show - S01E01-E02 - Pilot & Second One.mkv", proposals[0].NewName);
    }

    [Fact]
    public void Duplicate_targets_in_one_batch_are_flagged()
    {
        using var dir = new TempDir();
        var a = dir.CreateFile("show.s01e01.mkv");
        var b = dir.CreateFile("show.1x01.720p.mkv");
        var library = new LibraryService();
        var items = library.AddPaths([a, b]);
        var service = new RenameService(library);

        var proposals = service.BuildProposals(items, "My Show", Episodes,
            "{Show} - S{Season}E{Episode} - {Title}");
        Assert.All(proposals, p => Assert.False(p.CanApply));
        Assert.All(proposals, p => Assert.Contains("exact name", p.Problem));
    }

    [Fact]
    public void Companion_conflict_still_renames_video_with_warning()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("show.s01e01.mkv");
        dir.CreateFile("show.s01e01.en.srt");
        dir.CreateFile("My Show - S01E01 - Pilot.en.srt"); // target subtitle name taken

        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        var service = new RenameService(library);

        var proposals = service.BuildProposals([item], "My Show", Episodes,
            "{Show} - S{Season}E{Episode} - {Title}");
        var outcomes = service.Apply(proposals);

        Assert.True(outcomes[0].Renamed);
        Assert.Contains("kept its name", outcomes[0].Error);
        Assert.True(File.Exists(Path.Combine(dir.Path, "My Show - S01E01 - Pilot.mkv")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "show.s01e01.en.srt"))); // untouched
    }

    [Fact]
    public void Rejects_files_from_a_different_show()
    {
        using var dir = new TempDir();
        var stranger = dir.CreateFile("[SubsPlease] Frieren - 02 (1080p).mkv");
        var match = dir.CreateFile("My Show - 02.mkv");

        var library = new LibraryService();
        var items = library.AddPaths([stranger, match]);
        var service = new RenameService(library);

        var proposals = service.BuildProposals(items, "My Show", Episodes,
            "{Show} - S{Season}E{Episode} - {Title}");

        var strangerProposal = proposals.Single(p => p.OldName.Contains("Frieren"));
        Assert.False(strangerProposal.CanApply);
        Assert.Contains("Doesn't look like", strangerProposal.Problem);

        var matchProposal = proposals.Single(p => p.OldName.Contains("My Show"));
        Assert.True(matchProposal.CanApply);
    }

    [Fact]
    public void Show_matching_tolerates_long_official_names()
    {
        // "Frieren" must match "Frieren: Beyond Journey's End" (containment, not Jaccard).
        Assert.True(TextMatch.Containment("Frieren", "Frieren: Beyond Journey's End") >= 0.6);
        Assert.True(TextMatch.Containment("The Office US", "The Office") >= 0.6);
        Assert.True(TextMatch.Containment("Breaking Bad", "Breaking Bad") >= 0.6);
        Assert.False(TextMatch.Containment("Frieren", "Breaking Bad") >= 0.6);
    }

    [Fact]
    public void Show_matching_knows_aliases_and_acronyms()
    {
        string[] attackOnTitan = ["Attack on Titan", "Shingeki no Kyojin", "L'attaque des Titans"];

        // Romaji filename title matches through the alias list.
        Assert.True(TextMatch.MatchesShowName("Shingeki no Kyojin", attackOnTitan));
        // Acronyms of any known name match ("SnK", "AoT").
        Assert.True(TextMatch.MatchesShowName("SnK", attackOnTitan));
        Assert.True(TextMatch.MatchesShowName("AoT", attackOnTitan));
        // Unrelated titles and acronyms still don't.
        Assert.False(TextMatch.MatchesShowName("Breaking Bad", attackOnTitan));
        Assert.False(TextMatch.MatchesShowName("BB", attackOnTitan));
        // Acronym matching never applies to multi-word titles.
        Assert.False(TextMatch.MatchesShowName("Super new Kids", ["Attack on Titan"]));
    }

    [Fact]
    public void Rename_accepts_alias_and_acronym_named_files()
    {
        using var dir = new TempDir();
        var romaji = dir.CreateFile("[Erai-raws] Shingeki no Kyojin - 02 [1080p].mkv");
        var acronym = dir.CreateFile("SnK.S01E01.1080p.mkv");

        var library = new LibraryService();
        var items = library.AddPaths([romaji, acronym]);
        var service = new RenameService(library);

        var proposals = service.BuildProposals(items, "Attack on Titan", Episodes,
            "{Show} - S{Season}E{Episode} - {Title}",
            alternateNames: ["Shingeki no Kyojin", "進撃の巨人"]);

        Assert.All(proposals, p => Assert.True(p.CanApply, p.Problem));
        Assert.Contains(proposals, p => p.NewName == "Attack on Titan - S01E02 - Second One.mkv");
        Assert.Contains(proposals, p => p.NewName == "Attack on Titan - S01E01 - Pilot.mkv");
    }

    [Fact]
    public void Missing_episode_title_leaves_clean_name()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("show.s01e01.mkv");
        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        var service = new RenameService(library);

        var episodes = new List<TvEpisode> { new(1, 1, "", null) };
        var proposals = service.BuildProposals([item], "My Show", episodes,
            "{Show} - S{Season}E{Episode} - {Title}");
        Assert.Equal("My Show - S01E01.mkv", proposals[0].NewName);
    }
}
