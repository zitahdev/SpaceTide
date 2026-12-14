using System;
using System.IO;
using Microsoft.Win32.SafeHandles;
using Spacetide.Core.Duplicates;

namespace Spacetide.Core.Scanning
{
    // A drive letter or folder mount can be reused while a scan is running. Keep a shared
    // metadata handle and compare it with what the selected path opens at publication time.
    internal sealed class ScanSource : IDisposable
    {
        readonly string _path;
        readonly SafeFileHandle _original;
        readonly bool _hasIdentity;
        internal bool Present { get; }

        internal ScanSource(string path)
        {
            _path = path;
            _original = Open(path);
            RawFiles.BY_HANDLE_FILE_INFORMATION info = default;
            _hasIdentity = !_original.IsInvalid && RawFiles.GetFileInformationByHandle(_original, out info);
            Present = _hasIdentity ? (info.Attributes & Native.FILE_ATTRIBUTE_DIRECTORY) != 0 : Directory.Exists(path);
        }

        static SafeFileHandle Open(string path) => Native.CreateFileW(RawFiles.LongPath(path), 0, Native.FILE_SHARE_ALL,
            IntPtr.Zero, Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);

        internal bool Available()
        {
            if (!Present) return false;
            if (!_hasIdentity) return Directory.Exists(_path);
            using var now = Open(_path);
            return !now.IsInvalid && RawFiles.GetFileInformationByHandle(_original, out var original) &&
                RawFiles.GetFileInformationByHandle(now, out var info) && info.VolumeSerialNumber == original.VolumeSerialNumber &&
                info.IndexHigh == original.IndexHigh && info.IndexLow == original.IndexLow;
        }

        internal void Verify()
        {
            if (!Available()) throw ScanUnavailableException.ForPath(_path);
        }

        public void Dispose() => _original.Dispose();
    }
}
