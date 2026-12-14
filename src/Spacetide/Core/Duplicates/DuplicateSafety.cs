using System;
using System.Collections.Generic;
using System.IO;

namespace Spacetide.Core.Duplicates
{
    // Results in installed programs and game libraries may be identical but needed at every path.
    internal sealed class DuplicateSafety
    {
        readonly Dictionary<string, bool> _folders = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        internal DuplicateSafety(IEnumerable<string> programFolders)
        {
            foreach (string path in programFolders)
                if (!string.IsNullOrEmpty(path)) _folders[path.TrimEnd('\\')] = true;
        }

        internal bool ProgramFile(FileTree tree, DupFile file) =>
            FileTypes.Of(tree, file.Node) == FileCategory.Apps || InProgramFolder(Path.GetDirectoryName(file.Path));

        bool InProgramFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (_folders.TryGetValue(path, out bool program)) return program;
            return _folders[path] = InProgramFolder(Path.GetDirectoryName(path));
        }
    }
}
