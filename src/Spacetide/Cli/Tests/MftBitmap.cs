using System.Threading;

namespace Spacetide.Core.Scanning
{
    public sealed unsafe partial class NtfsMftScanner
    {
        internal static byte[] ReadTestBitmap(params int[] segments)
        {
            var scanner = new NtfsMftScanner("image", new ScanProgress(), CancellationToken.None)
            {
                _image = new byte[4 * 512], _clusterSize = 512, _records = 8192
            };
            scanner._image[3 * 512] = 3;
            scanner._image[512] = 5;
            var parts = new BitmapParts();
            fixed (byte* a = new byte[72])
            {
                *(uint*)(a + 4) = 72;
                a[8] = 1;
                a[32] = 64;
                a[64] = 0x11;
                a[65] = 1;
                foreach (int segment in segments)
                {
                    *(long*)(a + 16) = *(long*)(a + 24) = segment;
                    *(long*)(a + 48) = segment == 0 ? 1024 : 0;
                    a[66] = (byte)(segment == 0 ? 3 : 1);
                    parts.Add(a);
                }
            }
            return parts.Read(scanner, null, 4);
        }
    }
}
