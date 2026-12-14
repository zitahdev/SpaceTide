using System;
using Microsoft.Win32;

namespace Spacetide.Core.Recover
{
    /// <summary>
    /// Whether a drive erases what is deleted on it.  An SSD is told by Windows which clusters a deleted file had
    /// ("TRIM"), and from then on answers reads of them with zeros: the file's record may still name it, its contents
    /// are gone for good, usually within seconds.  It takes both: a drive that accepts the command
    /// (<see cref="VolumeInfo.Trim"/>) and Windows sending it (on unless someone switched it off).  This is the normal,
    /// healthy setting of an SSD - the point here is to say so before anyone counts on getting a file back: the app
    /// says it when it asks whether to delete something for good (<see cref="DeleteNote(string)"/>).
    /// </summary>
    public static class TrimStatus
    {
        /// <summary>Windows' own switch (<c>fsutil behavior query DisableDeleteNotify</c>): true = it tells drives
        /// what was deleted, false = switched off, null = could not be read.</summary>
        public static bool? WindowsSendsTrim(bool refs = false)
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem"))
                {
                    if (key == null) return null;
                    object v = key.GetValue(refs ? "RefsDisableDeleteNotification" : "DisableDeleteNotification");
                    return v is int off ? off == 0 : true;      // not set: on, as Windows comes
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is System.IO.IOException) { return null; }
        }

        static bool IsRefs(VolumeInfo v) => string.Equals(v.FileSystem, "ReFS", StringComparison.OrdinalIgnoreCase);

        /// <summary>True: contents deleted here are erased at once.  False: they stay until the space is used again.
        /// Null: not known for this drive.</summary>
        public static bool? ErasesDeleted(VolumeInfo v, bool? windowsSends)
        {
            if (v.Trim == null || windowsSends == null) return null;
            if (v.Trim == false || windowsSends == false) return false;
            // Windows' switch names NTFS and ReFS.  Whether it tells the drive on FAT and exFAT too is not documented
            // and was not measured here (one published test found that it does not): said as "not known".
            return v.IsNtfs || IsRefs(v) ? true : (bool?)null;
        }

        /// <summary>What "Delete permanently?" adds on a drive that erases what is deleted.</summary>
        public const string ErasedSentence = "This drive uses TRIM. Permanently deleted files may become unrecoverable within seconds.";

        /// <summary>The sentence for a confirmation of deleting something for good: <see cref="ErasedSentence"/> where
        /// that is known to be so, null everywhere else - a hard disk, a drive that could not be asked, a network
        /// drive.  Nothing is said there: saying that a recovery program could bring the file back would be a promise
        /// nobody can keep.</summary>
        public static string DeleteNote(VolumeInfo v, bool? windowsSends) => ErasesDeleted(v, windowsSends) == true ? ErasedSentence : null;

        /// <summary>The same for the drive <paramref name="path"/> is on.</summary>
        public static string DeleteNote(string path)
        {
            try
            {
                var v = VolumeInfo.ForPath(path);
                return DeleteNote(v, WindowsSendsTrim(IsRefs(v)));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                return null;    // a path Windows does not take: the confirmation goes without the sentence
            }
        }

#if TESTS   // the developer copy only: --find-deleted's report says it at length
        /// <summary>What a person should be told before counting on this drive to give a deleted file back; null when
        /// there is nothing to warn of.</summary>
        public static string Warning(VolumeInfo v, bool? windowsSends)
        {
            bool? erases = ErasesDeleted(v, windowsSends);
            if (erases == true)
                return "This drive is an SSD that erases what is deleted (TRIM is on - the normal setting). A file deleted here for good, " +
                       "not into the Recycle Bin, can still be listed by name afterwards, but its contents are often erased within seconds, " +
                       "and what is erased no program can bring back: each file has to be read to know. What always brings a file back on " +
                       "this drive: the Recycle Bin, a backup, File History or an earlier version kept by Windows.";
            if (erases == null && v.Trim == true && windowsSends != false)
                return "This drive accepts the command that erases deleted files' contents (TRIM). Whether Windows sends it on " + v.FileSystem +
                       " was not checked: do not count on a deleted file's contents being there.";
            return null;
        }
#endif
    }
}
