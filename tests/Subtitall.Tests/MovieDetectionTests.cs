using Subtitall.Core;

namespace Subtitall.Tests;

public class MovieDetectionTests
{
    [Fact]
    public void given_punctuation_differences_when_ranking_movies_then_exact_match_is_resolved()
    {
        var movie = new TmdbMovie(1, "Spider-Man: Brand New Day", "2026-07-31", null);

        var result = MovieDetectionService.Rank("Spider Man Brand New Day", null, [movie]);

        Assert.Equal(DetectionStatus.Resolved, result.Status);
        Assert.Equal(movie, result.Movie);
    }

    [Fact]
    public void given_remakes_when_ranking_movies_then_year_breaks_exact_title_tie()
    {
        var older = new TmdbMovie(1, "The Crow", "1994-05-11", null);
        var newer = new TmdbMovie(2, "The Crow", "2024-08-21", null);

        var result = MovieDetectionService.Rank("The Crow", 2024, [older, newer]);

        Assert.Equal(DetectionStatus.Resolved, result.Status);
        Assert.Equal(newer, result.Movie);
    }

    [Fact]
    public void given_multiple_fuzzy_candidates_when_ranking_movies_then_result_is_ambiguous()
    {
        TmdbMovie[] results =
        [
            new(1, "Spider-Man: Homecoming", "2017-07-05", null),
            new(2, "Spider-Man: No Way Home", "2021-12-15", null),
        ];

        var result = MovieDetectionService.Rank("Spider Man", null, results);

        Assert.Equal(DetectionStatus.Ambiguous, result.Status);
        Assert.Equal(results, result.Candidates);
    }

    [Fact]
    public void given_one_fuzzy_candidate_with_matching_year_when_ranking_movies_then_result_is_resolved()
    {
        var movie = new TmdbMovie(1, "Spider-Man: Brand New Day", "2026-07-31", null);

        var result = MovieDetectionService.Rank("Spider Man Brand New", 2026, [movie]);

        Assert.Equal(DetectionStatus.Resolved, result.Status);
        Assert.Equal(movie, result.Movie);
    }

    [Fact]
    public void given_no_matching_movies_when_ranking_movies_then_result_is_not_found()
    {
        var result = MovieDetectionService.Rank(
            "Arrival", 2016, [new TmdbMovie(1, "Interstellar", "2014-11-05", null)]);

        Assert.Equal(DetectionStatus.NotFound, result.Status);
        Assert.Null(result.Movie);
    }

    [Fact]
    public void given_movie_with_colon_when_building_proposal_then_colon_is_a_dash()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("Spider Man Brand New Day 2026.mkv");
        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        var rename = new RenameService(library);

        var proposal = rename.BuildMovieProposal(item,
            new TmdbMovie(1, "Spider-Man: Brand New Day", "2026-07-31", null), "{Title} ({Year})");

        Assert.Equal("Spider-Man - Brand New Day (2026).mkv", proposal.NewName);
    }

    [Fact]
    public void given_missing_release_date_when_building_proposal_then_empty_year_parentheses_are_removed()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("Some Movie.mkv");
        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        var rename = new RenameService(library);

        var proposal = rename.BuildMovieProposal(item,
            new TmdbMovie(1, "Some Movie", null, null), "{Title} ({Year})");

        Assert.Equal("Some Movie.mkv", proposal.NewName);
    }

    [Fact]
    public void given_template_without_year_placeholder_when_building_proposal_then_title_is_kept()
    {
        using var dir = new TempDir();
        var video = dir.CreateFile("Some Movie 2020.mkv");
        var library = new LibraryService();
        var item = library.AddPaths([video])[0];
        var rename = new RenameService(library);

        var proposal = rename.BuildMovieProposal(item,
            new TmdbMovie(1, "Some Movie", "2020-01-01", null), "{Title}");

        Assert.Equal("Some Movie.mkv", proposal.NewName);
    }
}