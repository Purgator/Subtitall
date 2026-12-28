using ElectronNET.API;
using ElectronNET.API.Entities;
using Subtitall.Core;
using Subtitall.Core.Providers;

namespace Subtitall.Api;

public static class Endpoints
{
    public static void MapSubtitallApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // ---- Meta ----------------------------------------------------------
        api.MapGet("/meta", () => Results.Ok(new
        {
            version = UserAgent.Version,
            isElectron = ElectronBridge.IsActive,
            languages = Languages.All.Select(l => new { code = l.Code, name = l.Name }),
            // Which providers this build ships a key for (never the keys themselves).
            builtInKeys = new
            {
                openSubtitles = BuiltInKeys.OpenSubtitles.Length > 0,
                tmdb = BuiltInKeys.Tmdb.Length > 0,
            },
        }));

        // ---- Library -------------------------------------------------------
        api.MapGet("/library", (LibraryService library, SettingsService settings) =>
        {
            library.RefreshSubtitleStatus(settings.Current.Languages);
            return Results.Ok(ToDtos(library));
        });

        api.MapPost("/library/add", (
            AddPathsRequest request, LibraryService library, SettingsService settings,
            MediaDetectionService detection, EventBus events) =>
        {
            var added = library.AddPaths(request.Paths ?? []);
            library.RefreshSubtitleStatus(settings.Current.Languages);
            events.Publish("library-changed");
            detection.Queue(added);
            return Results.Ok(new { added = added.Count, items = ToDtos(library) });
        });

        api.MapPost("/library/browse", async (
            BrowseRequest request, LibraryService library, SettingsService settings,
            MediaDetectionService detection, EventBus events) =>
        {
            if (!ElectronBridge.IsActive)
                return Results.Problem("File dialogs require the desktop app", statusCode: 501);

            var window = Electron.WindowManager.BrowserWindows.FirstOrDefault();
            var options = request.Mode == "folder"
                ? new OpenDialogOptions
                {
                    Title = "Add a folder — videos are scanned recursively",
                    Properties = [OpenDialogProperty.openDirectory],
                }
                : new OpenDialogOptions
                {
                    Title = "Add video files",
                    Properties = [OpenDialogProperty.openFile, OpenDialogProperty.multiSelections],
                    Filters =
                    [
                        new FileFilter { Name = "Videos", Extensions = ["mkv", "mp4", "avi", "mov", "m4v", "wmv", "flv", "webm", "mpg", "mpeg", "m2ts", "ogm"] },
                        new FileFilter { Name = "All files", Extensions = ["*"] },
                    ],
                };

            var paths = await Electron.Dialog.ShowOpenDialogAsync(window, options);
            var addedItems = paths is { Length: > 0 } ? library.AddPaths(paths) : [];
            library.RefreshSubtitleStatus(settings.Current.Languages);
            if (addedItems.Count > 0)
            {
                events.Publish("library-changed");
                detection.Queue(addedItems);
            }
            return Results.Ok(new { added = addedItems.Count, items = ToDtos(library) });
        });

        // ---- Detection (which show / which season a file is) -----------------
        api.MapPost("/library/detect", async (MediaDetectionService detection, CancellationToken ct) =>
        {
            await detection.RunAllAsync(ct);
            return Results.NoContent();
        });

        // The user picked the show for every file parsed to the given title.
        api.MapPost("/library/show", async (
            ChooseShowRequest request, LibraryService library, ShowDetectionService shows,
            MediaDetectionService detection, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || request.Show is null)
                return Results.BadRequest(new { message = "A title and a show are required" });
            shows.Choose(request.Title, request.Show);
            var affected = library.GetAll()
                .Where(i => string.Equals(i.Parsed.Title.Trim(), request.Title.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            await detection.RunAsync(affected, ct);
            return Results.Ok(ToDtos(library, affected));
        });

        api.MapPost("/library/movie", async (
            ChooseMovieRequest request, LibraryService library, MovieDetectionService movies,
            MediaDetectionService detection, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || request.Movie is null)
                return Results.BadRequest(new { message = "A title and a movie are required" });
            movies.Choose(request.Title, request.Movie);
            var affected = library.GetAll()
                .Where(i => !i.Parsed.IsEpisode &&
                    string.Equals(i.Parsed.Title.Trim(), request.Title.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            await detection.RunAsync(affected, ct);
            return Results.Ok(ToDtos(library, affected));
        });

        // The user said what one file is (show + season + episode) — for names that say nothing,
        // or say it wrong. Without a show, the file goes back to automatic detection.
        api.MapPost("/library/identify", async (
            IdentifyRequest request, LibraryService library, ShowDetectionService shows,
            MediaDetectionService detection, EventBus events, CancellationToken ct) =>
        {
            var item = library.Get(request.ItemId ?? "");
            if (item is null)
                return Results.NotFound();

            if (request.Show is null)
            {
                library.Reread(item);
                item.Detection = null;
            }
            else
            {
                if (request.Season is not >= 0 || request.Episode is not >= 1)
                    return Results.BadRequest(new { message = "A season and an episode are required" });
                shows.Choose(request.Show.Name, request.Show);
                library.Identify(item, new ParsedMedia
                {
                    Title = request.Show.Name,
                    Season = request.Season,
                    Episode = request.Episode,
                    ReleaseGroup = item.Parsed.ReleaseGroup,
                }, NameSource.User, null);
            }
            await detection.RunAsync([item], ct);
            events.Publish("library-changed");
            return Results.Ok(ToDtos(library, [item]).First());
        });

        // The user set the season for files whose names carry only an episode number.
        api.MapPost("/library/season", async (
            SetSeasonRequest request, LibraryService library, MediaDetectionService detection, CancellationToken ct) =>
        {
            var items = (request.ItemIds ?? []).Select(library.Get).OfType<MediaItem>().ToList();
            foreach (var item in items)
                item.SeasonOverride = request.Season is > 0 ? request.Season : null;
            await detection.RunAsync(items, ct);
            return Results.Ok(ToDtos(library, items));
        });

        api.MapDelete("/library/{id}", (string id, LibraryService library, EventBus events) =>
        {
            if (!library.Remove(id))
                return Results.NotFound();
            events.Publish("library-changed");
            return Results.NoContent();
        });

        api.MapDelete("/library", (LibraryService library, EventBus events) =>
        {
            library.Clear();
            events.Publish("library-changed");
            return Results.NoContent();
        });

        api.MapPost("/shell/reveal", (RevealRequest request, LibraryService library) =>
        {
            var item = library.Get(request.ItemId);
            if (item is null || !File.Exists(item.Path))
                return Results.NotFound();
            if (ElectronBridge.IsActive)
                Electron.Shell.ShowItemInFolderAsync(item.Path);
            else if (OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{item.Path}\"");
            return Results.NoContent();
        });

        api.MapPost("/shell/open", (OpenUrlRequest request) =>
        {
            // Only web links, and only ones we produced (trailers, official sites).
            if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                return Results.BadRequest(new { message = "Not a web link" });
            if (ElectronBridge.IsActive)
                Electron.Shell.OpenExternalAsync(uri.ToString());
            else if (OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
            return Results.NoContent();
        });

        // ---- Shows (detected in the library) ---------------------------------
        // Every show the linked files were matched to, with how much of it they cover.
        api.MapGet("/shows", async (LibraryService library, MediaDetectionService detection, CancellationToken ct) =>
        {
            var items = library.GetAll();
            await detection.EnsureAsync(items, ct);
            var today = DateOnly.FromDateTime(DateTime.Today);
            var shows = items
                .Where(i => i.Detection?.Show is not null)
                .GroupBy(i => ShowDetectionService.Key(i.Detection!.Show!.Show))
                .Select(g =>
                {
                    var resolved = g.First().Detection!.Show!;
                    var coverage = EpisodeCoverage.Compute(resolved.Episodes, LinkedFiles(g), today);
                    return new
                    {
                        show = ShowDto(resolved.Show),
                        files = g.Count(),
                        seasons = coverage.Count,
                        aired = coverage.Sum(s => s.Aired),
                        have = coverage.Sum(s => s.Have),
                        missing = coverage.Sum(s => s.Missing),
                        unaired = coverage.Sum(s => s.Unaired),
                    };
                })
                .OrderBy(s => s.show.Name)
                .ToList();
            return Results.Ok(shows);
        });

        // Episode list of any show (specials included, as season 0) — feeds the episode picker.
        api.MapPost("/shows/episodes", async (TvShow show, ShowDetectionService shows, CancellationToken ct) =>
        {
            var resolved = await shows.GetDetailsAsync(show, ct);
            return Results.Ok(resolved.Episodes.OrderBy(e => e.Season).ThenBy(e => e.Number));
        });

        // Full picture of one show: metadata, trailer, every episode in viewing order with
        // the linked file that covers it, and what's missing.
        api.MapGet("/shows/{source}/{id:int}", async (
            string source, int id, LibraryService library, ShowDetectionService shows,
            MediaDetectionService detection, CancellationToken ct) =>
        {
            var items = library.GetAll();
            await detection.EnsureAsync(items, ct);
            var linked = items
                .Where(i => i.Detection?.Show is { } s && s.Show.Source == source && s.Show.Id == id)
                .ToList();
            var resolved = linked.FirstOrDefault()?.Detection?.Show;
            if (resolved is null)
                return Results.NotFound();

            var infoTask = shows.GetInfoAsync(resolved.Show, ct);
            var coverage = EpisodeCoverage.Compute(resolved.Episodes, LinkedFiles(linked), DateOnly.FromDateTime(DateTime.Today));
            var info = await infoTask;
            return Results.Ok(new
            {
                show = ShowDto(resolved.Show),
                info,
                aliases = resolved.Aliases,
                files = linked.Count,
                seasons = coverage,
                aired = coverage.Sum(s => s.Aired),
                have = coverage.Sum(s => s.Have),
                missing = coverage.Sum(s => s.Missing),
                unaired = coverage.Sum(s => s.Unaired),
            });
        });

        // ---- Subtitles -----------------------------------------------------
        api.MapPost("/subtitles/search", (SearchRequest request, BatchSearchService batch) =>
            batch.Start(request.ItemIds)
                ? Results.Accepted()
                : Results.Conflict(new { message = "A search is already running" }));

        api.MapPost("/subtitles/cancel", (BatchSearchService batch) =>
        {
            batch.Cancel();
            return Results.NoContent();
        });

        // Lets the UI resync after an SSE reconnect (e.g. missed batch-finished event).
        api.MapGet("/subtitles/status", (BatchSearchService batch) =>
            Results.Ok(new { running = batch.IsRunning }));

        api.MapGet("/subtitles/candidates", async (
            string itemId, string language, LibraryService library, SubtitleSearchService search,
            MediaDetectionService detection, CancellationToken ct) =>
        {
            var item = library.Get(itemId);
            if (item is null)
                return Results.NotFound();
            await detection.EnsureAsync([item], ct);
            var report = await search.SearchAsync(item, language, ct);
            return Results.Ok(new { report.Candidates, report.Sources });
        });

        api.MapPost("/subtitles/download", async (
            DownloadRequest request, LibraryService library, SubtitleSearchService search,
            SettingsService settings, EventBus events, CancellationToken ct) =>
        {
            var item = library.Get(request.ItemId);
            if (item is null)
                return Results.NotFound();
            var outcome = await search.DownloadAsync(item, request.Candidate, ct);
            library.RefreshSubtitleStatus(settings.Current.Languages);
            events.Publish("library-changed");
            return Results.Ok(outcome);
        });

        // ---- Providers (status, quotas, login) --------------------------------
        api.MapGet("/providers/status", (
            IEnumerable<ISubtitleProvider> providers, SettingsService settings, ProviderHealth health) =>
        {
            var config = settings.Current;
            var now = DateTimeOffset.UtcNow;
            return Results.Ok(providers.Select(p => new
            {
                name = p.Name,
                configured = p.IsConfigured(config),
                cooldownUntil = health.CooldownUntil(p.Name),
                quota = health.Quota(p.Name) is { } q
                    ? new { q.Remaining, q.ResetAt, exhausted = q.Exhausted(now) }
                    : null,
                // OpenSubtitles only: whether downloads go through an account, and if the login worked.
                account = p is OpenSubtitlesProvider os
                    ? new
                    {
                        hasCredentials = OpenSubtitlesProvider.HasCredentials(config),
                        login = os.LastLogin,
                    }
                    : null,
            }));
        });

        api.MapPost("/providers/opensubtitles/login", async (
            IEnumerable<ISubtitleProvider> providers, SettingsService settings, CancellationToken ct) =>
        {
            var provider = providers.OfType<OpenSubtitlesProvider>().FirstOrDefault();
            if (provider is null)
                return Results.NotFound();
            return Results.Ok(await provider.TestLoginAsync(settings.Current, ct));
        });

        // ---- Updates ---------------------------------------------------------
        api.MapGet("/update/status", (UpdateService updates) => Results.Ok(updates.Status));

        api.MapPost("/update/check", async (UpdateService updates) =>
        {
            await updates.CheckAsync();
            return Results.Ok(updates.Status);
        });

        api.MapPost("/update/install", (UpdateService updates) =>
            updates.Install()
                ? Results.NoContent()
                : Results.Conflict(new { message = "No downloaded update to install" }));

        // ---- Settings ------------------------------------------------------
        api.MapGet("/settings", (SettingsService settings) => Results.Ok(settings.Current));

        api.MapPut("/settings", (AppSettings updated, SettingsService settings, LibraryService library, EventBus events) =>
        {
            settings.Save(updated);
            library.RefreshSubtitleStatus(settings.Current.Languages);
            events.Publish("settings-changed");
            events.Publish("library-changed");
            return Results.Ok(settings.Current);
        });

        api.MapPost("/tmdb/test", async (TmdbService tmdb, CancellationToken ct) =>
        {
            var result = await tmdb.TestKeyAsync(ct);
            return Results.Ok(new { result.Ok, result.Message });
        });

        // ---- Rename --------------------------------------------------------
        api.MapGet("/rename/shows", async (string q, ShowMetadataService metadata, CancellationToken ct) =>
            Results.Ok(await metadata.SearchShowsAsync(q, ct)));

        api.MapGet("/rename/movies", async (string q, TmdbService tmdb, CancellationToken ct) =>
            !tmdb.IsConfigured
                ? Results.BadRequest(new { message = "Movie search needs an enabled TMDB API key" })
                : Results.Ok(await tmdb.SearchMoviesAsync(q, ct: ct)));

        // TV proposals use the same show detection as subtitle search; movies use their TMDB match.
        api.MapPost("/rename/proposals", async (
            ProposalsRequest request, LibraryService library, MediaDetectionService detection,
            RenameService rename, SettingsService settings, MovieDetectionService movies, CancellationToken ct) =>
        {
            var items = request.ItemIds is { Count: > 0 }
                ? request.ItemIds.Select(library.Get).OfType<MediaItem>().ToList()
                : library.GetAll();
            await detection.EnsureAsync(items, ct);

            var proposals = new List<RenameProposal>();
            var matchedMovies = new List<(MediaItem Item, TmdbMovie Movie)>();
            foreach (var item in items.Where(i => !i.Parsed.IsEpisode))
            {
                if (!MediaNameReader.IsUsable(item.Parsed))
                {
                    proposals.Add(new RenameProposal(item.Id, item.FileName, item.FileName, "Not recognised — identify it"));
                    continue;
                }
                if (!movies.IsConfigured)
                {
                    proposals.Add(new RenameProposal(item.Id, item.FileName, item.FileName, "Movie renaming needs a TMDB key"));
                    continue;
                }

                var movieDetection = item.Movie;
                if (movieDetection?.Status == DetectionStatus.Resolved && movieDetection.Movie is { } movie)
                {
                    matchedMovies.Add((item, movie));
                    continue;
                }

                var problem = movieDetection?.Status switch
                {
                    DetectionStatus.Ambiguous => "Several movies match — pick one",
                    DetectionStatus.NotFound => "Movie not found on TMDB — search for it",
                    _ => "Movie not detected yet",
                };
                proposals.Add(new RenameProposal(item.Id, item.FileName, item.FileName, problem));
            }
            proposals.AddRange(rename.BuildMovieProposals(matchedMovies, settings.Current.MovieRenameTemplate));

            foreach (var group in items.Where(i => i.Parsed.IsEpisode)
                         .GroupBy(i => i.Detection?.Show is { } s ? ShowDetectionService.Key(s.Show) : ""))
            {
                var show = group.First().Detection?.Show;
                if (show is null)
                {
                    proposals.AddRange(group.Select(i => new RenameProposal(i.Id, i.FileName, i.FileName,
                        !i.Parsed.IsEpisode ? (i.IsUnidentified ? "Not recognised — identify it" : "Not a TV episode")
                        : i.Detection is null ? "Show not detected yet"
                        : i.Detection.Status == DetectionStatus.Ambiguous ? "Several shows match — pick one"
                        : "Show not found — pick it")));
                    continue;
                }
                proposals.AddRange(rename.BuildProposals(
                    group.ToList(), show.Show.Name, show.Episodes, settings.Current.RenameTemplate, show.Aliases));
            }
            var order = items.Select((i, index) => (i.Id, index)).ToDictionary(p => p.Id, p => p.index);
            return Results.Ok(proposals.OrderBy(p => order[p.ItemId]).ToList());
        });

        api.MapPost("/rename/apply", (
            ApplyRenameRequest request, RenameService rename, LibraryService library,
            SettingsService settings, MediaDetectionService detection, EventBus events) =>
        {
            var outcomes = rename.Apply(request.Proposals ?? []);
            library.RefreshSubtitleStatus(settings.Current.Languages);
            events.Publish("library-changed");
            // Renamed files parse differently now (explicit season/episode) — refresh their guesses.
            detection.Queue(outcomes.Where(o => o.Renamed).Select(o => library.Get(o.ItemId)).OfType<MediaItem>());
            return Results.Ok(outcomes);
        });

        // ---- Events (SSE) ----------------------------------------------------
        api.MapGet("/events", async (HttpContext context, EventBus events) =>
        {
            context.Response.Headers.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = "no-cache";
            var (id, reader) = events.Subscribe();
            try
            {
                await context.Response.WriteAsync("retry: 2000\n\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);

                // Keep a single WaitToReadAsync alive across heartbeats — spawning a new
                // one per iteration would pile up abandoned waiters on the channel.
                var readTask = reader.WaitToReadAsync(context.RequestAborted).AsTask();
                while (!context.RequestAborted.IsCancellationRequested)
                {
                    var completed = await Task.WhenAny(readTask, Task.Delay(15000, context.RequestAborted));
                    if (completed == readTask)
                    {
                        if (!await readTask)
                            break;
                        while (reader.TryRead(out var message))
                            await context.Response.WriteAsync($"data: {message}\n\n", context.RequestAborted);
                        readTask = reader.WaitToReadAsync(context.RequestAborted).AsTask();
                    }
                    else
                    {
                        await context.Response.WriteAsync(": ping\n\n", context.RequestAborted);
                    }
                    await context.Response.Body.FlushAsync(context.RequestAborted);
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected.
            }
            finally
            {
                events.Unsubscribe(id);
            }
        });
    }

    /// <summary>Items as the UI sees them, each with the group (show / movie series) it belongs to.</summary>
    private static IEnumerable<object> ToDtos(LibraryService library, IReadOnlyList<MediaItem>? subset = null)
    {
        var all = library.GetAll();
        var places = new Dictionary<string, (MediaGroup Group, string? Block)>();
        foreach (var group in MediaGrouper.Group(all))
        {
            foreach (var item in group.Items)
                places[item.Id] = (group, null);
            foreach (var block in group.Blocks)
                foreach (var item in block.Items)
                    places[item.Id] = (group, block.Key);
        }
        // Grouped order: the files of a show sit together, whatever order they were added in.
        var ordered = subset ?? places.Values.Select(p => p.Group).Distinct()
            .SelectMany(g => g.Blocks.Count > 0 ? g.Blocks.SelectMany(b => b.Items) : g.Items).ToList();
        return ordered.Select(i => ToDto(i, places[i.Id].Group, places[i.Id].Block)).ToList();
    }

    private static object ToDto(MediaItem item, MediaGroup group, string? block) => new
    {
        id = item.Id,
        group = new
        {
            key = group.Key,
            kind = char.ToLowerInvariant(group.Kind.ToString()[0]) + group.Kind.ToString()[1..],
            name = group.Name,
            block,
            folder = Path.GetFileName(Path.GetDirectoryName(item.Path) ?? ""),
        },
        fileName = item.FileName,
        path = item.Path,
        sizeBytes = item.SizeBytes,
        parsed = new
        {
            title = item.Parsed.Title,
            season = item.Parsed.Season,
            episode = item.Parsed.Episode,
            endEpisode = item.Parsed.EndEpisode,
            absoluteEpisode = item.Parsed.AbsoluteEpisode,
            year = item.Parsed.Year,
            releaseGroup = item.Parsed.ReleaseGroup,
            seasonHint = item.Parsed.SeasonHint,
            finalSeasonHint = item.Parsed.FinalSeasonHint,
            isEpisode = item.Parsed.IsEpisode,
        },
        // Season/episode as the search and rename features will use them.
        effective = new { season = item.Effective.Season, episode = item.Effective.Episode, endEpisode = item.Effective.EndEpisode },
        guess = item.Guess is { } g ? new { g.Season, g.Episode, confidence = g.Confidence.ToString().ToLowerInvariant(), g.Reason } : null,
        seasonOverride = item.SeasonOverride,
        // Where the name came from when it isn't simply the filename, and whether anything usable was found.
        nameSource = char.ToLowerInvariant(item.NameSource.ToString()[0]) + item.NameSource.ToString()[1..],
        sourceName = item.SourceName,
        unidentified = item.IsUnidentified,
        detection = item.Detection is { } d ? new
        {
            d.Title,
            status = d.Status switch
            {
                DetectionStatus.Resolved => "resolved",
                DetectionStatus.Ambiguous => "ambiguous",
                _ => "notFound",
            },
            d.ChosenByUser,
            show = d.Show is { } s ? ShowDto(s.Show) : null,
            seasons = d.Show?.Seasons ?? [],
            candidates = d.Candidates.Select(ShowDto),
        } : null,
        movie = item.Movie is { } m ? new
        {
            m.Title,
            status = m.Status switch
            {
                DetectionStatus.Resolved => "resolved",
                DetectionStatus.Ambiguous => "ambiguous",
                _ => "notFound",
            },
            m.ChosenByUser,
            movie = m.Movie,
            candidates = m.Candidates,
        } : null,
        subtitles = item.Subtitles,
    };

    private static TvShow ShowDto(TvShow show) => show;

    private static IEnumerable<EpisodeCoverage.LinkedFile> LinkedFiles(IEnumerable<MediaItem> items) =>
        items
            .Where(i => i.Effective is { Season: not null, Episode: not null })
            .Select(i => new EpisodeCoverage.LinkedFile(
                i.Effective.Season!.Value, i.Effective.Episode!.Value, i.Effective.EndEpisode, i.FileName));

    public sealed record AddPathsRequest(List<string>? Paths);
    public sealed record BrowseRequest(string Mode);
    public sealed record RevealRequest(string ItemId);
    public sealed record OpenUrlRequest(string Url);
    public sealed record SearchRequest(List<string>? ItemIds);
    public sealed record DownloadRequest(string ItemId, SubtitleCandidate Candidate);
    public sealed record ProposalsRequest(List<string>? ItemIds);
    public sealed record ChooseShowRequest(string Title, TvShow? Show);
    public sealed record ChooseMovieRequest(string Title, TmdbMovie? Movie);
    public sealed record IdentifyRequest(string? ItemId, TvShow? Show, int? Season, int? Episode);
    public sealed record SetSeasonRequest(List<string>? ItemIds, int? Season);
    public sealed record ApplyRenameRequest(List<RenameProposal>? Proposals);
}

/// <summary>Guards Electron API calls so the app also runs as a plain web app during development.</summary>
public static class ElectronBridge
{
    public static bool IsActive
    {
        get
        {
            try { return HybridSupport.IsElectronActive; }
            catch (Exception) { return false; }
        }
    }
}
