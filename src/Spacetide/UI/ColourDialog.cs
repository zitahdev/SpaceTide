using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Spacetide.UI
{
    // The Windows colour picker supplies a spectrum, RGB entry and keyboard navigation.
    internal sealed class ColourDialog : CommonDialog
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ChooseColour
        {
            public int Size;
            public IntPtr Owner, Instance;
            public uint Result;
            public IntPtr CustomColours;
            public int Flags;
            public IntPtr Data, Hook, Template;
        }

        [DllImport("comdlg32.dll", EntryPoint = "ChooseColorW", ExactSpelling = true)]
        static extern bool ChooseColor(ref ChooseColour choice);

        static uint SwapRedBlue(uint c) => ((c & 255) << 16) | (c & 0xFF00) | ((c >> 16) & 255);
        public uint Colour { get; set; }
        public override void Reset() => Colour = 0xFFFFFFFF;

        protected override unsafe bool RunDialog(IntPtr hwndOwner)
        {
            var colours = Settings.Current.Treemap.Colours;
            uint* custom = stackalloc uint[16];   // CHOOSECOLOR requires sixteen COLORREFs
            for (int i = 0; i < 16; i++) custom[i] = i < colours.Length ? SwapRedBlue(colours[i]) : 0xFFFFFF;
            var choice = new ChooseColour { Size = Marshal.SizeOf(typeof(ChooseColour)), Owner = hwndOwner,
                Result = SwapRedBlue(Colour), CustomColours = (IntPtr)custom, Flags = 3 };   // CC_RGBINIT | CC_FULLOPEN
            if (!ChooseColor(ref choice)) return false;
            Colour = 0xFF000000 | SwapRedBlue(choice.Result);
            return true;
        }
    }
}
