using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Subtitall.Core;

/// <summary>A movie returned by TMDB, with the details used by the rename feature.</summary>
public sealed record TmdbMovie(int Id, string Title, string? ReleaseDate, string? ImageUrl);

/// <summary>Outcome of matching one filename title against TMDB.</summary>
public sealed record MovieDetection(
    string Title, DetectionStatus Status, TmdbMovie? Movie, IReadOnlyList<TmdbMovie> Candidates, bool ChosenByUser = false);

/// <summary>Matches usable movie filenames against TMDB and remembers lookups and user choices for the session.</summary>
public sealed class MovieDetectionService(TmdbService tmdb)
{
    private readonly ConcurrentDictionary<string, MovieDetection> _byTitle = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, TmdbMovie> _choices = new(StringComparer.OrdinalIgnoreCase);

    public bool IsConfigured => tmdb.IsConfigured;

    public async Task<MovieDetection> DetectAsync(string title, int? year, CancellationToken ct)
    {
        title = title.Trim();
        if (_choices.TryGetValue(title, out var chosen))
            return new MovieDetection(title, DetectionStatus.Resolved, chosen, [chosen], ChosenByUser: true);
        if (_byTitle.TryGetValue(title, out var cached))
            return cached;

        var results = await tmdb.SearchMoviesAsync(title, year, ct);
        if (results.Count == 0 && year.HasValue)
            results = await tmdb.SearchMoviesAsync(title, ct: ct);
        var detection = Rank(title, year, results);
        if (results.Count > 0)
            _byTitle[title] = detection;
        return detection;
    }

    /// <summary>Remembers the user's movie pick for a filename title.</summary>
    public void Choose(string title, TmdbMovie movie)
    {
        title = title.Trim();
        _choices[title] = movie;
        _byTitle.TryRemove(title, out _);
    }

    /// <summary>Ranks exact title matches first, then year-matched fuzzy results; uncertain results stay selectable.</summary>
    internal static MovieDetection Rank(string title, int? year, IReadOnlyList<TmdbMovie> results)
    {
        if (results.Count == 0)
            return new MovieDetection(title, DetectionStatus.NotFound, null, []);

        var normalizedTitle = Normalize(title);
        var exact = results.Where(m => Normalize(m.Title) == normalizedTitle).ToList();
        if (exact.Count > 1 && year is int exactYear)
        {
            var sameYear = exact.Where(m => MovieYear(m) == exactYear).ToList();
            if (sameYear.Count > 0)
                exact = sameYear;
        }
        if (exact.Count == 1)
            return new MovieDetection(title, DetectionStatus.Resolved, exact[0], exact);
        if (exact.Count > 1)
            return new MovieDetection(title, DetectionStatus.Ambiguous, null, exact);

        List<TmdbMovie> fuzzy = TextMatch.Tokenize(title).Count == 0
            ? []
            : results.Where(m => TextMatch.MatchesShowName(title, [m.Title])).ToList();
        if (year is int fuzzyYear)
        {
            var sameYear = fuzzy.Where(m => MovieYear(m) == fuzzyYear).ToList();
            if (sameYear.Count == 1)
                return new MovieDetection(title, DetectionStatus.Resolved, sameYear[0], sameYear);
            if (sameYear.Count > 1)
                return new MovieDetection(title, DetectionStatus.Ambiguous, null, sameYear);
        }
        if (fuzzy.Count > 0)
            return new MovieDetection(title, DetectionStatus.Ambiguous, null, fuzzy);

        return new MovieDetection(title, DetectionStatus.NotFound, null, results.Take(6).ToList());
    }

    private static int? MovieYear(TmdbMovie movie) =>
        movie.ReleaseDate is { Length: >= 4 } date && int.TryParse(date[..4], out var year) ? year : null;

    private static string Normalize(string title) =>
        Regex.Replace(title.ToLowerInvariant(), @"[^a-z0-9]+", " ").Trim();
}