using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace Spacetide.Core
{
    // Explorer reports the result of each queued item. A cancelled batch can still have recycled some paths.
    internal static class ShellRecycle
    {
        [ComImport, Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
        class FileOperation { }

        [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOperation
        {
            void Advise(IntPtr sink, out uint cookie);
            void Unadvise(uint cookie);
            void SetOperationFlags(uint flags);
            void SetProgressMessage(IntPtr text);
            void SetProgressDialog(IntPtr dialog);
            void SetProperties(IntPtr properties);
            void SetOwnerWindow(IntPtr owner);
            void ApplyPropertiesToItem(IntPtr item);
            void ApplyPropertiesToItems(IntPtr items);
            void RenameItem(IntPtr item, IntPtr name, IntPtr sink);
            void RenameItems(IntPtr items, IntPtr name);
            void MoveItem(IntPtr item, IntPtr dest, IntPtr name, IntPtr sink);
            void MoveItems(IntPtr items, IntPtr dest);
            void CopyItem(IntPtr item, IntPtr dest, IntPtr name, IntPtr sink);
            void CopyItems(IntPtr items, IntPtr dest);
            void DeleteItem(IntPtr item, IProgressSink sink);
            void DeleteItems(IntPtr items);
            void NewItem(IntPtr dest, uint attr, IntPtr name, IntPtr template, IntPtr sink);
            void PerformOperations();
            void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
        }

        [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IProgressSink
        {
            void StartOperations();
            void FinishOperations(int result);
            void PreRenameItem(uint flags, IntPtr item, IntPtr name);
            void PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created);
            void PreMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name);
            void PostMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr created);
            void PreCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name);
            void PostCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr created);
            [PreserveSig] int PreDeleteItem(uint flags, IntPtr item);
            void PostDeleteItem(uint flags, IntPtr item, int result, IntPtr recycledItem);
            void PreNewItem(uint flags, IntPtr dest, IntPtr name);
            void PostNewItem(uint flags, IntPtr dest, IntPtr name, IntPtr template, uint attributes, int result, IntPtr created);
            void UpdateProgress(uint total, uint done);
            void ResetTimer();
            void PauseTimer();
            void ResumeTimer();
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class Sink : IProgressSink
        {
            readonly string _path;
            readonly Action<string, bool> _completed;
            readonly Func<string, bool> _verify;
            readonly Action<string, string> _failed;
            bool _refused;

            internal Sink(string path, Action<string, bool> completed, Func<string, bool> verify, Action<string, string> failed)
            {
                _path = path;
                _completed = completed;
                _verify = verify;
                _failed = failed;
            }

            public void PostDeleteItem(uint flags, IntPtr item, int result, IntPtr recycledItem)
            {
                // Explorer may return COPYENGINE_S_DONT_PROCESS_CHILDREN after moving the whole item into the bin.
                if (result >= 0 && recycledItem != IntPtr.Zero) _completed?.Invoke(_path, true);
                else if (result == 0) _completed?.Invoke(_path, false);
                else if (!_refused) _failed?.Invoke(_path, Failure(result));
            }
            public void StartOperations() { }
            public void FinishOperations(int result) { }
            public void PreRenameItem(uint flags, IntPtr item, IntPtr name) { }
            public void PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created) { }
            public void PreMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name) { }
            public void PostMoveItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr created) { }
            public void PreCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name) { }
            public void PostCopyItem(uint flags, IntPtr item, IntPtr dest, IntPtr name, int result, IntPtr created) { }
            // A changed duplicate stops this shell batch before Windows touches it.
            public int PreDeleteItem(uint flags, IntPtr item)
            {
                _refused = _verify != null && !_verify(_path);
                return _refused ? unchecked((int)0x800704C7) : 0;
            }
            public void PreNewItem(uint flags, IntPtr dest, IntPtr name) { }
            public void PostNewItem(uint flags, IntPtr dest, IntPtr name, IntPtr template, uint attributes, int result, IntPtr created) { }
            public void UpdateProgress(uint total, uint done) { }
            public void ResetTimer() { }
            public void PauseTimer() { }
            public void ResumeTimer() { }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        static extern void SHCreateItemFromParsingName(string path, IntPtr bind, ref Guid iid, out IntPtr item);

        /// <summary>
        /// True when Windows would read the path as another one.  A name that ends in a dot or a space (made in Linux, on
        /// a Mac share, or by a program that writes \\?\ paths) loses them when the shell parses it, so "notes." would be
        /// "notes": another file, when there is one.  Such an item is never handed to the shell; it can be deleted
        /// permanently instead, which opens the exact name.
        /// </summary>
        internal static bool NormalizesAway(string path)
        {
            string plain = path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;
            foreach (string part in plain.Split('\\'))
                if (part.Length > 0 && part != "." && part != ".." &&
                    (part.EndsWith(".", StringComparison.Ordinal) || part.EndsWith(" ", StringComparison.Ordinal)))
                    return true;
            return false;
        }

        internal const string InUse = "This item is in use. Close the program using it and try again.";

        internal static string Failure(Exception ex) =>
            (ex is Win32Exception win && win.NativeErrorCode is 32 or 33) ||
            (uint)ex.HResult is 0x80070020 or 0x80070021 ? InUse : ex.Message;

        static string Failure(int result) => (uint)result switch
        {
            0x80070020 or 0x80070021 or 0x80270027 or 0x80270028 => InUse,
            < 0x80000000 => "Windows skipped this item.",
            _ => Marshal.GetExceptionForHR(result, IntPtr.Zero)?.Message ?? "Windows could not recycle this item."
        };

        internal static string Run(string[] paths, IntPtr owner, Action<string, bool> completed, Func<string, bool> verify = null,
            bool recycleOnly = true, Action<string, string> failed = null, CancellationToken stop = default)
        {
            string error = null;
            void RunOnSta()
            {
                // A failed PreDeleteItem cancels every outstanding operation. Resume only after our own
                // validation refused one item, never after Stop or a cancellation from the Windows dialog.
                if (failed == null) { Batch(paths, null); return; }
                var pending = new HashSet<string>(StringComparer.Ordinal);
                for (int first = 0; first < paths.Length && error == null && !stop.IsCancellationRequested;)
                {
                    int end = first + Math.Min(128, paths.Length - first);
                    while (first < end) pending.Add(paths[first++]);
                    while (pending.Count > 0 && Batch(new List<string>(pending), pending)) { }
                }
            }

            bool Batch(IEnumerable<string> batch, HashSet<string> pending)
            {
                bool rejected = false, itemError = false;
                void Fail(string path, string reason)
                {
                    if (pending == null) { error ??= path + "\n" + reason; return; }
                    if (!pending.Remove(path) || stop.IsCancellationRequested) return;
                    itemError = true;
                    failed(path, reason);
                }
                bool Check(string path)
                {
                    if (stop.IsCancellationRequested || rejected) return false;
                    try { return (verify == null || verify(path)) && !stop.IsCancellationRequested; }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { return false; }
                    catch (Exception ex)
                    {
                        Fail(path, Failure(ex));
                        rejected = true;
                        return false;
                    }
                }
                void Done(string path, bool recycled)
                {
                    pending?.Remove(path);
                    completed?.Invoke(path, recycled);
                }
                IFileOperation operation = null;
                try
                {
                    operation = (IFileOperation)new FileOperation();
                    operation.SetOwnerWindow(owner);
                    // Keep the warning for permanent disposal and exclude HTML companion folders.
                    // With our own error report, let Windows continue past each sharing violation.
                    const uint noErrorUi = 0x400, silent = 4;
                    operation.SetOperationFlags(0x40 | 0x10 | 0x2000 | 0x4000 | (recycleOnly ? 0x80000u : 0) |
                        (failed == null ? 0 : noErrorUi | silent));
                    var iid = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
                    foreach (string path in batch)
                    {
                        if (NormalizesAway(path))
                        {
                            Fail(path, "Windows can't recycle this item because its name ends in a dot or a space. It would refer to another item.");
                            continue;
                        }
                        try
                        {
                            SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out IntPtr item);
                            try
                            {
                                var sink = failed != null ? new Sink(path, Done, Check, Fail) :
                                    completed == null && verify == null ? null : new Sink(path, completed, verify, null);
                                operation.DeleteItem(item, sink);
                            }
                            finally { Marshal.Release(item); }
                        }
                        catch (Exception ex) { Fail(path, Failure(ex)); }
                    }
                    if (pending?.Count == 0 || stop.IsCancellationRequested) return false;
                    operation.PerformOperations();
                    operation.GetAnyOperationsAborted(out bool aborted);
                    if (!rejected && !stop.IsCancellationRequested)
                    {
                        if (aborted && !(itemError && pending.Count == 0)) error ??= "The operation was canceled.";
                        else if (pending != null)
                            foreach (string path in new List<string>(pending)) Fail(path, "Windows did not confirm this item was recycled.");
                    }
                }
                catch (Exception ex) { if (!rejected) error ??= Failure(ex); }
                finally { if (operation != null) Marshal.ReleaseComObject(operation); }
                return rejected && !stop.IsCancellationRequested;
            }

            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) RunOnSta();
            else
            {
                var worker = new Thread(RunOnSta);
                worker.SetApartmentState(ApartmentState.STA);
                worker.Start();
                worker.Join();
            }
            return error;
        }
    }
}
