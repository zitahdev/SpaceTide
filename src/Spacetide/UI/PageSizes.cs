namespace Spacetide.UI
{
    internal enum PagedList { Search, LargestFiles, Recover, Growth, ScanHistory, FileHistory, Permissions, FilePicker, Rename, UndoHistory }

    internal static class PageSizes
    {
        internal static readonly (PagedList List, string Label, int Default, int Maximum)[] Options =
        {
            (PagedList.Search, "Search", 500, 2000),
            (PagedList.LargestFiles, "Largest files", 100, 2000),
            (PagedList.Recover, "Recover", 1000, 20000),
            (PagedList.Growth, "Changes", 50, 200),
            (PagedList.ScanHistory, "Scan history", 30, 200),
            (PagedList.FileHistory, "File action log", 100, 200),
            (PagedList.Permissions, "Permission report", 100, 500),
            (PagedList.FilePicker, "Add files or folders", 100, 2000),
            (PagedList.Rename, "Rename preview", 250, 2000),
            (PagedList.UndoHistory, "Rename and move history", 10, 100),
        };

        internal static int Default(PagedList list) => Options[(int)list].Default;
    }
}
