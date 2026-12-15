using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Spacetide.UI
{
    /// <summary>
    /// A page, chart or tool used for the first time waits while .NET compiles its code: about half of what its first
    /// opening costs. Once the first page is drawn, the program's own code is compiled ahead while the window has nothing
    /// else to do: on the window's thread, where a type's statics may make WPF objects, a few milliseconds at a time at
    /// ApplicationIdle priority, so a key or a click waits for one slice at most. Nothing is run, only compiled. It
    /// begins a moment after the page is drawn, and the list of what to compile is made on another thread: finding
    /// every method takes longer than a slice.
    /// </summary>
    static class WarmUp
    {
        const int SliceMs = 4;
        /// <summary>The start's last steps (a toast, the overlay going, the check for changes) are done first.</summary>
        const int AfterMs = 250;
        const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
                                      BindingFlags.Public | BindingFlags.NonPublic;
        static MethodBase[] _methods;
        static int _next;
        static long _nextBreak;
        static Dispatcher _dispatcher;
        static Stopwatch _clock;

        internal static bool AwaitingInteraction;
        internal static bool Started => _dispatcher != null;
        internal static bool Done { get; private set; }
        /// <summary>Methods compiled ahead, and the window's time it took (for the developer copy's timings).</summary>
        internal static int Compiled { get; private set; }
        internal static long BusyMs => _clock?.ElapsedMilliseconds ?? 0;

        // An explicit scan needs these classes even on the first launch, before start.jit exists.
        // Initialize each on the window thread. Only compile its instance methods on spare cores.
        internal static void PrepareScan()
        {
            if (Environment.ProcessorCount < 4) return;
            var types = new[] { typeof(MainWindow), typeof(Views.ExploreView), typeof(Controls.TreemapChart),
                typeof(AppState), typeof(ExploreScope), typeof(Core.Scanning.LiveScan), typeof(GridColumns),
                typeof(TreeRow), typeof(TreeRowList) };
            foreach (var type in types) RuntimeHelpers.RunClassConstructor(type.TypeHandle);
            var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount - 2) };
            Task.Run(() => Parallel.ForEach(types, options, type =>
            {
                foreach (var method in Methods(type))
                {
                    if (method.IsStatic || method.Name.EndsWith("_Click", StringComparison.Ordinal) ||
                        method.Name.StartsWith("get_", StringComparison.Ordinal) ||
                        method.Name.StartsWith("set_", StringComparison.Ordinal)) continue;
                    try { RuntimeHelpers.PrepareMethod(method.MethodHandle); }
                    catch { }   // leave it for the runtime when first called
                }
            }));
        }

        internal static void Start(Dispatcher dispatcher)
        {
            if (Started || AwaitingInteraction) return;
            _dispatcher = dispatcher;
            _clock = new Stopwatch();
            Task.Delay(AfterMs).ContinueWith(_ =>
            {
                // The list of what a start compiles (start.jit, App.OnStartup) ends with the start: it would otherwise
                // take in all that is compiled here, and the next start would compile it all again, ahead of the window.
                try { System.Runtime.ProfileOptimization.StartProfile(null); } catch { }
                try { _methods = Methods().ToArray(); } catch { _methods = new MethodBase[0]; }
                _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Step));
            }, TaskScheduler.Default);
        }

        static void Step()
        {
            _clock.Start();
            var slice = Stopwatch.StartNew();
            try
            {
                while (_next < _methods.Length)
                {
#if TESTS
                    long before = slice.ElapsedTicks;
#endif
                    try
                    {
                        RuntimeHelpers.PrepareMethod(_methods[_next].MethodHandle);
                        Compiled++;
                    }
                    catch { }   // a method .NET cannot compile on its own is compiled when it runs, as before
#if TESTS
                    double took = (slice.ElapsedTicks - before) * 1000.0 / Stopwatch.Frequency;
                    if (took >= 5) Slowest.Add($"{_methods[_next].DeclaringType?.Name}.{_methods[_next].Name} {took:N0} ms");
#endif
                    _next++;
                    if (slice.ElapsedMilliseconds >= SliceMs)
                    {
                        // Reposting without a break can starve native window messages (including
                        // accessibility requests) even at ApplicationIdle. Leave the queue empty regularly.
                        if (_clock.ElapsedMilliseconds >= _nextBreak)
                        {
                            _nextBreak = _clock.ElapsedMilliseconds + 16;
                            Task.Delay(1).ContinueWith(_ => _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                                new Action(Step)), TaskScheduler.Default);
                        }
                        else _dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Step));
                        return;
                    }
                }
                _methods = null;
                Done = true;
                // Drop the reflection list and cold compiler pages after the last slice.
                if (System.Windows.Application.Current?.MainWindow is MainWindow window &&
                    !window.IsClosed && !AppState.I.IsScanning) window.TidyUpLater();
            }
            finally
            {
                _clock.Stop();
#if TESTS
                LongestSliceMs = Math.Max(LongestSliceMs, slice.ElapsedMilliseconds);
#endif
            }
        }

#if TESTS
        /// <summary>The longest one slice held the window, and the methods that took 5 ms or more on their own.</summary>
        internal static long LongestSliceMs { get; private set; }
        internal static readonly List<string> Slowest = new List<string>();
#endif

        /// <summary>The window's code first - its pages and charts, then the rest of it - and then the work under it.
        /// Command-line tools, abstract and generic methods and calls into Windows (which would load their DLLs) are left.</summary>
        static IEnumerable<MethodBase> Methods()
        {
            var types = typeof(WarmUp).Assembly.GetTypes()
                .Where(t => !t.ContainsGenericParameters && t.Namespace != null && !t.Namespace.StartsWith("Spacetide.Cli", StringComparison.Ordinal))
                .OrderBy(t => t.Namespace.StartsWith("Spacetide.UI.Views", StringComparison.Ordinal) || t.Namespace.StartsWith("Spacetide.UI.Controls", StringComparison.Ordinal) ? 0
                            : t.Namespace.StartsWith("Spacetide.UI", StringComparison.Ordinal) ? 1 : 2)
                .ToList();
            foreach (var type in types)
                foreach (var method in Methods(type)) yield return method;
        }

        static IEnumerable<MethodBase> Methods(Type type)
        {
            foreach (var method in type.GetConstructors(Declared).Cast<MethodBase>().Concat(type.GetMethods(Declared)))
                if (!method.IsAbstract && !method.ContainsGenericParameters &&
                    (method.Attributes & MethodAttributes.PinvokeImpl) == 0 &&
                    (method.GetMethodImplementationFlags() & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) == 0)
                    yield return method;
        }
    }
}
