using System.Text.RegularExpressions;

namespace Subtitall.Core;

/// <summary>In-memory list of linked video files, deduplicated by path.</summary>
public sealed class LibraryService
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, MediaItem> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MediaItem> _byId = new(StringComparer.Ordinal);
    private readonly List<MediaItem> _ordered = [];
    private int _nextId;
    private int _generation;

    /// <summary>Adds video files and/or folders (scanned recursively). Returns newly added items.</summary>
    public IReadOnlyList<MediaItem> AddPaths(IEnumerable<string> paths)
    {
        HashSet<string> knownPaths;
        int generation;
        lock (_lock)
        {
            knownPaths = _byPath.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            generation = _generation;
        }

        var candidates = ExpandToVideoFiles(paths)
            .Select(file =>
            {
                var fullPath = Path.GetFullPath(file.FullName);
                long size = 0;
                try { size = file.Length; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return (Path: fullPath, Size: size);
            })
            .Where(file => !knownPaths.Contains(file.Path)
                && !IsSampleFile(file.Path, file.Size)
                && !Reencode.EncodePlanner.IsPendingFile(file.Path))
            .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var readings = new MediaReading[candidates.Length];
        Parallel.For(0, candidates.Length, i => readings[i] = MediaNameReader.Read(candidates[i].Path));

        var added = new List<MediaItem>(candidates.Length);
        lock (_lock)
        {
            if (generation != _generation)
                return added;

            for (var i = 0; i < candidates.Length; i++)
            {
                var candidate = candidates[i];
                if (_byPath.ContainsKey(candidate.Path))
                    continue;

                var reading = readings[i];
                var id = (++_nextId).ToString();
                var item = new MediaItem
                {
                    Id = id,
                    Path = candidate.Path,
                    Parsed = reading.Parsed,
                    NameSource = reading.Source,
                    SourceName = reading.Name,
                    SizeBytes = candidate.Size,
                };
                _byPath[candidate.Path] = item;
                _byId[id] = item;
                _ordered.Add(item);
                added.Add(item);
            }
        }
        return added;
    }

    public IReadOnlyList<MediaItem> GetAll()
    {
        lock (_lock) return _ordered.ToList();
    }

    public MediaItem? Get(string id)
    {
        lock (_lock) return _byId.GetValueOrDefault(id);
    }

    public bool Remove(string id)
    {
        lock (_lock)
        {
            if (!_byId.Remove(id, out var item))
                return false;
            _ordered.Remove(item);
            _byPath.Remove(item.Path);
            return true;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _generation++;
            _ordered.Clear();
            _byPath.Clear();
            _byId.Clear();
        }
    }

    /// <summary>Updates an item's path after a rename, keeping dedupe consistent.</summary>
    public void UpdatePath(MediaItem item, string newPath)
    {
        lock (_lock)
        {
            _byPath.Remove(item.Path);
            item.Path = Path.GetFullPath(newPath);
            _byPath[item.Path] = item;
        }
        // The new name is read afresh; detection re-runs for it (see MediaDetectionService).
        Reread(item);
    }

    /// <summary>
    /// The file was replaced by a re-encoded copy: same video, possibly another extension and
    /// certainly another size. What the app knows about it (show, episode) still holds.
    /// </summary>
    public void Replace(MediaItem item, string newPath)
    {
        lock (_lock)
        {
            _byPath.Remove(item.Path);
            item.Path = Path.GetFullPath(newPath);
            _byPath[item.Path] = item;
        }
        try { item.SizeBytes = new FileInfo(item.Path).Length; } catch (IOException) { }
    }

    /// <summary>Reads the file again from scratch, dropping what the user or a lookup said it was.</summary>
    public void Reread(MediaItem item)
    {
        var reading = MediaNameReader.Read(item.Path);
        item.Parsed = reading.Parsed;
        item.NameSource = reading.Source;
        item.SourceName = reading.Name;
        item.HashLookupDone = false;
        item.Guess = null;
    }

    /// <summary>Records what a file is when that came from somewhere else than its name.</summary>
    public void Identify(MediaItem item, ParsedMedia parsed, NameSource source, string? sourceName)
    {
        item.Parsed = parsed;
        item.NameSource = source;
        item.SourceName = sourceName;
        item.Guess = null;
        item.Detection = null;
        item.SeasonOverride = null;
    }

    /// <summary>Re-checks which subtitle files exist on disk for the given languages.</summary>
    public void RefreshSubtitleStatus(IReadOnlyList<string> languages)
    {
        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        foreach (var folder in GetAll().GroupBy(item => Path.GetDirectoryName(item.Path) ?? "", comparer))
        {
            var subtitles = new HashSet<string>(comparer);
            try
            {
                foreach (var path in Directory.EnumerateFiles(folder.Key))
                    if (SubtitleNaming.SubtitleExtensions.Contains(Path.GetExtension(path), comparer))
                        subtitles.Add(Path.GetFileName(path));
            }
            catch (IOException) { subtitles.Clear(); }
            catch (UnauthorizedAccessException) { subtitles.Clear(); }

            foreach (var item in folder)
            {
                var status = new Dictionary<string, bool>();
                foreach (var lang in languages)
                    status[lang] = SubtitleNaming.HasSubtitle(item.Path, lang, subtitles);
                item.Subtitles = status;
            }
        }
    }

    private static IEnumerable<FileInfo> ExpandToVideoFiles(IEnumerable<string> paths)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
        };

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                // Materialize inside the try — the enumeration is lazy, so exceptions
                // surface at iteration time, not at EnumerateFiles().
                List<FileInfo> files;
                try
                {
                    files = new DirectoryInfo(path).EnumerateFiles("*", options)
                        .Where(file => FilenameParser.IsVideoFile(file.FullName))
                        .OrderBy(file => file.FullName, StringComparer.OrdinalIgnoreCase)
                        .ToList();
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }

                foreach (var file in files)
                    yield return file;
            }
            else if (File.Exists(path) && FilenameParser.IsVideoFile(path))
            {
                yield return new FileInfo(path);
            }
        }
    }

    // Scene "sample" clips are small teaser files shipped next to the real release.
    private static bool IsSampleFile(string path, long size) =>
        size < 100 * 1024 * 1024 &&
        Regex.IsMatch(Path.GetFileNameWithoutExtension(path), @"(^|[ ._\-])sample([ ._\-]|$)", RegexOptions.IgnoreCase);
}
