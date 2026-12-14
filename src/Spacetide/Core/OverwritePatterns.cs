using System;
using System.Security.Cryptography;
using static Spacetide.Core.FileErasure;

namespace Spacetide.Core
{
    internal static class OverwritePatterns
    {
        // Each nonnegative value is a repeating three-byte pattern. -1 requests fresh random bytes per block.
        internal static int[] For(Method method, int passes, RandomNumberGenerator random)
        {
            var patterns = new int[passes];
            if (method == Method.Zero) return patterns;
            if (method == Method.ThreePass)
            {
                var value = new byte[1];
                random.GetBytes(value);
                return new[] { 0, 0xffffff, value[0] * 0x010101 };
            }
            if (method == Method.SevenPass) return new[] { 0, 0xffffff, 0, 0xffffff, 0, 0xffffff, -1 };
            for (int i = 0; i < passes; i++) patterns[i] = -1;
            if (method != Method.Gutmann) return patterns;

            int[] middle = { 0x555555, 0xaaaaaa, 0x924924, 0x492492, 0x249249,
                0x000000, 0x111111, 0x222222, 0x333333, 0x444444, 0x555555, 0x666666, 0x777777,
                0x888888, 0x999999, 0xaaaaaa, 0xbbbbbb, 0xcccccc, 0xdddddd, 0xeeeeee, 0xffffff,
                0x924924, 0x492492, 0x249249, 0x6db6db, 0xb6db6d, 0xdb6db6 };
            var draw = new byte[1];
            for (int i = middle.Length; i > 1; i--)
            {
                do { random.GetBytes(draw); } while (draw[0] >= 256 - 256 % i);
                int j = draw[0] % i;
                (middle[i - 1], middle[j]) = (middle[j], middle[i - 1]);
            }
            Array.Copy(middle, 0, patterns, 4, middle.Length);
            return patterns;
        }

        internal static void Fill(byte[] buffer, int pattern, int count)
        {
            buffer[0] = (byte)(pattern >> 16);
            buffer[1] = (byte)(pattern >> 8);
            buffer[2] = (byte)pattern;
            for (int filled = 3; filled < count; filled *= 2)
                Buffer.BlockCopy(buffer, 0, buffer, filled, Math.Min(filled, count - filled));
        }
    }
}
