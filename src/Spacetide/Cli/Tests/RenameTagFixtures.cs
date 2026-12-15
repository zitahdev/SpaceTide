using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Spacetide.Core;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;

namespace Spacetide.Cli
{
    /// <summary>
    /// The Rename page's names from what files say of themselves (<see cref="FileTags"/>): photos with EXIF, songs
    /// with ID3 2 and 1 and FLAC comments, a film's header - written to a folder of their own, listed, read and given
    /// new names through the same plan the page makes; and what happens to a file that does not say.
    /// </summary>
    static class RenameTagFixtures
    {
        public static void Run(StringBuilder sb, string dir, Action<bool, string> check)
        {
            sb.AppendLine("-- rename: what files say of themselves --");
            Directory.CreateDirectory(dir);
            var latin = Encoding.GetEncoding(28591);

            // photos: two with EXIF, one (a screenshot) without
            File.WriteAllBytes(Path.Combine(dir, "IMG_0001.jpg"), RestoreFixtures.WithExif(SampleFiles.Picture(ImageFormat.Jpeg, 160), "Canon", "Canon EOS 5D", "2019:04:03 10:20:30"));
            File.WriteAllBytes(Path.Combine(dir, "IMG_0002.JPG"), RestoreFixtures.WithExif(SampleFiles.Picture(ImageFormat.Jpeg, 161), "Apple", "iPhone 13", "2022:12:24 20:15:00"));
            File.WriteAllBytes(Path.Combine(dir, "Screenshot.jpg"), SampleFiles.Picture(ImageFormat.Jpeg, 162));

            // a song with ID3 2.3: title in Latin-1, artist in UTF-16 with a character no name may have, album, track "3/12"
            var id3 = new MemoryStream();
            void Frame(string id, byte[] data)
            {
                id3.Write(Encoding.ASCII.GetBytes(id), 0, 4);
                id3.Write(new[] { (byte)(data.Length >> 24), (byte)(data.Length >> 16), (byte)(data.Length >> 8), (byte)data.Length, (byte)0, (byte)0 }, 0, 6);
                id3.Write(data, 0, data.Length);
            }
            byte[] Latin(string s) => new byte[] { 0 }.Concat(latin.GetBytes(s)).ToArray();
            Frame("TIT2", Latin("Café au lait"));
            Frame("TPE1", new byte[] { 1, 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("AC/DC")).ToArray());
            Frame("TALB", Latin("Live: at Donington"));
            Frame("TRCK", Latin("3/12"));
            var frames = id3.ToArray();
            File.WriteAllBytes(Path.Combine(dir, "track3.mp3"),
                new byte[] { (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, (byte)(frames.Length >> 7), (byte)(frames.Length & 0x7F) }.Concat(frames).Concat(SampleFiles.Mp3(163)).ToArray());
            // an old song: the tag of version 1.1 at the end only, with its track
            var v1 = new byte[128];
            Encoding.ASCII.GetBytes("TAG").CopyTo(v1, 0);
            Encoding.ASCII.GetBytes("Blue in Green").CopyTo(v1, 3);
            Encoding.ASCII.GetBytes("Miles Davis").CopyTo(v1, 33);
            Encoding.ASCII.GetBytes("Kind of Blue").CopyTo(v1, 63);
            v1[126] = 3;
            var plain = SampleFiles.Mp3(164);
            File.WriteAllBytes(Path.Combine(dir, "old.mp3"), plain.Take(plain.Length - 128).Concat(v1).ToArray());
            // FLAC: STREAMINFO, then the comments
            var c = new MemoryStream();
            void I32(int v) { for (int k = 0; k < 4; k++) c.WriteByte((byte)(v >> (8 * k))); }
            void Comment(string s) { var b = Encoding.UTF8.GetBytes(s); I32(b.Length); c.Write(b, 0, b.Length); }
            I32(3); c.Write(Encoding.ASCII.GetBytes("abc"), 0, 3); I32(4);
            Comment("ARTIST=Björk"); Comment("TITLE=Jóga"); Comment("ALBUM=Homogenic"); Comment("TRACKNUMBER=2");
            var comments = c.ToArray();
            File.WriteAllBytes(Path.Combine(dir, "joga.flac"), new byte[] { (byte)'f', (byte)'L', (byte)'a', (byte)'C', 0, 0, 0, 34 }.Concat(new byte[34])
                .Concat(new byte[] { 0x84, (byte)(comments.Length >> 16), (byte)(comments.Length >> 8), (byte)comments.Length }).Concat(comments).ToArray());
            // a film: when it was recorded (seconds from 1904, UTC), its movie box behind the film
            long secs = (long)(new DateTime(2022, 5, 6, 7, 8, 9, DateTimeKind.Utc) - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            byte[] Box(string type, byte[] body) => new[] { (byte)((body.Length + 8) >> 24), (byte)((body.Length + 8) >> 16), (byte)((body.Length + 8) >> 8), (byte)(body.Length + 8) }
                .Concat(Encoding.ASCII.GetBytes(type)).Concat(body).ToArray();
            var mvhd = new byte[100];
            mvhd[4] = (byte)(secs >> 24); mvhd[5] = (byte)(secs >> 16); mvhd[6] = (byte)(secs >> 8); mvhd[7] = (byte)secs;
            File.WriteAllBytes(Path.Combine(dir, "VID_1.mp4"), Box("ftyp", Encoding.ASCII.GetBytes("isom\0\0\0\0isom")).Concat(Box("mdat", new byte[5000])).Concat(Box("moov", Box("mvhd", mvhd))).ToArray());
            // and a file of a kind that keeps no notes
            File.WriteAllText(Path.Combine(dir, "notes.txt"), "nothing to say");

            string Local(int y, int mo, int d, int h, int mi, int s, string format) => new DateTime(y, mo, d, h, mi, s, DateTimeKind.Local).ToString(format, System.Globalization.CultureInfo.InvariantCulture);
            string FilmDay(string format) => new DateTime(2022, 5, 6, 7, 8, 9, DateTimeKind.Utc).ToLocalTime().ToString(format, System.Globalization.CultureInfo.InvariantCulture);

            // what each says, read straight from the disk
            FileTags Of(string name) => FileTags.Read(Path.Combine(dir, name));
            var photo = Of("IMG_0001.jpg");
            var song = Of("track3.mp3");
            var old = Of("old.mp3");
            var flac = Of("joga.flac");
            var film = Of("VID_1.mp4");
            check(photo.Camera == "Canon EOS 5D" && photo.Taken == new DateTime(2019, 4, 3, 10, 20, 30, DateTimeKind.Local).ToFileTimeUtc() && Of("IMG_0002.JPG").Camera == "iPhone 13" &&
                  ReferenceEquals(Of("Screenshot.jpg"), FileTags.None) && ReferenceEquals(Of("notes.txt"), FileTags.None) && ReferenceEquals(Of("not there.jpg"), FileTags.None),
                "rename: a photo says when it was taken and with what camera (EXIF); a screenshot, a text file and a file that is not there say nothing");
            check(song.Title == "Café au lait" && song.Artist == "AC DC" && song.Album == "Live at Donington" && song.Track == 3 &&
                  old.Artist == "Miles Davis" && old.Title == "Blue in Green" && old.Album == "Kind of Blue" && old.Track == 3 &&
                  flac.Artist == "Björk" && flac.Title == "Jóga" && flac.Album == "Homogenic" && flac.Track == 2,
                $"rename: a song says its artist, title, album and track - ID3 2.3 ({song.Artist} - {song.Title}, {song.Album}, {song.Track}), ID3 1.1 and FLAC - each fit for a name (AC/DC is AC DC)");
            check(film.Taken == new DateTime(2022, 5, 6, 7, 8, 9, DateTimeKind.Utc).ToFileTimeUtc() && film.Artist == null,
                "rename: a film says when it was recorded");

            // through the page's own plan: the list is read, nothing of what the files say until a rule asks
            var list = RenameList.Empty.With(RenameList.ReadTree(dir, false, null, int.MaxValue, out _, CancellationToken.None), true, null);
            int At(string name) => Array.FindIndex(list.Name, n => n == name);
            var plan = RenamePlan.Make(list, new[] { new Rule(RuleKind.Replace) { Text = "IMG_", With = "Trip " } }, ClashMode.Skip);
            check(list.Count == 8 && list.Tags.All(t => t == null) && plan.Ready == 2, "rename: what files say of themselves is not read while no rule asks for it");

            CheckPreview(list, check);
            CheckEmptyPhotos(dir, list, check);
            CheckTiff(dir, photo, check);

            var taken = RenamePlan.Make(list, new[] { new Rule(RuleKind.Date) { Of = DateOf.Taken } }, ClashMode.Skip);
            string New(RenamePlan p, string name) => p.NewName[At(name)];
            check(New(taken, "IMG_0001.jpg") == "2019-04-03 IMG_0001.jpg" && New(taken, "IMG_0002.JPG") == "2022-12-24 IMG_0002.JPG" && New(taken, "VID_1.mp4") == FilmDay("yyyy-MM-dd") + " VID_1.mp4" &&
                  taken.State[At("Screenshot.jpg")] == FileState.Invalid && taken.Note[At("Screenshot.jpg")] == "it does not say when it was taken" &&
                  taken.State[At("notes.txt")] == FileState.Invalid && taken.Ready == 3 && taken.Invalid == 5 && taken.Unsaid == 5 && list.TagsToRead() == 0,
                "rename: the Date rule's \"taken\" puts the day a photo was taken or a film recorded in front; a file that does not say keeps its name, and the list says why (" + taken.Note[At("Screenshot.jpg")] + ")");

            var named = RenamePlan.Make(list, new[] { new Rule(RuleKind.Name) { Text = "{taken:yyyy-MM-dd HH.mm.ss} {camera}" } }, ClashMode.Skip);
            var songs = RenamePlan.Make(list, new[] { new Rule(RuleKind.Name) { Text = "{track} {artist} - {title} ({album})" } }, ClashMode.Skip);
            check(New(named, "IMG_0001.jpg") == Local(2019, 4, 3, 10, 20, 30, "yyyy-MM-dd HH.mm.ss") + " Canon EOS 5D.jpg" && New(named, "IMG_0002.JPG") == "2022-12-24 20.15.00 iPhone 13.JPG" &&
                  named.State[At("VID_1.mp4")] == FileState.Invalid && named.Note[At("VID_1.mp4")] == "it does not say the camera it was taken with" &&
                  New(songs, "track3.mp3") == "03 AC DC - Café au lait (Live at Donington).mp3" && New(songs, "old.mp3") == "03 Miles Davis - Blue in Green (Kind of Blue).mp3" &&
                  New(songs, "joga.flac") == "02 Björk - Jóga (Homogenic).flac" && songs.Note[At("IMG_0001.jpg")] == "it does not say its track" && songs.Ready == 3,
                "rename: a new name from {taken} {camera} {track} {artist} {title} {album} - " + New(named, "IMG_0001.jpg") + ", " + New(songs, "track3.mp3"));
            var padded = RenamePlan.Make(list, new[] { new Rule(RuleKind.Name) { Text = "{track:3} {title}" } }, ClashMode.Skip);
            var bad = RenamePlan.Make(list, new[] { new Rule(RuleKind.Name) { Text = "{track:0}" } }, ClashMode.Skip);
            var badDate = RenamePlan.Make(list, new[] { new Rule(RuleKind.Name) { Text = "{taken:%}" } }, ClashMode.Skip);
            // a name Windows refuses is still that, not a file that says nothing (the page counts the two apart)
            var refused = RenamePlan.Make(list, new[] { new Rule(RuleKind.Name) { Text = "{title} CON" }, new Rule(RuleKind.Replace) { Text = "/^.* CON$/", With = "CON" } }, ClashMode.Skip);
            check(New(padded, "joga.flac") == "002 Jóga.flac" && bad.Problem != null && bad.Problem.Contains("{track:...}") && badDate.Problem != null &&
                  refused.Invalid == 8 && refused.Unsaid == 5 && plan.Unsaid == 0,
                "rename: {track:3} pads the track to three digits; {track:0} and a date format .NET does not know are pointed out before anything is renamed; " +
                $"files that do not say are counted apart from names Windows refuses ({refused.Unsaid} and {refused.Invalid - refused.Unsaid})");

            // read once: a list made again from the disk keeps what was read of a file that did not change, not of one that did
            var tagsOfSong = list.Tags[At("track3.mp3")];
            File.SetLastWriteTimeUtc(Path.Combine(dir, "IMG_0001.jpg"), DateTime.UtcNow.AddMinutes(-5));
            var again = list.With(RenameList.Read(new[] { dir }, null, CancellationToken.None), false, null);
            int Again(string name) => Array.FindIndex(again.Name, n => n == name);
            check(ReferenceEquals(again.Tags[Again("track3.mp3")], tagsOfSong) && again.Tags[Again("IMG_0001.jpg")] == null && again.TagsToRead() == 1,
                "rename: what a file said of itself is kept while it stays the same, and read again once it has changed");

            // a file only in the cloud is not opened at all (it would be downloaded): it is said to be so
            var cloud = RenameList.Empty.With(new[] { new FolderRead { Path = Path.Combine(dir, "nowhere"), Entries = new List<FolderEntry> { new FolderEntry { Name = "IMG_9.jpg", Size = 5, Modified = 1, Attributes = 0x20 | 0x400000 } } } }, true, null);
            var cloudPlan = RenamePlan.Make(cloud, new[] { new Rule(RuleKind.Date) { Of = DateOf.Taken } }, ClashMode.Skip);
            check((cloud.Flags[0] & FileFlags.CloudOnly) != 0 && ReferenceEquals(cloud.Tags[0], FileTags.InCloud) && cloudPlan.State[0] == FileState.Invalid && cloudPlan.Note[0].Contains("only in the cloud"),
                "rename: a file only in the cloud is not read for its tags - that would download it - and the list says so");

            // elsewhere (Move and sort's folders) these are no placeholders, and say where they are
            Organizer.Expand("{taken:yyyy}", "a", ".jpg", 1, "f", FileCategory.Images, 1, 1, out string elsewhere);
            check(RuleSet.WantsTags(new[] { new Rule(RuleKind.Name) { Text = "x {Artist}" } }) && !RuleSet.WantsTags(new[] { new Rule(RuleKind.Name) { Text = "{artist}", On = false }, new Rule(RuleKind.Date) }) &&
                  elsewhere != null && elsewhere.Contains("Rename page"),
                "rename: a rule asks for what files say only when one switched on uses it; {taken} where files are not read says it is for the Rename page");
        }

        static void CheckEmptyPhotos(string dir, RenameList source, Action<bool, string> check)
        {
            int empty = Array.IndexOf(source.Name, "Screenshot.jpg");
            int photo = Array.IndexOf(source.Name, "IMG_0001.jpg");
            var volume = VolumeInfo.ForPath(dir);
            bool local = volume.IsNtfs && volume.Kind == DriveKind.Fixed && source.Changed[empty] > 0 && source.FileId[empty] != 0;
            string previous = Environment.GetEnvironmentVariable("SPACETIDE_DATA");
            try
            {
                Environment.SetEnvironmentVariable("SPACETIDE_DATA", Path.Combine(dir, "cache"));
                string file = AppData.Sub(EmptyPhotoCache.FileName);
                int Reads(RenameList list, int minimum = 1)
                {
                    var preview = new RenamePlan.TagPreview { PhotoCacheMinimum = minimum, First = 1 };
                    var plan = RenamePlan.Make(list, new[] { new Rule(RuleKind.Name) { Text = "{date taken}" } },
                        ClashMode.Skip, CancellationToken.None, null, preview);
                    check(plan.Ready == 1 && plan.Unsaid == 1 && plan.NewName[1] == "2019-04-03.jpg",
                        "rename: a saved fingerprint never replaces a photo date");
                    return preview.Read;
                }
                RenameList Fresh() => source.InOrder(new[] { empty, photo });
                check(Reads(Fresh(), 2048) == 2 && !File.Exists(file), "rename: small batches avoid the cost of a persistent cache");
                using (File.Open(source.PathOf(empty), FileMode.Open, FileAccess.Read, FileShare.None))
                    check(Reads(Fresh()) == 2 && !File.Exists(file), "rename: a failed read leaves no fingerprint");
                check(Reads(Fresh()) == 2 && (local ? new FileInfo(file).Length == 16 : !File.Exists(file)) &&
                    Reads(Fresh()) == (local ? 1 : 2), "rename: only an unchanged local NTFS photo without tags can skip a read");
                var edited = Fresh();
                edited.Changed[0]++;
                check(Reads(edited) == 2, "rename: a new change time forces a read even with identical file size and date modified");
                var changed = Fresh();
                changed.Size[0]++;
                check(Reads(changed) == 2 && Reads(Fresh()) == (local ? 1 : 2), "rename: file size is part of the fingerprint");
                if (local)
                {
                    File.WriteAllBytes(file, new byte[] { 0 });
                    check(Reads(Fresh()) == 2 && new FileInfo(file).Length == 16, "rename: a truncated fingerprint cache is rebuilt");
                }
            }
            finally { Environment.SetEnvironmentVariable("SPACETIDE_DATA", previous); }
        }

        static void CheckPreview(RenameList source, Action<bool, string> check)
        {
            var list = source.InOrder(Enumerable.Range(0, source.Count).ToArray());
            int At(string name) => Array.IndexOf(list.Name, name);
            int a = At("IMG_0001.jpg"), b = At("IMG_0002.JPG"), song = At("track3.mp3"), movie = At("VID_1.mp4");
            RenamePlan Plan(string text, int[] included = null, RenamePlan.TagPreview preview = null) =>
                RenamePlan.Make(list, new[] { new Rule(RuleKind.Name) { Text = text } }, ClashMode.Skip,
                    CancellationToken.None, included, preview ?? new RenamePlan.TagPreview());
            list.Created[a] = new DateTime(2020, 4, 5, 12, 0, 0).ToFileTime();
            list.Modified[a] = new DateTime(2023, 5, 6, 12, 0, 0).ToFileTime();
            check(Plan("{date} {created:yyyyMMdd} {n}").NewName[a] == $"2023-05-06 20200405 {a + 1}.jpg" &&
                Plan("{{taken}} {name}").NewName[a] == "{taken} IMG_0001.jpg" && Plan("{taken} {unknown}").Problem != null &&
                list.Tags.All(t => t == null), "rename: Windows dates, escaped braces and invalid templates open no files");
            int early = -1;
            string sample = null;
            var progress = new RenamePlan.TagPreview { First = b, Show = (i, e) => { early = i; sample = e.After[0]; } };
            var selected = Plan("{taken} {n:3}", new[] { a, b, song }.OrderBy(i => i).ToArray(), progress);
            check(early == b && sample == selected.NewName[b] && sample == "2022-12-24 002.JPG" &&
                progress.Total == 2 && progress.Read == 2 && list.Tags.Count(t => t != null) == 2 &&
                list.Tags[song] == null && list.Tags[movie] == null && selected.Unsaid == 1,
                "rename: preview starts at the requested photo with final numbering and skips unrelated and filtered files");
            var again = new RenamePlan.TagPreview();
            Plan("{taken:yyyy}", new[] { a, b }, again);
            check(again.Total == 0 && Plan("{artist}").NewName[song] == "AC DC.mp3" &&
                list.Tags[movie].TakenFrom == FileTags.DateSource.Video && list.Tags[a].TakenFrom == FileTags.DateSource.Original,
                "rename: changing date format reuses tags, changing variables can still read a song and distinguish video dates");

            using var stop = new CancellationTokenSource();
            var many = source.InOrder(Enumerable.Repeat(a, 256).ToArray());
            var friendly = new[] { new Rule(RuleKind.Name) { Text = "{date taken} {number}" } };
            RenamePlan Sample(RenamePlan.TagPreview sample) => RenamePlan.Make(many, friendly, ClashMode.Skip, CancellationToken.None, null, sample);
            var initial = Sample(new RenamePlan.TagPreview { SampleSize = 8 });
            var repeat = new RenamePlan.TagPreview { SampleSize = 8 };
            var edit = Sample(repeat);
            check(RuleSet.WantsTags(friendly) && initial.Pending == 248 && initial.Sampled == 8 && edit.Sampled == 8 && !initial.CanApply && initial.Order.All(o => o == null) &&
                initial.State[8] == FileState.Pending && many.Tags.Count(t => t != null) == 8 && edit.Pending == 248 && repeat.Read == 0,
                "rename: listing a large batch only opens eight examples and editing doesn't start a full read or permit a partial run");
            var clicked = Sample(new RenamePlan.TagPreview { First = 151, SampleSize = 8 });
            var full = new RenamePlan.TagPreview();
            var complete = Sample(full);
            check(clicked.Pending == 247 && clicked.Sampled == 9 && !clicked.CanApply && clicked.NewName[151] == "2019-04-03 152.jpg" && full.Read == 247 &&
                complete.CanApply && complete.Pending == 0 && complete.Ready == 256 && complete.NewName[151] == clicked.NewName[151],
                "rename: selecting an example reads just that file and the full preview checks all names using the same numbering");
            check(Plan("{date modified} {date created} {file type} {extension} {camera model}").NewName[a] ==
                    Plan("{date} {created} {kind} {ext} {camera}").NewName[a] && Plan("{track number}").NewName[song] == "03.mp3",
                "rename: named variables and existing short forms agree");
            list.Modified[song] = new DateTime(2024, 6, 7, 12, 0, 0).ToFileTime();
            var fallback = Plan("{date taken or modified:yyyyMMdd} {name}");
            check(fallback.NewName[a] == "20190403 IMG_0001.jpg" && fallback.NewName[song] == "20240607 track3.mp3" &&
                Plan("{date taken}").State[song] == FileState.Invalid,
                "rename: the explicit date fallback prefers the photo date and uses Windows date modified when needed");
            list.Size[a] = 5000000000;
            var names = RenamePlan.Make(list, new[] { new Rule(RuleKind.Replace) { Text = "IMG_", With = "Trip " },
                new Rule(RuleKind.Name) { Text = "{original name} {name} {size bytes}" } }, ClashMode.Skip);
            check(names.NewName[a] == "IMG_0001 Trip 0001 5000000000.jpg", "rename: original name survives earlier rules and byte counts are 64 bit");
            var numbers = RuleSet.Compile(new[] { new Rule(RuleKind.Name) { Text = "{number} {folder number:3}" } });
            check(numbers.NumbersPerFolder && numbers.Apply("img.jpg", 0, 0, null, "", 12, 50, 0, 12, out _) == "13 001.jpg" &&
                numbers.Apply("img.jpg", 0, 0, null, "", 13, 50, 1, 12, out _) == "14 002.jpg",
                "rename: folder numbers start over independently of list numbers");
            many = source.InOrder(Enumerable.Repeat(a, 256).ToArray());
            var job = new RenamePlan.TagPreview { Show = (_, _) => stop.Cancel() };
            var rules = new[] { new Rule(RuleKind.Name) { Text = "{taken} {n}" } };
            bool cancelled = false;
            try { RenamePlan.Make(many, rules, ClashMode.Skip, stop.Token, null, job); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { cancelled = true; }
            var resume = new RenamePlan.TagPreview();
            var resumed = RenamePlan.Make(many, rules, ClashMode.Skip, CancellationToken.None, null, resume);
            check(cancelled && job.Read > 0 && job.Read + resume.Read == many.Count && resumed.Ready == many.Count,
                "rename: cancelling a read discards the plan but retains completed metadata for the next preview");

            foreach (long time in new[] { -1L, 0, 1, TimeSpan.TicksPerDay - 1, long.MaxValue })
            {
                list.Created[a] = list.Modified[a] = time;
                var changed = Plan("{date} {n}");
                var created = Plan("{created}");
                var byRule = RenamePlan.Make(list, new[] { new Rule(RuleKind.Date) }, ClashMode.Skip);
                var made = RenamePlan.Make(list, new[] { new Rule(RuleKind.Date) { Of = DateOf.Made } }, ClashMode.Skip);
                check(changed.Unsaid == 1 && created.Unsaid == 1 && changed.NewName[a] == null && created.NewName[a] == null &&
                    changed.Note[a] == Organizer.MissingModified && created.Note[a] == Organizer.MissingCreated &&
                    byRule.Note[a] == changed.Note[a] && made.Note[a] == created.Note[a] && Plan("{taken}").NewName[a] == "2019-04-03.jpg",
                    $"rename: unavailable Windows time {time} leaves the original name and does not replace or prevent an EXIF date");
            }
        }

        static void CheckTiff(string dir, FileTags photo, Action<bool, string> check)
        {
            // A TIFF directory and its values need not live in the same 4 KB.
            byte[] bytes = new byte[65536];
            bytes[0] = bytes[1] = (byte)'I';
            bytes[2] = 42;
            void Word(int at, int value) => BitConverter.GetBytes(value).CopyTo(bytes, at);
            string path = Path.Combine(dir, "scan.tif");
            FileTags Read(int first, int exif, int value)
            {
                Array.Clear(bytes, 4, bytes.Length - 4);
                Word(4, first);
                bytes[first] = 1;
                Word(first + 2, 0x48769);
                Word(first + 6, 1);
                Word(first + 10, exif);
                bytes[exif] = 1;
                Word(exif + 2, 0x29004);
                Word(exif + 6, 20);
                Word(exif + 10, value);
                Encoding.ASCII.GetBytes("2019:04:03 10:20:30").CopyTo(bytes, value);
                File.WriteAllBytes(path, bytes);
                return FileTags.Read(path);
            }
            bool Same(FileTags tags) => tags.Taken == photo.Taken && tags.TakenFrom == FileTags.DateSource.Digitized;
            check(Same(Read(8, 26, 44)) && Same(Read(8, 26, 4090)) && Same(Read(8, 5000, 6000)) &&
                Same(Read(4090, 8200, 16000)) && Same(Read(5000, 8200, 65516)),
                "rename: TIFF digitization date in the first block, across its edge and up to the last byte of the full header");
            Word(4, -1);
            File.WriteAllBytes(path, bytes);
            check(FileTags.Read(path) == FileTags.None, "rename: a damaged TIFF directory cannot reuse an earlier photo's date");
        }
    }
}
