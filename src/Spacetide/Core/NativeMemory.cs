using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Spacetide.Core
{
    /// <summary>
    /// Owns one contiguous unmanaged memory region for a scan's columnar buffers, keeping multi-hundred-megabyte
    /// trees off the .NET Large Object Heap. Large allocations are backed by a temporary delete-on-close file
    /// mapping so untouched or trimmed columns take zero private working set, zero pagefile commit and zero GC
    /// heap while remaining directly addressable at native pointer speed. Small allocations and scans run while
    /// writes are held (Recover) fall back transparently to <see cref="Native.VirtualAlloc"/>.
    /// </summary>
    internal sealed unsafe class NativeArena : IDisposable
    {
        const long PageSize = 4096;
        const long FileBackedThreshold = 256L << 10; // 256 KiB: small fixture trees skip temp-file syscalls
        const long DiskHeadroomBytes = 512L << 20;   // keep at least 512 MiB free on the temp volume
        static readonly IntPtr InvalidHandle = new IntPtr(-1);

        static long _diskCheckTicks;
        static long _diskFreeBytes;
        static string _tempDir;
        static int _seq;

#if TESTS
        internal static long LiveBytes;
        internal static long LiveFileBackedBytes;
        internal static int LiveCount;
#endif

        readonly object _lock = new object();
        byte* _base;
        readonly long _size;
        IntPtr _file;
        IntPtr _map;
        readonly bool _fileBacked;
        long _gcPressure;

        NativeArena(byte* basePtr, long size, IntPtr file, IntPtr map, bool fileBacked, long gcPressure)
        {
            _base = basePtr;
            _size = size;
            _file = file;
            _map = map;
            _fileBacked = fileBacked;
            _gcPressure = gcPressure;
            if (gcPressure > 0) GC.AddMemoryPressure(gcPressure);
#if TESTS
            Interlocked.Add(ref LiveBytes, size);
            if (fileBacked) Interlocked.Add(ref LiveFileBackedBytes, size);
            Interlocked.Increment(ref LiveCount);
#endif
        }

        internal static NativeArena OwnPrivateBuffer(byte* address, long bytes) =>
            new NativeArena(address, bytes, IntPtr.Zero, IntPtr.Zero, false, bytes >= (64L << 10) ? bytes : 0);

        internal byte* Base => _base;
        internal long Size => _size;
        internal bool FileBacked => _fileBacked;

        internal NativeArray<T> Slice<T>(long byteOffset, int length) where T : unmanaged =>
            length > 0 && byteOffset >= 0 ? new NativeArray<T>(this, byteOffset, length) : NativeArray<T>.Empty;

        internal static NativeArena Create(long bytes, bool preferFileBacked = true, bool trackGcPressure = true)
        {
            long size = AlignUp(Math.Max(PageSize, bytes), PageSize);
            if (preferFileBacked && size >= FileBackedThreshold && CanUseFileBacking(size))
            {
                var mapped = TryCreateFileBacked(size, trackGcPressure);
                if (mapped != null) return mapped;
            }
            IntPtr mem = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(ulong)size,
                Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
            if (mem == IntPtr.Zero) throw new OutOfMemoryException($"Could not allocate {size:N0} bytes of native memory.");
            long pressure = trackGcPressure && size >= (64L << 10) ? size : 0;
            return new NativeArena((byte*)mem, size, IntPtr.Zero, IntPtr.Zero, fileBacked: false, pressure);
        }

        static bool CanUseFileBacking(long bytes)
        {
            if (AppData.WritesHeld) return false;
            // On 32-bit processes keep virtual address space tight and rely on VirtualAlloc for bounded sizes.
            if (IntPtr.Size < 8 && bytes > (128L << 20)) return false;
            string dir = _tempDir;
            if (dir == null)
            {
                try { dir = Path.GetTempPath(); }
                catch { return false; }
                _tempDir = dir;
            }
            if (AppData.IsHeld(dir)) return false;
            long now = Environment.TickCount & 0x7FFFFFFF;
            long last = Volatile.Read(ref _diskCheckTicks);
            long free = Volatile.Read(ref _diskFreeBytes);
            if (last == 0 || unchecked(now - last) > 2000)
            {
                if (!Native.GetDiskFreeSpaceExW(dir, out ulong avail, out _, out _)) return false;
                free = (long)Math.Min(avail, (ulong)long.MaxValue);
                Volatile.Write(ref _diskFreeBytes, free);
                Volatile.Write(ref _diskCheckTicks, now == 0 ? 1 : now);
            }
            return free > bytes * 2 + DiskHeadroomBytes;
        }

        static NativeArena TryCreateFileBacked(long size, bool trackGcPressure)
        {
            string dir = _tempDir;
            if (string.IsNullOrEmpty(dir)) return null;
            int id = Interlocked.Increment(ref _seq);
            string path = Path.Combine(dir, $"spacetide-mem-{System.Diagnostics.Process.GetCurrentProcess().Id}-{id}.tmp");
            IntPtr hFile = Native.CreateFileRaw(path, Native.GENERIC_READ | Native.GENERIC_WRITE,
                Native.FILE_SHARE_READ | Native.FILE_SHARE_WRITE | Native.FILE_SHARE_DELETE,
                IntPtr.Zero, Native.CREATE_ALWAYS,
                Native.FILE_ATTRIBUTE_TEMPORARY | Native.FILE_FLAG_DELETE_ON_CLOSE, IntPtr.Zero);
            if (hFile == IntPtr.Zero || hFile == InvalidHandle) return null;
            IntPtr hMap = Native.CreateFileMappingW(hFile, IntPtr.Zero, Native.PAGE_READWRITE,
                (uint)((ulong)size >> 32), (uint)(ulong)size, null);
            if (hMap == IntPtr.Zero)
            {
                Native.CloseHandle(hFile);
                return null;
            }
            IntPtr view = Native.MapViewOfFile(hMap, Native.FILE_MAP_WRITE, 0, 0, (UIntPtr)(ulong)size);
            if (view == IntPtr.Zero)
            {
                Native.CloseHandle(hMap);
                Native.CloseHandle(hFile);
                return null;
            }
            // Gentle GC pressure ensures unreachable mapped arenas are finalized promptly without causing mid-scan pauses.
            long pressure = trackGcPressure ? Math.Min(size >> 3, 16L << 20) : 0;
            return new NativeArena((byte*)view, size, hFile, hMap, fileBacked: true, pressure);
        }

        /// <summary>
        /// Releases clean/file-backed pages from this process's working set into Windows' standby/modified cache.
        /// Safe to call while concurrent threads read the arena; accessed pages soft-fault back in atomically.
        /// </summary>
        internal void TrimWorkingSet()
        {
            if (!_fileBacked) return;
            lock (_lock)
            {
                if (_base != null) Native.VirtualUnlock((IntPtr)_base, (UIntPtr)(ulong)_size);
            }
        }

        public void Dispose()
        {
            Release();
            GC.SuppressFinalize(this);
        }

        ~NativeArena() => Release();

        void Release()
        {
            byte* basePtr;
            IntPtr hMap, hFile;
            long pressure;
            lock (_lock)
            {
                basePtr = _base;
                if (basePtr == null) return;
                _base = null;
                hMap = _map; _map = IntPtr.Zero;
                hFile = _file; _file = IntPtr.Zero;
                pressure = _gcPressure; _gcPressure = 0;
            }
            if (_fileBacked)
            {
                Native.UnmapViewOfFile((IntPtr)basePtr);
                if (hMap != IntPtr.Zero) Native.CloseHandle(hMap);
                if (hFile != IntPtr.Zero) Native.CloseHandle(hFile);
            }
            else
            {
                Native.VirtualFree((IntPtr)basePtr, UIntPtr.Zero, Native.MEM_RELEASE);
            }
            if (pressure > 0) GC.RemoveMemoryPressure(pressure);
#if TESTS
            Interlocked.Add(ref LiveBytes, -_size);
            if (_fileBacked) Interlocked.Add(ref LiveFileBackedBytes, -_size);
            Interlocked.Decrement(ref LiveCount);
#endif
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static long AlignUp(long value, long alignment) => (value + alignment - 1) & ~(alignment - 1);
    }

    /// <summary>
    /// Two-pass layout helper that packs all columns of one <see cref="FileTree"/> or <see cref="Scanning.MftState"/>
    /// into a single <see cref="NativeArena"/>. Columns of 4 KiB or more are page-aligned so cold columns never share
    /// physical pages with hot ones.
    /// </summary>
    internal unsafe struct NativeArenaLayout
    {
        long _size;

        public long Reserve<T>(int count) where T : unmanaged
        {
            if (count <= 0) return -1;
            long bytes = (long)count * sizeof(T);
            long align = bytes >= 4096 ? 4096 : 64;
            long offset = NativeArena.AlignUp(_size, align);
            _size = offset + bytes;
            return offset;
        }

        public long TotalBytes => _size;

        public NativeArena Allocate(bool preferFileBacked = true) =>
            _size <= 0 ? null : NativeArena.Create(_size, preferFileBacked);
    }

    /// <summary>
    /// Bounds-free unmanaged array view backed by a <see cref="NativeArena"/>. Holding any <see cref="NativeArray{T}"/>
    /// keeps its owning arena mapped so background readers can never observe an unmapped pointer.
    /// </summary>
    public sealed unsafe class NativeArray<T> where T : unmanaged
    {
        public static readonly NativeArray<T> Empty = new NativeArray<T>();

        internal readonly T* Ptr;
        public readonly int Length;
        internal readonly NativeArena Owner;

        NativeArray()
        {
            Ptr = null;
            Length = 0;
            Owner = null;
        }

        internal NativeArray(NativeArena owner, long byteOffset, int length)
        {
            if (length <= 0)
            {
                Ptr = null;
                Length = 0;
                Owner = null;
                return;
            }
            Owner = owner;
            Ptr = (T*)(owner.Base + byteOffset);
            Length = length;
        }

        public T this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Ptr[i];
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => Ptr[i] = value;
        }

        public static NativeArray<T> Allocate(int length, bool preferFileBacked = true)
        {
            if (length <= 0) return Empty;
            long bytes = (long)length * sizeof(T);
            var arena = NativeArena.Create(bytes, preferFileBacked);
            return new NativeArray<T>(arena, 0, length);
        }

        internal static NativeArray<T> FromManaged(T[] src, bool preferFileBacked = true)
        {
            if (src == null || src.Length == 0) return Empty;
            var dst = Allocate(src.Length, preferFileBacked);
            dst.CopyFrom(src, 0, 0, src.Length);
            return dst;
        }

        internal NativeArray<T> Slice(NativeArena arena, long byteOffset, int length) =>
            new NativeArray<T>(arena, byteOffset, length);

        internal NativeArray<T> Clone(bool preferFileBacked = true)
        {
            if (Length == 0) return Empty;
            var copy = Allocate(Length, preferFileBacked);
            CopyMemory(Ptr, copy.Ptr, (long)Length * sizeof(T));
            return copy;
        }

        internal void CopyFrom(T[] src, int srcIndex, int dstIndex, int count)
        {
            if (count <= 0) return;
            long bytes = (long)count * sizeof(T);
            fixed (T* sp = &src[srcIndex])
                Buffer.MemoryCopy(sp, Ptr + dstIndex, bytes, bytes);
        }

        internal void CopyTo(T[] dst, int count) => CopyTo(0, dst, 0, count);

        internal void CopyTo(int srcIndex, T[] dst, int dstIndex, int count)
        {
            if (count <= 0) return;
            long bytes = (long)count * sizeof(T);
            fixed (T* dp = &dst[dstIndex])
                Buffer.MemoryCopy(Ptr + srcIndex, dp, bytes, bytes);
        }

        internal void CopyTo(NativeArray<T> dst, int count) => CopyTo(0, dst, 0, count);

        internal void CopyTo(int srcIndex, NativeArray<T> dst, int dstIndex, int count)
        {
            if (count <= 0) return;
            CopyMemory(Ptr + srcIndex, dst.Ptr + dstIndex, (long)count * sizeof(T));
        }

        internal T[] ToManagedArray()
        {
            if (Length == 0) return Array.Empty<T>();
            var arr = new T[Length];
            CopyTo(arr, Length);
            return arr;
        }

        internal static void CopyMemory(void* src, void* dst, long bytes)
        {
            if (bytes <= 0) return;
            if (bytes < (2L << 20) || Environment.ProcessorCount < 4)
            {
                Buffer.MemoryCopy(src, dst, bytes, bytes);
                return;
            }
            const long Chunk = 1L << 20;
            int parts = (int)((bytes + Chunk - 1) / Chunk);
            byte* s = (byte*)src, d = (byte*)dst;
            Parallel.For(0, parts, part =>
            {
                long ofs = part * Chunk;
                long len = Math.Min(Chunk, bytes - ofs);
                Buffer.MemoryCopy(s + ofs, d + ofs, len, len);
            });
        }
    }

    /// <summary>
    /// Strictly scoped unmanaged scratch buffer freed deterministically on <see cref="Dispose"/> so large temporary
    /// passes (<see cref="FileTree.Build"/>, <see cref="ScanCache"/>, <see cref="FileTree.Combine"/>) never touch
    /// the .NET Large Object Heap.
    /// </summary>
    internal unsafe struct NativeScratch<T> : IDisposable where T : unmanaged
    {
        NativeArena _arena;
        public T* Ptr;
        public int Length;

        public NativeScratch(int length, bool preferFileBacked = false)
        {
            Length = Math.Max(0, length);
            if (Length == 0)
            {
                _arena = null;
                Ptr = null;
                return;
            }
            _arena = NativeArena.Create((long)Length * sizeof(T), preferFileBacked, trackGcPressure: false);
            Ptr = (T*)_arena.Base;
        }

        public T this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => Ptr[i];
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => Ptr[i] = value;
        }

        public void Dispose()
        {
            var a = _arena;
            _arena = null;
            Ptr = null;
            Length = 0;
            a?.Dispose();
        }
    }

    /// <summary>
    /// Growable unmanaged buffer for <see cref="TreeBuilder"/>. On 64-bit Windows, private buffers reserve virtual
    /// address space upfront and commit pages incrementally in place so growth never copies or doubles peak memory.
    /// Large known-size scans (such as NTFS MFT) use file-backed arenas so peak scan commit stays low.
    /// </summary>
    public sealed unsafe class NativeGrowBuffer<T> : IDisposable where T : unmanaged
    {
        const long CommitGranularity = 4096;
        const long ReserveGranularity = 65536;

        T* _ptr;
        int _capacity;
        long _reservedBytes;
        long _committedBytes;
        NativeArena _fileArena;
        readonly long _defaultReserveBytes;
        readonly bool _preferFileBacked;

        internal T* Ptr => _ptr;
        internal bool Mapped => _fileArena != null;

        internal void ReleasePages() => _fileArena?.TrimWorkingSet();

        // The caller holds the builder's read lock or owns a fixed-size column. The mapping
        // stays valid and live previews can still read every completed range.
        internal void ReleasePages(int start, int count)
        {
            if (_fileArena != null && count > 0)
                Native.VirtualUnlock((IntPtr)(_ptr + start), (UIntPtr)((ulong)count * (ulong)sizeof(T)));
        }
        public int Capacity => _capacity;
        public int Length => _capacity;

        public T this[int i]
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _ptr[i];
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            set => _ptr[i] = value;
        }

        public NativeGrowBuffer(int initialCapacity, long defaultReserveBytes, bool preferFileBacked = false)
        {
            _defaultReserveBytes = defaultReserveBytes;
            _preferFileBacked = preferFileBacked;
            if (initialCapacity > 0) AllocateInitial(initialCapacity);
        }

        void AllocateInitial(int cap)
        {
            long bytes = NativeArena.AlignUp((long)cap * sizeof(T), CommitGranularity);
            if (_preferFileBacked && bytes >= (4L << 20))
            {
                var arena = NativeArena.Create(bytes, preferFileBacked: true, trackGcPressure: false);
                if (arena.FileBacked)
                {
                    _fileArena = arena;
                    _ptr = (T*)arena.Base;
                    _committedBytes = arena.Size;
                    _reservedBytes = arena.Size;
                    _capacity = (int)Math.Min(int.MaxValue - 64, arena.Size / sizeof(T));
                    return;
                }
                arena.Dispose();
            }
            if (IntPtr.Size == 8)
            {
                long reserve = NativeArena.AlignUp(Math.Max(bytes, _defaultReserveBytes), ReserveGranularity);
                IntPtr mem = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(ulong)reserve, Native.MEM_RESERVE, Native.PAGE_NOACCESS);
                if (mem != IntPtr.Zero)
                {
                    if (Native.VirtualAlloc(mem, (UIntPtr)(ulong)bytes, Native.MEM_COMMIT, Native.PAGE_READWRITE) != IntPtr.Zero)
                    {
                        _ptr = (T*)mem;
                        _reservedBytes = reserve;
                        _committedBytes = bytes;
                        _capacity = (int)Math.Min(int.MaxValue - 64, bytes / sizeof(T));
                        return;
                    }
                    Native.VirtualFree(mem, UIntPtr.Zero, Native.MEM_RELEASE);
                }
            }
            // Fallback (32-bit or huge reserve failure): exact commit allocation.
            IntPtr exact = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(ulong)bytes,
                Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
            if (exact == IntPtr.Zero) throw new OutOfMemoryException($"Could not allocate {bytes:N0} bytes.");
            _ptr = (T*)exact;
            _reservedBytes = bytes;
            _committedBytes = bytes;
            _capacity = (int)Math.Min(int.MaxValue - 64, bytes / sizeof(T));
        }

        public void EnsureCapacity(int newCapacity)
        {
            if (newCapacity <= _capacity) return;
            if (_ptr == null)
            {
                AllocateInitial(newCapacity);
                return;
            }
            long needBytes = NativeArena.AlignUp((long)newCapacity * sizeof(T), CommitGranularity);
            // Fast path: in-place commit inside reserved 64-bit virtual address range (zero copy, zero pointer move!).
            if (_fileArena == null && needBytes <= _reservedBytes)
            {
                long add = needBytes - _committedBytes;
                IntPtr res = Native.VirtualAlloc((IntPtr)((byte*)_ptr + _committedBytes), (UIntPtr)(ulong)add,
                    Native.MEM_COMMIT, Native.PAGE_READWRITE);
                if (res == IntPtr.Zero) throw new OutOfMemoryException($"Could not commit {add:N0} bytes.");
                _committedBytes = needBytes;
                _capacity = (int)Math.Min(int.MaxValue - 64, needBytes / sizeof(T));
                return;
            }
            // Reallocate and immediately release old storage.
            long copyBytes = Math.Min(_committedBytes, (long)_capacity * sizeof(T));
            if (_preferFileBacked && needBytes >= (4L << 20))
            {
                var next = NativeArena.Create(needBytes, preferFileBacked: true, trackGcPressure: false);
                if (next.FileBacked)
                {
                    NativeArray<T>.CopyMemory(_ptr, next.Base, copyBytes);
                    ReleaseBacking();
                    _fileArena = next;
                    _ptr = (T*)next.Base;
                    _committedBytes = next.Size;
                    _reservedBytes = next.Size;
                    _capacity = (int)Math.Min(int.MaxValue - 64, next.Size / sizeof(T));
                    return;
                }
                next.Dispose();
            }
            long reserve = IntPtr.Size == 8 ? NativeArena.AlignUp(Math.Max(needBytes, Math.Max(_reservedBytes * 2, _defaultReserveBytes)), ReserveGranularity) : needBytes;
            IntPtr newMem = IntPtr.Size == 8
                ? Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(ulong)reserve, Native.MEM_RESERVE, Native.PAGE_NOACCESS)
                : IntPtr.Zero;
            if (newMem != IntPtr.Zero)
            {
                if (Native.VirtualAlloc(newMem, (UIntPtr)(ulong)needBytes, Native.MEM_COMMIT, Native.PAGE_READWRITE) == IntPtr.Zero)
                {
                    Native.VirtualFree(newMem, UIntPtr.Zero, Native.MEM_RELEASE);
                    newMem = IntPtr.Zero;
                }
            }
            if (newMem == IntPtr.Zero)
            {
                reserve = needBytes;
                newMem = Native.VirtualAlloc(IntPtr.Zero, (UIntPtr)(ulong)needBytes,
                    Native.MEM_COMMIT | Native.MEM_RESERVE, Native.PAGE_READWRITE);
                if (newMem == IntPtr.Zero) throw new OutOfMemoryException($"Could not allocate {needBytes:N0} bytes.");
            }
            NativeArray<T>.CopyMemory(_ptr, (void*)newMem, copyBytes);
            ReleaseBacking();
            _ptr = (T*)newMem;
            _reservedBytes = reserve;
            _committedBytes = needBytes;
            _capacity = (int)Math.Min(int.MaxValue - 64, needBytes / sizeof(T));
        }

        public void CopyFrom(T[] src, int srcIndex, int dstIndex, int count)
        {
            if (count <= 0) return;
            long bytes = (long)count * sizeof(T);
            fixed (T* sp = &src[srcIndex])
                Buffer.MemoryCopy(sp, _ptr + dstIndex, bytes, bytes);
        }

        public void CopyFrom(T* src, int dstIndex, int count)
        {
            if (count <= 0) return;
            NativeArray<T>.CopyMemory(src, _ptr + dstIndex, (long)count * sizeof(T));
        }

        public void CopyTo(T* dst, int count)
        {
            if (count <= 0) return;
            NativeArray<T>.CopyMemory(_ptr, dst, (long)count * sizeof(T));
        }

        // Hand ownership to an immutable column. Disposing the builder frees only the temporary columns.
        internal NativeArray<T> Detach(int length)
        {
            if ((uint)length > (uint)_capacity) throw new ArgumentOutOfRangeException(nameof(length));
            if (length == 0) return NativeArray<T>.Empty;
            var arena = _fileArena ?? NativeArena.OwnPrivateBuffer((byte*)_ptr, _committedBytes);
            _fileArena = null;
            _ptr = null;
            _reservedBytes = _committedBytes = 0;
            _capacity = 0;
            return arena.Slice<T>(0, length);
        }

        void ReleaseBacking()
        {
            if (_fileArena != null)
            {
                _fileArena.Dispose();
                _fileArena = null;
                _ptr = null;
            }
            else if (_ptr != null)
            {
                Native.VirtualFree((IntPtr)_ptr, UIntPtr.Zero, Native.MEM_RELEASE);
                _ptr = null;
            }
            _reservedBytes = _committedBytes = 0;
            _capacity = 0;
        }

        public void Dispose()
        {
            ReleaseBacking();
            GC.SuppressFinalize(this);
        }

        ~NativeGrowBuffer() => ReleaseBacking();
    }
}
