using System.Globalization;
using Microsoft.Data.Sqlite;
using NeonSift.Contracts;
using NeonSift.Engine.Api;
using NeonSift.Engine.Volumes;

namespace NeonSift.Engine.Data;

/// <summary>
/// Albums and tags as a file, and read back in (F2.14, #174). The file names a photo by its
/// drive, its path and its content, as a marked photo does (<see cref="MarkedPhotoStore"/>),
/// and reading it in makes marked photos: one for a photo that is here, and one that waits
/// for a photo that is not here yet, which the next scan then finds as it finds any marked
/// photo whose folder was removed and added again. Nothing here reads or writes a file: the
/// app does that, where the person says.
/// </summary>
internal static class KeepStore
{
    /// <summary>Everything a person made, as it is now.</summary>
    public static KeepFile Export(SqliteConnection connection, DateTimeOffset now)
    {
        // One read transaction, so that every part is of the same moment: a photo put in an
        // album while the file is gathered is in all of it or in none of it.
        using var transaction = connection.BeginTransaction(deferred: true);
        var known = VolumeStore.ListVolumes(connection, transaction).ToDictionary(volume => volume.VolumeId);
        var volumes = new List<KeptVolume>();
        var numbers = new Dictionary<Guid, int>();
        var photos = new List<KeptPhoto>();
        using (var marked = connection.Command(
            """
            SELECT PhotoId, VolumeId, RelativePath, ContentHash FROM MarkedPhotos
            WHERE PhotoId IN (SELECT PhotoId FROM AlbumPhotos) OR PhotoId IN (SELECT PhotoId FROM PhotoTags)
            ORDER BY PhotoId;
            """, transaction))
        {
            using var reader = marked.ExecuteReader();
            while (reader.Read())
            {
                var volumeId = Guid.Parse(reader.GetString(1));
                if (!numbers.TryGetValue(volumeId, out var number))
                {
                    numbers[volumeId] = number = numbers.Count + 1;
                    var volume = known.GetValueOrDefault(volumeId);
                    volumes.Add(new KeptVolume(number, volume?.Label ?? "", volume?.SerialNumber, volume?.TotalSizeBytes, volume?.VolumeGuidPath, volumeId));
                }

                photos.Add(new KeptPhoto(
                    reader.GetInt64(0), number, reader.GetString(2),
                    reader.IsDBNull(3) ? null : Convert.ToHexStringLower(reader.GetFieldValue<byte[]>(3))));
            }
        }

        var albums = new List<KeptAlbum>();
        using (var list = connection.Command("SELECT AlbumId, Name, CreatedUtc FROM Albums ORDER BY AlbumId;", transaction))
        {
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                albums.Add(new KeptAlbum(reader.GetString(1), SqlExtensions.ParseDbTime(reader.GetString(2)), Members(connection, transaction, "AlbumPhotos", "AlbumId", reader.GetInt64(0))));
            }
        }

        var tags = new List<KeptTag>();
        using (var list = connection.Command("SELECT TagId, Name FROM Tags ORDER BY TagId;", transaction))
        {
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                tags.Add(new KeptTag(reader.GetString(1), Members(connection, transaction, "PhotoTags", "TagId", reader.GetInt64(0))));
            }
        }

        return new KeepFile(KeepFile.FormatName, KeepFile.CurrentVersion, now, volumes, photos, albums, tags);
    }

    private static List<long> Members(SqliteConnection connection, SqliteTransaction transaction, string table, string column, long id)
    {
        using var command = connection.Command($"SELECT PhotoId FROM {table} WHERE {column} = @id ORDER BY PhotoId;", transaction);
        using var reader = command.With("@id", id).ExecuteReader();
        var photos = new List<long>();
        while (reader.Read())
        {
            photos.Add(reader.GetInt64(0));
        }

        return photos;
    }

    /// <summary>Why a file cannot be read in, as a sentence for a person; null when it can. Nothing is read in from a file with something wrong in it.</summary>
    public static string? Problem(KeepFile? file)
    {
        if (file is null || !string.Equals(file.Format, KeepFile.FormatName, StringComparison.Ordinal))
        {
            return "This is not a file of albums and tags that NeonSift wrote.";
        }

        if (file.Version > KeepFile.CurrentVersion)
        {
            return "This file was written by a newer NeonSift than this one. Update NeonSift to read it.";
        }

        if (file.Version < 1 || file.Volumes is null || file.Photos is null || file.Albums is null || file.Tags is null)
        {
            return "The file is not complete: a part of it is missing.";
        }

        if (TooMuch(file))
        {
            return string.Create(CultureInfo.InvariantCulture, $"The file names more than NeonSift reads at once: at most {KeepFile.MaxPhotos:N0} photos, and {KeepFile.MaxNames:N0} albums and as many tags.");
        }

        if (file.Volumes.Any(volume => volume is null || volume.Label is null) || file.Volumes.Select(volume => volume.Volume).Distinct().Count() != file.Volumes.Count)
        {
            return "The file's list of drives is damaged.";
        }

        var volumes = file.Volumes.Select(volume => volume.Volume).ToHashSet();
        var photos = new HashSet<long>();
        foreach (var photo in file.Photos)
        {
            if (photo is null || string.IsNullOrEmpty(photo.Path) || photo.Path.Length > 32_767 || photo.Path.Contains('\0', StringComparison.Ordinal)
                || !volumes.Contains(photo.Volume) || !photos.Add(photo.Photo) || (photo.Hash is not null && !IsHash(photo.Hash)))
            {
                return "The file's list of photos is damaged.";
            }
        }

        foreach (var album in file.Albums)
        {
            if (album is null || album.Photos is null || album.Photos.Any(photo => !photos.Contains(photo)))
            {
                return "An album in the file is damaged.";
            }

            if (AlbumEndpoints.NameProblem(album.Name) is { } wrong)
            {
                return $"An album in the file has a name NeonSift does not take. {wrong}";
            }
        }

        foreach (var tag in file.Tags)
        {
            if (tag is null || tag.Photos is null || tag.Photos.Any(photo => !photos.Contains(photo)))
            {
                return "A tag in the file is damaged.";
            }

            if (TagEndpoints.NameProblem(tag.Name) is { } wrong)
            {
                return $"A tag in the file is a word NeonSift does not take. {wrong}";
            }
        }

        return null;
    }

    /// <summary>Whether a file holds more than is read in. Asked of a file before it is given out too, so that none is written that could not be read back.</summary>
    public static bool TooMuch(KeepFile file) =>
        file.Photos.Count > KeepFile.MaxPhotos || file.Albums.Count > KeepFile.MaxNames || file.Tags.Count > KeepFile.MaxNames || file.Volumes.Count > KeepFile.MaxNames;

    private static bool IsHash(string text) => text.Length == 32 && text.All(char.IsAsciiHexDigit);

    /// <summary>
    /// Reads a file in. Albums and tags are found by name, whatever the case, and made when
    /// there is none; nothing the library has is renamed, emptied or removed. A photo is the
    /// one in the same place with the same content; else one with the same content anywhere,
    /// the same drive first; else it waits, as a marked photo that has lost its file, for the
    /// scan that finds it. A photo on a drive this catalog does not know cannot wait and is
    /// left out, and named. Reading the same file again changes nothing more.
    /// </summary>
    /// <param name="file">A file <see cref="Problem"/> found nothing wrong with.</param>
    public static KeepImportResult Import(SqliteConnection connection, SqliteTransaction transaction, KeepFile file, DateTimeOffset now)
    {
        var wanted = file.Albums.SelectMany(album => album.Photos).Concat(file.Tags.SelectMany(tag => tag.Photos)).ToHashSet();
        var drives = Drives(VolumeStore.ListVolumes(connection, transaction), file.Volumes);
        var labels = file.Volumes.ToDictionary(volume => volume.Volume, volume => volume.Label);

        // Each photo of the file to a marked photo of the catalog, or to nothing.
        KeptPhoto[] sought = [.. file.Photos.Where(photo => wanted.Contains(photo.Photo))];
        Dictionary<long, long> marks;
        using (var finder = new Finder(connection, transaction))
        {
            marks = finder.Place(sought, drives);
        }

        string Name(KeptPhoto photo) => labels[photo.Volume].Length == 0 ? photo.Path : $"{labels[photo.Volume]}: {photo.Path}";
        var notFound = new List<string>();
        var lost = 0;
        foreach (var photo in sought.Where(photo => !marks.ContainsKey(photo.Photo)))
        {
            lost++;
            if (notFound.Count < KeepImportResult.MaxNamed)
            {
                notFound.Add(Name(photo));
            }
        }

        var (albumsMade, albumsThere, tagsMade, tagsThere, added) = (0, 0, 0, 0, 0);
        using (var put = connection.Command("INSERT INTO AlbumPhotos (AlbumId, PhotoId, AddedUtc) VALUES (@album, @photo, @now) ON CONFLICT DO NOTHING;", transaction))
        {
            put.With("@now", now.ToDbText());
            var album = put.Parameters.Add("@album", SqliteType.Integer);
            var photo = put.Parameters.Add("@photo", SqliteType.Integer);
            var seen = new HashSet<long>();
            foreach (var kept in file.Albums)
            {
                var name = AlbumEndpoints.Clean(kept.Name)!;
                var albumId = AlbumStore.Named(connection, transaction, name);
                if (albumId is null)
                {
                    albumId = AlbumStore.Create(connection, transaction, name, kept.CreatedUtc)!.Value;
                    albumsMade++;
                    seen.Add(albumId.Value);
                }
                else if (seen.Add(albumId.Value))
                {
                    albumsThere++;      // an album named twice in the file is one album
                }

                album.Value = albumId.Value;
                foreach (var mark in kept.Photos.Where(marks.ContainsKey).Select(id => marks[id]).Distinct())
                {
                    photo.Value = mark;
                    added += put.ExecuteNonQuery();
                }
            }
        }

        var tagged = new HashSet<long>();
        foreach (var kept in file.Tags)
        {
            // A tag is there while it is on a photo, so one whose photos were all left out is not made.
            long[] on = [.. kept.Photos.Where(marks.ContainsKey).Select(id => marks[id]).Distinct()];
            if (on.Length == 0)
            {
                continue;
            }

            var (tag, made, put) = TagStore.AddMarked(connection, transaction, TagEndpoints.Clean(kept.Name)!, on);
            added += put;
            if (tagged.Add(tag))
            {
                (tagsMade, tagsThere) = (tagsMade + (made ? 1 : 0), tagsThere + (made ? 0 : 1));        // a tag named twice in the file is one tag
            }
        }

        // Those that wait are looked for at once: a photo edited since, or one whose content was read after it was looked for above.
        MarkedPhotoStore.Reattach(connection, transaction);

        // A file may name the JPEG of a pair alone: its RAW is in the album with it, as when it is added by hand.
        PairStore.Share(connection, transaction);
        var detached = new HashSet<long>();
        using (var list = connection.Command("SELECT PhotoId FROM MarkedPhotos WHERE AssetId IS NULL;", transaction))
        {
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                detached.Add(reader.GetInt64(0));
            }
        }

        // Counted by the photos of the file, each once: found, waiting and left out add up to all of them.
        var waiting = new List<string>();
        var apart = 0;
        foreach (var photo in sought.Where(photo => marks.TryGetValue(photo.Photo, out var mark) && detached.Contains(mark)))
        {
            apart++;
            if (waiting.Count < KeepImportResult.MaxNamed)
            {
                waiting.Add(Name(photo));
            }
        }

        return new KeepImportResult(
            albumsMade, albumsThere, tagsMade, tagsThere,
            sought.Length, marks.Count - apart, apart, lost, added, waiting, notFound);
    }

    /// <summary>
    /// Which drive of this catalog each drive of the file is. The catalog gives a drive an id
    /// of its own, so a catalog made anew knows the same drive by another: it is then told by
    /// its volume path on this machine, or by its serial number with its name and size.
    /// </summary>
    internal static Dictionary<int, Guid> Drives(IReadOnlyList<VolumeRecord> known, IReadOnlyList<KeptVolume> kept)
    {
        var drives = new Dictionary<int, Guid>();
        foreach (var volume in kept)
        {
            var match = known.FirstOrDefault(one => volume.Id == one.VolumeId)
                ?? known.FirstOrDefault(one => volume.GuidPath is not null && string.Equals(volume.GuidPath, one.VolumeGuidPath, StringComparison.OrdinalIgnoreCase))
                ?? Only(known.Where(one => volume.Serial is not null && volume.Serial == one.SerialNumber
                    && string.Equals(volume.Label, one.Label, StringComparison.Ordinal) && (volume.SizeBytes is null || one.TotalSizeBytes is null || volume.SizeBytes == one.TotalSizeBytes)));
            if (match is not null)
            {
                drives[volume.Volume] = match.VolumeId;
            }
        }

        return drives;

        static VolumeRecord? Only(IEnumerable<VolumeRecord> some) => some.Take(2).ToList() is [var one] ? one : null;
    }

    /// <summary>
    /// Finds, for each photo of a file, its marked photo in the catalog, making one when there
    /// is none. In passes, each finished for every photo before the next begins, as
    /// <see cref="MarkedPhotoStore.Reattach"/> does, so that the order of the file does not
    /// matter and a copy still in its place is never given to a copy that was moved. An asset
    /// is one photo of the file at most.
    /// </summary>
    private sealed class Finder : IDisposable
    {
        private readonly SqliteConnection _connection;
        private readonly SqliteTransaction _transaction;
        private readonly SqliteCommand _there;
        private readonly SqliteCommand _same;
        private readonly SqliteCommand _wait;
        private readonly HashSet<long> _taken = [];

        // Asked once and kept, where asking for each photo of a large file took minutes: which
        // drives have a file still to be read, and the marked photos that wait, by place and content.
        private readonly Dictionary<Guid, bool> _reading = [];
        private readonly Dictionary<(string Volume, string Path, string? Hash), long> _waiting = [];

        public Finder(SqliteConnection connection, SqliteTransaction transaction)
        {
            (_connection, _transaction) = (connection, transaction);
            _there = connection.Command(
                """
                SELECT a.AssetId, a.ContentHash, m.ContentHash, m.PhotoId IS NOT NULL
                FROM Assets a LEFT JOIN MarkedPhotos m ON m.AssetId = a.AssetId
                WHERE a.VolumeId = @volume AND a.RelativePath = @path;
                """, transaction);
            _same = connection.Command("SELECT AssetId FROM Assets WHERE ContentHash = @hash AND IsMissing = 0 ORDER BY VolumeId <> @volume, AssetId;", transaction);
            _wait = connection.Command("INSERT INTO MarkedPhotos (AssetId, VolumeId, RelativePath, ContentHash) VALUES (NULL, @volume, @path, @hash) RETURNING PhotoId;", transaction);
            foreach (var command in new[] { _there, _same, _wait })
            {
                command.Parameters.Add("@volume", SqliteType.Text);
                command.Parameters.Add("@path", SqliteType.Text);
                command.Parameters.Add("@hash", SqliteType.Blob);
            }

            using var waits = connection.Command("SELECT PhotoId, VolumeId, RelativePath, ContentHash FROM MarkedPhotos WHERE AssetId IS NULL ORDER BY PhotoId DESC;", transaction);
            using var reader = waits.ExecuteReader();
            while (reader.Read())
            {
                // The lowest id of those in one place with one content.
                _waiting[(reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : Convert.ToHexStringLower(reader.GetFieldValue<byte[]>(3)))] = reader.GetInt64(0);
            }
        }

        /// <returns>The marked photo of each photo of the file that has one now. A photo that is not in it is nowhere here, and its drive is not one this catalog knows.</returns>
        public Dictionary<long, long> Place(IEnumerable<KeptPhoto> photos, Dictionary<int, Guid> drives)
        {
            var marks = new Dictionary<long, long>();

            // 1. In the same place, holding what it held; or never read when the file was
            //    written, so the place is all there is to go by.
            var moved = new List<Sought>();
            foreach (var photo in photos)
            {
                var sought = new Sought(photo, drives.GetValueOrDefault(photo.Volume), photo.Hash is null ? null : Convert.FromHexString(photo.Hash));
                if (sought.Drive != Guid.Empty)
                {
                    Ask(_there, sought);
                    using var reader = _there.ExecuteReader();
                    if (reader.Read())
                    {
                        var asset = reader.GetInt64(0);
                        var marked = reader.GetInt64(3) != 0;

                        // What it holds: as read; or, for a file changed and not read again yet, what its marked photo last knew.
                        var holds = !reader.IsDBNull(1) ? reader.GetFieldValue<byte[]>(1) : !reader.IsDBNull(2) ? reader.GetFieldValue<byte[]>(2) : null;
                        if ((sought.Hash is null || (holds is not null && holds.AsSpan().SequenceEqual(sought.Hash))) && _taken.Add(asset))
                        {
                            marks[photo.Photo] = MarkedPhotoStore.Mark(_connection, _transaction, asset)!.Value;
                            continue;
                        }

                        sought = sought with { InPlace = asset, Marked = marked, Read = !reader.IsDBNull(1) };
                    }
                }

                moved.Add(sought);
            }

            // 2. The same content anywhere, the same drive first: moved, or on a drive this
            //    catalog knows by another id.
            var gone = new List<Sought>();
            foreach (var sought in moved)
            {
                long? found = null;
                if (sought.Hash is not null)
                {
                    Ask(_same, sought);
                    using var reader = _same.ExecuteReader();
                    while (found is null && reader.Read())
                    {
                        found = _taken.Contains(reader.GetInt64(0)) ? null : reader.GetInt64(0);
                    }
                }

                if (found is { } asset)
                {
                    _taken.Add(asset);
                    marks[sought.Photo.Photo] = MarkedPhotoStore.Mark(_connection, _transaction, asset)!.Value;
                }
                else
                {
                    gone.Add(sought);
                }
            }

            // 3. The same place with other content, what it held being nowhere: edited since.
            //    A marked photo there is the catalog having followed it through the edit. One
            //    that is not marked is taken only once every file of the drive has been read,
            //    or a file renamed, with another given its name, would be taken for the wrong
            //    one. Else it waits where it was, once however often the file is read.
            foreach (var sought in gone)
            {
                if (sought.InPlace is { } asset && (sought.Marked || (sought.Read && !Reading(sought.Drive))) && _taken.Add(asset))
                {
                    marks[sought.Photo.Photo] = MarkedPhotoStore.Mark(_connection, _transaction, asset)!.Value;
                }
                else if (sought.Drive != Guid.Empty)
                {
                    var place = (sought.Drive.ToDbText(), sought.Photo.Path, sought.Hash is null ? null : Convert.ToHexStringLower(sought.Hash));
                    if (!_waiting.TryGetValue(place, out var waits))
                    {
                        Ask(_wait, sought);
                        _waiting[place] = waits = (long)_wait.ExecuteScalar()!;
                    }

                    marks[sought.Photo.Photo] = waits;
                }
            }

            return marks;
        }

        private static void Ask(SqliteCommand command, Sought sought)
        {
            command.Parameters["@volume"].Value = sought.Drive == Guid.Empty ? DBNull.Value : sought.Drive.ToDbText();
            command.Parameters["@path"].Value = sought.Photo.Path;
            command.Parameters["@hash"].Value = (object?)sought.Hash ?? DBNull.Value;
        }

        /// <summary>Whether a file on the drive is still to be read. Reading a file in changes that for no drive.</summary>
        private bool Reading(Guid drive)
        {
            if (!_reading.TryGetValue(drive, out var reading))
            {
                using var command = _connection.Command("SELECT EXISTS (SELECT 1 FROM Assets WHERE PipelineState = 0 AND IsMissing = 0 AND VolumeId = @volume);", _transaction);
                _reading[drive] = reading = (long)command.With("@volume", drive.ToDbText()).ExecuteScalar()! != 0;
            }

            return reading;
        }

        public void Dispose()
        {
            _there.Dispose();
            _same.Dispose();
            _wait.Dispose();
        }

        /// <summary>A photo of the file and what is known of it here: its drive, and the asset now in its place, if any.</summary>
        private sealed record Sought(KeptPhoto Photo, Guid Drive, byte[]? Hash, long? InPlace = null, bool Marked = false, bool Read = false);
    }
}
