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
        var known = VolumeStore.ListVolumes(connection).ToDictionary(volume => volume.VolumeId);
        var volumes = new List<KeptVolume>();
        var numbers = new Dictionary<Guid, int>();
        var photos = new List<KeptPhoto>();
        using (var marked = connection.Command(
            """
            SELECT PhotoId, VolumeId, RelativePath, ContentHash FROM MarkedPhotos
            WHERE PhotoId IN (SELECT PhotoId FROM AlbumPhotos) OR PhotoId IN (SELECT PhotoId FROM PhotoTags)
            ORDER BY PhotoId;
            """))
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
        using (var list = connection.Command("SELECT AlbumId, Name, CreatedUtc FROM Albums ORDER BY AlbumId;"))
        {
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                albums.Add(new KeptAlbum(reader.GetString(1), SqlExtensions.ParseDbTime(reader.GetString(2)), Members(connection, "AlbumPhotos", "AlbumId", reader.GetInt64(0))));
            }
        }

        var tags = new List<KeptTag>();
        using (var list = connection.Command("SELECT TagId, Name FROM Tags ORDER BY TagId;"))
        {
            using var reader = list.ExecuteReader();
            while (reader.Read())
            {
                tags.Add(new KeptTag(reader.GetString(1), Members(connection, "PhotoTags", "TagId", reader.GetInt64(0))));
            }
        }

        return new KeepFile(KeepFile.FormatName, KeepFile.CurrentVersion, now, volumes, photos, albums, tags);
    }

    private static List<long> Members(SqliteConnection connection, string table, string column, long id)
    {
        using var command = connection.Command($"SELECT PhotoId FROM {table} WHERE {column} = @id ORDER BY PhotoId;");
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

        if (file.Photos.Count > KeepFile.MaxPhotos || file.Albums.Count > KeepFile.MaxNames || file.Tags.Count > KeepFile.MaxNames || file.Volumes.Count > KeepFile.MaxNames)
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
        var drives = Drives(connection, transaction, file.Volumes);
        var labels = file.Volumes.ToDictionary(volume => volume.Volume, volume => volume.Label);

        // Each photo of the file to a marked photo of the catalog, or to nothing.
        var marks = new Dictionary<long, long>();
        var names = new Dictionary<long, string>();
        var notFound = new List<string>();
        var lost = 0;
        using var finder = new Finder(connection, transaction);
        foreach (var photo in file.Photos.Where(photo => wanted.Contains(photo.Photo)))
        {
            var name = labels[photo.Volume].Length == 0 ? photo.Path : $"{labels[photo.Volume]}: {photo.Path}";
            if (finder.Mark(photo, drives.GetValueOrDefault(photo.Volume)) is { } mark)
            {
                marks[photo.Photo] = mark;
                names[mark] = name;
            }
            else
            {
                lost++;
                if (notFound.Count < KeepImportResult.MaxNamed)
                {
                    notFound.Add(name);
                }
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

        foreach (var kept in file.Tags)
        {
            // A tag is there while it is on a photo, so one whose photos were all left out is not made.
            long[] on = [.. kept.Photos.Where(marks.ContainsKey).Select(id => marks[id]).Distinct()];
            if (on.Length == 0)
            {
                continue;
            }

            var (made, put) = TagStore.AddMarked(connection, transaction, TagEndpoints.Clean(kept.Name)!, on);
            (tagsMade, tagsThere, added) = (tagsMade + (made ? 1 : 0), tagsThere + (made ? 0 : 1), added + put);
        }

        // Those that wait are looked for at once: a photo edited since, or one whose content was read after it was looked for above.
        MarkedPhotoStore.Reattach(connection, transaction);
        var waiting = new List<string>();
        var apart = 0;
        using (var detached = connection.Command("SELECT PhotoId FROM MarkedPhotos WHERE AssetId IS NULL ORDER BY PhotoId;", transaction))
        {
            using var reader = detached.ExecuteReader();
            while (reader.Read())
            {
                if (names.TryGetValue(reader.GetInt64(0), out var name))
                {
                    apart++;
                    if (waiting.Count < KeepImportResult.MaxNamed)
                    {
                        waiting.Add(name);
                    }
                }
            }
        }

        return new KeepImportResult(
            albumsMade, albumsThere, tagsMade, tagsThere,
            wanted.Count, names.Count - apart, apart, lost, added, waiting, notFound);
    }

    /// <summary>
    /// Which drive of this catalog each drive of the file is. The catalog gives a drive an id
    /// of its own, so a catalog made anew knows the same drive by another: it is then told by
    /// its volume path on this machine, or by its serial number with its name and size.
    /// </summary>
    private static Dictionary<int, Guid> Drives(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<KeptVolume> kept)
    {
        var known = VolumeStore.ListVolumes(connection, transaction);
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

    /// <summary>Finds, for a photo of a file, its marked photo in the catalog, making one when there is none.</summary>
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
                SELECT a.AssetId, a.ContentHash,
                       EXISTS (SELECT 1 FROM MarkedPhotos m WHERE m.AssetId = a.AssetId)
                FROM Assets a WHERE a.VolumeId = @volume AND a.RelativePath = @path;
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
                // The lowest id of those in one place with one content, as asking for one gave it.
                _waiting[(reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : Convert.ToHexStringLower(reader.GetFieldValue<byte[]>(3)))] = reader.GetInt64(0);
            }
        }

        /// <returns>The marked photo, or null: the photo is nowhere here and its drive is not one this catalog knows.</returns>
        public long? Mark(KeptPhoto photo, Guid drive)
        {
            var hash = photo.Hash is null ? null : Convert.FromHexString(photo.Hash);
            foreach (var command in new[] { _there, _same, _wait })
            {
                command.Parameters["@volume"].Value = drive == Guid.Empty ? DBNull.Value : drive.ToDbText();
                command.Parameters["@path"].Value = photo.Path;
                command.Parameters["@hash"].Value = (object?)hash ?? DBNull.Value;
            }

            // In the same place, holding what it held; or never read when the file was written,
            // so the place is all there is to go by; or marked already, which is the catalog
            // having followed this photo through whatever was done to it since.
            long? edited = null;
            if (drive != Guid.Empty)
            {
                using var reader = _there.ExecuteReader();
                if (reader.Read())
                {
                    if (hash is null || reader.GetInt64(2) != 0 || (!reader.IsDBNull(1) && reader.GetFieldValue<byte[]>(1).AsSpan().SequenceEqual(hash)))
                    {
                        return Taken(reader.GetInt64(0));
                    }

                    // Other content in its place: edited since, unless what it held turns up
                    // elsewhere (renamed, and another file given its name). That can only be
                    // told once every file of the drive has been read (MarkedPhotoStore.Reattach).
                    edited = !reader.IsDBNull(1) && !Reading(drive) ? reader.GetInt64(0) : null;
                }
            }

            // The same content anywhere: moved, or on a drive this catalog knows by another id. One photo of the file each.
            if (hash is not null)
            {
                long? found = null;
                using (var reader = _same.ExecuteReader())
                {
                    while (found is null && reader.Read())
                    {
                        found = _taken.Contains(reader.GetInt64(0)) ? null : reader.GetInt64(0);
                    }
                }

                if (found is { } asset)
                {
                    return Taken(asset);
                }
            }

            if (edited is { } inPlace && !_taken.Contains(inPlace))
            {
                return Taken(inPlace);
            }

            if (drive == Guid.Empty)
            {
                return null;
            }

            // Not here now: it waits where it was, once however often the file is read.
            var place = (drive.ToDbText(), photo.Path, hash is null ? null : Convert.ToHexStringLower(hash));
            if (!_waiting.TryGetValue(place, out var waits))
            {
                _waiting[place] = waits = (long)_wait.ExecuteScalar()!;
            }

            return waits;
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

        private long? Taken(long assetId)
        {
            _taken.Add(assetId);
            return MarkedPhotoStore.Mark(_connection, _transaction, assetId);
        }

        public void Dispose()
        {
            _there.Dispose();
            _same.Dispose();
            _wait.Dispose();
        }
    }
}
