namespace Spacetide.UI
{
    /// <summary>Views that refresh themselves whenever they are shown.</summary>
    public interface IActivatable
    {
        void Activated();
    }

    /// <summary>Views that operate on a folder chosen elsewhere (e.g. duplicates).</summary>
    public interface IFolderTarget
    {
        void SetFolder(int node);
    }

    /// <summary>Views that listen to app-wide events and must stop when they are replaced (after a theme switch).</summary>
    public interface IDetachable
    {
        void Detach();
    }

    /// <summary>
    /// Views that picked colours of their own when they were built (from the chart palette, which differs between the
    /// themes): after a theme switch they pick them again, in place, without losing their state.
    /// </summary>
    public interface IThemeAware
    {
        void ThemeChanged();
    }

#if TESTS
    /// <summary>Views that can put themselves into an interesting state for screenshots.</summary>
    public interface IRenderPrep
    {
        void PrepareForRender(string action);
    }
#endif
}
