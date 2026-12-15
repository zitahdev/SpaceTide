namespace Spacetide.UI
{
    internal enum PagedList { Search, LargestFiles, Recover, Growth, ScanHistory, FileHistory, Permissions, FilePicker, Rename, UndoHistory }

    internal static class PageSizes
    {
        internal static readonly (PagedList List, string Label, int Default, int Maximum)[] Options =
        {
            (PagedList.Search, Words.Get("Search"), 500, 2000),
            (PagedList.LargestFiles, Words.Get("Largest files"), 100, 2000),
            (PagedList.Recover, Words.Get("Recover"), 1000, 20000),
            (PagedList.Growth, Words.Get("Changes"), 50, 200),
            (PagedList.ScanHistory, Words.Get("Scan history"), 30, 200),
            (PagedList.FileHistory, Words.Get("File action log"), 100, 200),
            (PagedList.Permissions, Words.Get("Permission report"), 100, 500),
            (PagedList.FilePicker, Words.Get("Add files or folders"), 100, 2000),
            (PagedList.Rename, Words.Get("Rename preview"), 250, 2000),
            (PagedList.UndoHistory, Words.Get("Rename and move history"), 10, 100),
        };

        internal static int Default(PagedList list) => Options[(int)list].Default;
    }
}
