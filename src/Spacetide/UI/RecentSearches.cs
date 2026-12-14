using System;
using System.Collections.Generic;
using System.Linq;

namespace Spacetide.UI
{
    /// <summary>
    /// The searches made on the Search page, the last one first, kept in the settings on this PC (Settings > Stored
    /// on this PC clears them, as does the Search page).  A search counts once it is used - Enter, a result opened,
    /// Rename or Move - or left on screen with results for a moment; typing on in the same search ("IMG", then
    /// "IMG_2024") replaces it rather than adding each step.
    /// </summary>
    static class RecentSearches
    {
        static DateTime _lastAdded;

        public static event Action Changed;

        public static IReadOnlyList<string> All => Settings.Current.RecentSearches;

        public static void Add(string query)
        {
            string q = (query ?? "").Trim();
            if (!Settings.Current.RememberSearches) return;   // switched off in Settings: nothing new is kept
            if (q.Length < 2 || q.Length > 200) return;   // one letter is a start, not a search to offer again
            var list = Settings.Current.RecentSearches;
            if (list.Count > 0 && string.Equals(list[0], q, StringComparison.OrdinalIgnoreCase)) return;
            // the same search, typed on or shortened within a minute: one entry, the latest wording
            if (list.Count > 0 && DateTime.UtcNow - _lastAdded < TimeSpan.FromMinutes(1) &&
                (q.StartsWith(list[0], StringComparison.OrdinalIgnoreCase) || list[0].StartsWith(q, StringComparison.OrdinalIgnoreCase)))
                list.RemoveAt(0);
            list.RemoveAll(x => string.Equals(x, q, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, q);
            while (list.Count > Settings.MaxSearches) list.RemoveAt(list.Count - 1);
            _lastAdded = DateTime.UtcNow;
            Settings.Current.Save();
            Changed?.Invoke();
        }

        public static void Remove(string query)
        {
            if (Settings.Current.RecentSearches.RemoveAll(x => string.Equals(x, query, StringComparison.OrdinalIgnoreCase)) == 0) return;
            Settings.Current.Save();
            Changed?.Invoke();
        }

        public static void Clear()
        {
            if (Settings.Current.RecentSearches.Count == 0) return;
            Settings.Current.RecentSearches.Clear();
            Settings.Current.Save();
            Changed?.Invoke();
        }
    }
}
