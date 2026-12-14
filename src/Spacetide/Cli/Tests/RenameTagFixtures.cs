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
    }
}
