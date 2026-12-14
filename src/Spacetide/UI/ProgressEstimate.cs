using System;
using System.Diagnostics;

namespace Spacetide.UI
{
    // UI samples only. A changed total, new phase or pause invalidates the previous rate.
    internal sealed class ProgressEstimate
    {
        double _start = -1, _last, _at, _advanced;
        string _phase;

        internal void Reset() => _start = -1;

        internal string Update(double fraction, bool held = false, string phase = null) =>
            Sample(fraction, Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency, held, phase);

        internal string Sample(double fraction, double seconds, bool held = false, string phase = null)
        {
            if (held || !(fraction >= 0 && fraction < 1))
            {
                Reset();
                return "";
            }
            if (_start < 0 || _phase != phase || fraction < _last || seconds - _advanced > 8)
            {
                _phase = phase;
                _start = _last = fraction;
                _at = _advanced = seconds;
                return "";
            }
            if (fraction > _last) _advanced = seconds;
            _last = fraction;
            double elapsed = seconds - _at;
            if (elapsed < 1.5 || fraction <= _start || seconds - _advanced > 4) return "";
            double left = elapsed * (1 - fraction) / (fraction - _start);
            if (left < 1 || left > 86400 * 30) return "";
            string time = left < 60 ? $"{Math.Ceiling(left):0} s" : left < 3600 ? $"{Math.Ceiling(left / 60):0} min" :
                left < 86400 ? $"{left / 3600:0.#} h" : $"{left / 86400:0.#} days";
            return "about " + time + " left";
        }
    }
}
