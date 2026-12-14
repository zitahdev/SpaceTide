using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using Spacetide.Core;

namespace Spacetide.UI
{
    public enum ThemeMode { System, Dark, Light, Classic, ClassicDark }

    /// <summary>
    /// The looks of the app: several dark ones and several light ones, chosen separately in Settings (the dark one is
    /// used while the app is dark, the light one while it is light).  The first of each list is the default, and it
    /// is the one that is easiest to read: every text colour of "Graphite" and of "Mist" - the small grey captions
    /// too - stands at 7 to 1 or more against what it is written on (the fixtures measure it for every look).  The
    /// others are a matter of taste: "Deep tide" and "Sand and foam" are the looks the app began with.
    ///
    /// Every colour the app uses lives here, once per look.  <see cref="Apply"/> writes them into the application's
    /// resources (where the XAML styles pick them up through DynamicResource) and into the static brushes below
    /// (which the charts draw with, without a resource lookup per shape).  Code-built pages take a copy of a brush
    /// when they are built, so the main window builds its pages again after a switch.
    /// </summary>
    public static class Theme
    {
        public static bool IsLight { get; private set; }
        public static ThemeMode Mode { get; private set; } = ThemeMode.System;
        /// <summary>Raised after the colours changed (pages are built again by the main window).</summary>
        public static event Action Changed;

        // ---- for code that draws (charts, lists built in code)
        public static Brush Surface, Elevated, Track, Bucket, Line, Text, Text2, Muted, Accent, Warning, Folder, File, Meta;
        public static Brush TipBack, TipText, OnDark, OnDarkSoft, OnLight, OnLightSoft, FlatHover;
        /// <summary>What the mouse is over in a chart: a see-through brightening, so the name on it stays readable.</summary>
        public static Brush HoverTint;
        public static Pen HoverPen, SelectPen, MapZoomPen;
        public static uint SurfaceArgb, ElevatedArgb, BucketArgb, LineArgb, AccentArgb, TreeHeadArgb, TreeFrameArgb;
        public static Color AccentColor, SurfaceColor, WaterColor, WaterInkColor;

        static readonly uint[] DarkBranches =
        {
            0xFF4FD8E8, 0xFF7C8CFF, 0xFFFF8A7A, 0xFFF6C65A, 0xFF3DDC97, 0xFFB98CFF,
            0xFF4BA3FF, 0xFFFFA25A, 0xFF9BDB4B, 0xFFFF7AC6, 0xFF2FC4B2, 0xFFE8D25A,
        };
        static readonly uint[] LightBranches =
        {
            0xFF1FB3C6, 0xFF6474F0, 0xFFF26D5B, 0xFFE9AE38, 0xFF22C083, 0xFFA474F2,
            0xFF3A8EF0, 0xFFF58A3C, 0xFF7FC433, 0xFFEC5FB0, 0xFF17A898, 0xFFD4BC33,
        };

        /// <summary>Hues for the top-level folders in the charts (ordered so neighbours differ).</summary>
        public static uint[] Branches = DarkBranches;

        /// <summary>One look: its name as Settings shows it, a few words about it, and every colour.</summary>
        internal sealed class Palette
        {
            public string Name = "", About = "";
            public bool Light;
            public uint Bg, Panel, Card, CardHover, Elevated, Border, Line, Text, Text2, Muted;
            public uint Accent, AccentHover, Accent2, AccentSoft, Selection, PrimaryA, PrimaryB, PrimaryInk;
            // the main button of a page: a calm, deeper tone of the accent, and the letters on it (white, at 4.5 to 1
            // or more against the fill)
            public uint ButtonFill, ButtonInk;
            public uint Success, SuccessSoft, Warning, WarningSoft, Danger, DangerSoft, DangerText, DangerBorder;
            public uint Hover, Press, HeroA, HeroB, HeroBorder, Track, Bucket, Scrim, ScrimStrong;
            public uint ToastBg, ToastText, ToastIcon, AppBadge, Folder, File, Meta;
            public uint TipBack, ChartHover, SegHost, SegOn;
            // what has to be found before it can be used, worked out for every look the same way (WithControls): the
            // thumb of a scroll bar, the outline of a box to type in, the edge of a segmented choice's chosen part
            public uint Thumb, ThumbHover, ThumbDrag, FieldLine, SegOnLine;
            // the treemap's folder headings and the frame around a folder, where they are not tinted by the folder's hue
            public uint TreeHead, TreeFrame;
            // Rename's preview: what goes from a name (struck through) and what comes
            public uint DiffGone, DiffGoneText, DiffAdd, DiffAddText;
        }

        // The two looks the app began with, every colour picked by hand.  The other looks take from them what does
        // not depend on a look's own colours: the colours that say good, careful and danger (each a shade deeper
        // where a look's surfaces need it: WithControls), and Rename's red and green.
        static readonly Palette DeepTide = WithControls(new Palette
        {
            Name = "Deep tide", About = "Night-sea navy with a glowing aqua",
            Bg = 0xFF08121D, Panel = 0xFF0B1724, Card = 0xFF0F1F30, CardHover = 0xFF142739, Elevated = 0xFF19304A,
            Border = 0xFF1D3550, Line = 0xFF16293D, Text = 0xFFE6EFF7, Text2 = 0xFF9BB0C4, Muted = 0xFF7790A6,
            Accent = 0xFF4FD8E8, AccentHover = 0xFF7CE4F0, Accent2 = 0xFF38BDF8, AccentSoft = 0x224FD8E8, Selection = 0x2E4FD8E8,
            PrimaryA = 0xFF5EEAD4, PrimaryB = 0xFF38BDF8, PrimaryInk = 0xFF04222C, ButtonFill = 0xFF0E8190, ButtonInk = 0xFFFFFFFF,
            Success = 0xFF3DDC97, SuccessSoft = 0x223DDC97, Warning = 0xFFF6B55A, WarningSoft = 0x22F6B55A,
            Danger = 0xFFFF7A8E, DangerSoft = 0x24FF7A8E, DangerText = 0xFFFFB8C3, DangerBorder = 0x55FF7A8E,
            Hover = 0x12FFFFFF, Press = 0x20FFFFFF, HeroA = 0xFF0E2A3A, HeroB = 0xFF101D3A, HeroBorder = 0xFF1F3B55,
            Track = 0xFF1A2C40, Bucket = 0xFF2A3E55, Scrim = 0xB308121D, ScrimStrong = 0xE608121D,
            ToastBg = 0xFFF2F7FA, ToastText = 0xFF0C1E2C, ToastIcon = 0xFF12A06A,
            AppBadge = 0xFF7CE4F0,
            Folder = 0xFFF6C45A, File = 0xFF8EA3B8, Meta = 0xFF7790A6, TipBack = 0xF019304A, ChartHover = 0xFFFFFFFF,
            SegHost = 0xFF0B1724, SegOn = 0xFF1D3652, TreeHead = 0xFF22364D, TreeFrame = 0xFF14212F,
            // the light theme's red and green, turned for a dark card: deep fills, pale letters
            DiffGone = 0xFF552028, DiffGoneText = 0xFFF5C6CB, DiffAdd = 0xFF1C4A2A, DiffAddText = 0xFFC9F2CE,
        });

        static readonly Palette SandAndFoam = WithControls(new Palette
        {
            Name = "Sand and foam", About = "Cool foam grays and a deep sea-teal", Light = true,
            Bg = 0xFFEDF2F5, Panel = 0xFFF7FAFB, Card = 0xFFFFFFFF, CardHover = 0xFFF3F7F9, Elevated = 0xFFE5EDF2,
            Border = 0xFFD3DEE6, Line = 0xFFE2E9EE, Text = 0xFF0C1E2C, Text2 = 0xFF475B6C, Muted = 0xFF5A6D7E,
            Accent = 0xFF0B7C91, AccentHover = 0xFF0A6F82, Accent2 = 0xFF1D6FB8, AccentSoft = 0x1A0B7C91, Selection = 0x330B7C91,
            PrimaryA = 0xFF0E7490, PrimaryB = 0xFF1D5FA8, PrimaryInk = 0xFFFFFFFF, ButtonFill = 0xFF0B7C91, ButtonInk = 0xFFFFFFFF,
            Success = 0xFF0A7F56, SuccessSoft = 0x1A0A7F56, Warning = 0xFFA85C08, WarningSoft = 0x26E0A040,
            Danger = 0xFFC8344F, DangerSoft = 0x1AC8344F, DangerText = 0xFFB42C45, DangerBorder = 0x55C8344F,
            Hover = 0x140C1E2C, Press = 0x240C1E2C, HeroA = 0xFFDDF1F2, HeroB = 0xFFE3EAF8, HeroBorder = 0xFFCFE0E6,
            Track = 0xFFE3EAEF, Bucket = 0xFFC9D6E0, Scrim = 0xB3EDF2F5, ScrimStrong = 0xE6EDF2F5,
            ToastBg = 0xFF0C1E2C, ToastText = 0xFFF2F7FA, ToastIcon = 0xFF12A06A,
            AppBadge = 0xFF0A6F82,
            Folder = 0xFFE0A63A, File = 0xFF6F8496, Meta = 0xFF5A6D7E, TipBack = 0xF00C1E2C, ChartHover = 0xFF0C1E2C,
            SegHost = 0xFFE6EDF2, SegOn = 0xFFFFFFFF, TreeHead = 0xFFDCE5EC, TreeFrame = 0xFFC3D0DA,
            // the red and green of Simplest File Renamer's comparison (github.com/whyboris/Simplest-File-Renamer)
            DiffGone = 0xFFE8CCCC, DiffGoneText = 0xFF370000, DiffAdd = 0xFFCCE8CC, DiffAddText = 0xFF003700,
        });

        static uint Mix(uint a, uint b, double t)
        {
            uint Part(int shift) => (uint)Math.Round(((a >> shift) & 255) + (((b >> shift) & 255) - (double)((a >> shift) & 255)) * t) << shift;
            return 0xFF000000u | Part(16) | Part(8) | Part(0);
        }

        static uint Alpha(uint colour, uint alpha) => (colour & 0x00FFFFFFu) | (alpha << 24);

        static double Luminance(uint c)
        {
            double Part(int shift)
            {
                double v = ((c >> shift) & 255) / 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            return 0.2126 * Part(16) + 0.7152 * Part(8) + 0.0722 * Part(0);
        }

        static double Ratio(double x, double y) => (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);

        /// <summary>Contrast from 1 (the same colour) to 21 (black on white).</summary>
        internal static double Contrast(uint a, uint b) => Ratio(Luminance(a), Luminance(b));

        internal static uint ProtectionInk(Palette p) => p.Light ? 0xFF1457C4 : 0xFF75C4FF;

        // Chart colours are bright on dark surfaces. Keep small file silhouettes legible on light lists too.
        internal static uint ItemInk(Palette p, FileCategory category) => category == FileCategory.Other ? p.Text2 :
            Clear(FileTypes.Color(category), p.Text, 3, p.Card, p.Panel, Over(p.Selection, p.Card));

        /// <summary>The first colour on the way from one to another that stands at <paramref name="ratio"/> to 1 or
        /// more against every surface it is drawn on.</summary>
        static uint Clear(uint from, uint to, double ratio, uint first, uint second, uint third)
        {
            double a = Luminance(first), b = Luminance(second), d = Luminance(third);
            for (int step = 0; step < 40; step++)
            {
                uint c = Mix(from, to, step / 40.0);
                double candidate = Luminance(c);
                if (Ratio(candidate, a) >= ratio && Ratio(candidate, b) >= ratio && Ratio(candidate, d) >= ratio) return c;
            }
            return to;
        }

        /// <summary>
        /// What must be found before it can be used, the same way in every look: the thumb of a scroll bar and the
        /// outline of a box to type in are the look's own line colour taken towards its text until they stand at 3 to
        /// 1 against what is behind them - the guidelines' measure for the parts of a control (a card's line may be
        /// fainter: nothing is lost when it is not seen). The selected segment gets an accent outline at 3 to 1
        /// or more against its fill and the surrounding background.
        ///
        /// The words that say good, careful and danger stand on the page, the side panel and a card, and on their own
        /// soft tint over each (the title bar's Fast scan pill, a scan's badge, a drive's health): each is taken
        /// towards the text until it stands at 4.5 to 1 on all of them, so a look whose surfaces already allow that
        /// keeps the colour as it is.
        /// </summary>
        static Palette WithControls(Palette p)
        {
            p.Thumb = Clear(p.Border, p.Text, 3, p.Bg, p.Panel, p.Card);
            p.ThumbHover = Mix(p.Thumb, p.Text, 0.25);
            p.ThumbDrag = Mix(p.Thumb, p.Text, 0.5);
            p.FieldLine = Clear(p.Border, p.Text, 3, p.Panel, p.SegHost, p.Card);
            p.SegOnLine = Clear(p.Accent, p.Text, 3, p.SegHost, p.SegOn, p.Card);
            uint Readable(uint colour, uint soft) => Clear(colour, p.Text, 4.5, Over(soft, p.Bg), Over(soft, p.Panel), Over(soft, p.Card));
            p.Success = Readable(p.Success, p.SuccessSoft);
            p.Warning = Readable(p.Warning, p.WarningSoft);
            p.DangerText = Readable(p.DangerText, p.DangerSoft);
            return p;
        }

        /// <summary>A colour seen through (its alpha) on an opaque one: what the eye gets.</summary>
        static uint Over(uint colour, uint under) => Mix(under, colour, (colour >> 24) / 255.0);

        /// <summary>
        /// The marks of what a pattern found - Search's matches, and the groups of a regular expression in Search and
        /// in Rename's preview.  Tints [0] the match, the look's own accent seen through, and [1] to [4] the groups,
        /// in four hues that differ from that accent, from each other and from Rename's red and green (of blue,
        /// violet, rose, amber and cyan, the one nearest the accent is left out).  Seen through, so a row's own colour
        /// - picked, pointed at - still shows; the letters on them are the look's own text colour, at 7 to 1 and more
        /// (the fixtures measure it).  Tints alone are too alike to tell four groups apart, so each group is also
        /// underlined in its hue at full strength: Lines [0] to [3].
        /// </summary>
        internal static (uint[] Tints, uint[] Lines) MarkColours(Palette p)
        {
            // the amber a shade deep enough for its line to stand at 3 to 1 on Mist's card, which is not white
            uint[] hues = p.Light ? new uint[] { 0xFF2F6FE0, 0xFF7B4FD6, 0xFFD6408A, 0xFFBA790D, 0xFF0E8FA6 }
                                  : new uint[] { 0xFF6EA8FF, 0xFFB38CFF, 0xFFFF7AB8, 0xFFF2B45A, 0xFF4FD8E8 };
            int nearest = 0, best = int.MaxValue;
            for (int i = 0; i < hues.Length; i++)
            {
                int distance = 0;
                for (int shift = 0; shift <= 16; shift += 8)
                {
                    int delta = (int)((hues[i] >> shift) & 255) - (int)((p.Accent >> shift) & 255);
                    distance += delta * delta;
                }
                if (distance < best) { best = distance; nearest = i; }
            }
            const uint through = 0x45;
            var tints = new uint[hues.Length];
            var lines = new uint[hues.Length - 1];
            tints[0] = Alpha(p.Accent, through);
            for (int i = 0, j = 0; i < hues.Length; i++)
            {
                if (i == nearest) continue;
                lines[j] = hues[i];
                tints[++j] = Alpha(hues[i], through);
            }
            return (tints, lines);
        }

        /// <summary>
        /// A look from the colours that make it one - its surfaces from the window's own to a raised one, its two
        /// lines, its three text colours, its accent and its link colour, and the fill of its main button.  The other
        /// forty follow from these the same way in every look (a hover is the card a step towards the raised surface,
        /// a soft accent is the accent seen through, a scrim is the window's colour seen through...).
        /// </summary>
        static Palette Make(string name, string about, bool light, uint bg, uint panel, uint card, uint elevated, uint border, uint line,
                            uint text, uint text2, uint muted, uint accent, uint accent2, uint button, uint second = 0)
        {
            var from = light ? SandAndFoam : DeepTide;
            const uint white = 0xFFFFFFFF, black = 0xFF000000;
            uint hover = light ? Mix(accent, black, 0.12) : Mix(accent, white, 0.3);
            return WithControls(new Palette
            {
                Name = name, About = about, Light = light,
                Bg = bg, Panel = panel, Card = card, CardHover = Mix(card, elevated, 0.5), Elevated = elevated, Border = border, Line = line,
                Text = text, Text2 = text2, Muted = muted,
                Accent = accent, AccentHover = hover, Accent2 = accent2,
                // a row picked, and one pointed at: seen through, and in a light look a fifth and a twelfth of the
                // colour - less was a tint on white that had to be looked for
                AccentSoft = Alpha(accent, light ? 0x1Au : 0x22u), Selection = Alpha(accent, light ? 0x33u : 0x2Eu),
                PrimaryA = accent, PrimaryB = second != 0 ? second : accent2, PrimaryInk = light ? white : Mix(accent, black, 0.86),
                ButtonFill = button, ButtonInk = white,
                Success = from.Success, SuccessSoft = from.SuccessSoft, Warning = from.Warning, WarningSoft = from.WarningSoft,
                Danger = from.Danger, DangerSoft = from.DangerSoft, DangerText = from.DangerText, DangerBorder = from.DangerBorder,
                Hover = light ? Alpha(text, 0x14) : 0x12FFFFFF, Press = light ? Alpha(text, 0x24) : 0x20FFFFFF,
                HeroA = Mix(light ? bg : card, accent, light ? 0.10 : 0.09), HeroB = Mix(light ? bg : card, accent2, light ? 0.08 : 0.07),
                HeroBorder = Mix(border, accent, 0.18),
                Track = Mix(card, text, light ? 0.09 : 0.08), Bucket = Mix(card, text, light ? 0.20 : 0.17),
                Scrim = Alpha(bg, 0xB3), ScrimStrong = Alpha(bg, 0xE6),
                ToastBg = light ? text : from.ToastBg, ToastText = light ? card : from.ToastText, ToastIcon = from.ToastIcon,
                AppBadge = hover, Folder = from.Folder, File = Mix(muted, text2, 0.5), Meta = muted,
                TipBack = Alpha(light ? text : elevated, 0xF0), ChartHover = light ? text : white,
                SegHost = light ? elevated : panel, SegOn = light ? card : Mix(elevated, text, 0.07),
                TreeHead = Mix(elevated, text, 0.05), TreeFrame = light ? Mix(border, text, 0.08) : card,
                DiffGone = from.DiffGone, DiffGoneText = from.DiffGoneText, DiffAdd = from.DiffAdd, DiffAddText = from.DiffAddText,
            });
        }

        // Classic is a complete theme. Choosing it leaves both saved palettes alone.
        internal static readonly Palette Classic = WindowsClassic();

        static Palette WindowsClassic()
        {
            var p = Make("Classic", "White lists, pale toolbars and thin dividers", true,
                0xFFF5F6F7, 0xFFFAFAFA, 0xFFFFFFFF, 0xFFF3F3F3, 0xFFB6BCC2, 0xFFDFE2E5,
                0xFF141414, 0xFF31363B, 0xFF505860, 0xFF0067B8, 0xFF005CA4, 0xFF0067B8, 0xFF0067B8);
            p.HeroA = p.HeroB = p.SegHost = p.Card;
            p.HeroBorder = p.Border;
            p.Selection = 0xFFC1E3FF;
            p.SegOn = p.AccentSoft = 0xFFE0EFFB;
            p.Hover = 0x200078D7;
            p.Press = 0x320078D7;
            p.Folder = 0xFFDA9410;
            return WithControls(p);
        }

        internal static readonly Palette ClassicDark = Make("Classic dark", "Charcoal lists and thin dividers", false,
            0xFF1B1B1B, 0xFF202020, 0xFF212121, 0xFF2D2D2D, 0xFF505050, 0xFF383838,
            0xFFF5F5F5, 0xFFDDDDDD, 0xFFAAAAAA, 0xFF65BAFF, 0xFF65BAFF, 0xFF0067AE);

        /// <summary>The dark looks, the easiest to read first: it is the one the app starts with.</summary>
        static readonly Palette[] Darks =
        {
            Make("Graphite", "Soft charcoal and bright text: the easiest to read", false,
                0xFF0F1318, 0xFF13181E, 0xFF181E26, 0xFF232B35, 0xFF3A4553, 0xFF2A333E, 0xFFF1F5F9, 0xFFC5CFDA, 0xFFA0ACB9, 0xFF5CD3E6, 0xFF7ABFFF, 0xFF0E8190),
            DeepTide,
            Make("Studio", "Charcoal editor panels with a clear blue accent", false,
                0xFF1E1E1E, 0xFF252526, 0xFF29292B, 0xFF353538, 0xFF515155, 0xFF414145, 0xFFF3F3F3, 0xFFD4D4D4, 0xFFB4B4B4, 0xFF65BAFF, 0xFF4EC9B0, 0xFF0067AE),
            Make("Nord", "Cool slate with ice blue and sea green", false,
                0xFF1A1F28, 0xFF1F2530, 0xFF242A35, 0xFF313946, 0xFF58657D, 0xFF434C5E, 0xFFF8FAFC, 0xFFE5E9F0, 0xFFA5B4C6, 0xFF88C0D0, 0xFF8FBCBB, 0xFF36677C),
            Make("Dracula", "Indigo editor panels with violet and pink", false,
                0xFF1E1E29, 0xFF23242F, 0xFF282A36, 0xFF36394B, 0xFF565C78, 0xFF44475A, 0xFFF8F8F2, 0xFFE2DEEF, 0xFFB6AFC8, 0xFFBD93F9, 0xFFFF79C6, 0xFF7442B1),
            Make("Midnight", "Black, with the most contrast", false,
                0xFF000000, 0xFF07090B, 0xFF0D1014, 0xFF191E24, 0xFF3C4651, 0xFF252C34, 0xFFFFFFFF, 0xFFD5DCE4, 0xFFAEB8C3, 0xFF66DDEE, 0xFF8AC8FF, 0xFF0E8190),
            Make("Ember", "Warm charcoal and amber", false,
                0xFF15110E, 0xFF1A1512, 0xFF201A16, 0xFF2D2520, 0xFF4A3E35, 0xFF352C26, 0xFFF6F1EB, 0xFFD2C7BB, 0xFFAFA294, 0xFFF2B45A, 0xFFF5A26B, 0xFFA85A1C),
        };

        /// <summary>The light looks, the easiest to read first.</summary>
        static readonly Palette[] Lights =
        {
            // no surface white: the side panel, title bar and status bar a sea-grey, the page a step lighter and the
            // cards a step lighter again - nothing glares, and the text still stands at 7 to 1 and more everywhere
            Make("Mist", "Soft sea-gray and ink: the easiest to read", true,
                0xFFE8EDF0, 0xFFE1E7EB, 0xFFF3F6F7, 0xFFD9E0E5, 0xFFB9C5CE, 0xFFD0D8DE, 0xFF13202A, 0xFF2F3C48, 0xFF3A4652, 0xFF0A6C84, 0xFF155EB0, 0xFF0A6C84),
            Make("Paper", "Bright white and ink", true,
                0xFFF2F4F7, 0xFFFAFBFC, 0xFFFFFFFF, 0xFFE8ECF0, 0xFFC4CDD6, 0xFFDDE2E8, 0xFF101820, 0xFF36424F, 0xFF455260, 0xFF0A6C84, 0xFF155EB0, 0xFF0A6C84),
            SandAndFoam,
            Make("Studio light", "White editor panels and blue controls", true,
                0xFFF3F3F3, 0xFFECECEC, 0xFFFFFFFF, 0xFFE4E4E4, 0xFFBCBCBC, 0xFFD5D5D5, 0xFF1E1E1E, 0xFF333333, 0xFF525252, 0xFF005A9E, 0xFF00685B, 0xFF0067AE),
            Make("Solarized", "Warm ivory with teal and blue", true,
                0xFFFDF6E3, 0xFFEEE8D5, 0xFFFFFBEF, 0xFFE9E2CD, 0xFFB8B19D, 0xFFDAD5C2, 0xFF002B36, 0xFF073642, 0xFF405A61, 0xFF006C68, 0xFF17659B, 0xFF066662),
            Make("Sepia", "Warm paper, gentle in the evening", true,
                0xFFF3ECDD, 0xFFF8F2E6, 0xFFFCF8EF, 0xFFEAE0CC, 0xFFCDBFA5, 0xFFE0D5BF, 0xFF2B2118, 0xFF4E4133, 0xFF5F5244, 0xFF8A4B12, 0xFF1D6385, 0xFF8A4B12, 0xFF5F3411),
            Make("Frost", "Cool blue-gray and a clear blue", true,
                0xFFE9EEF5, 0xFFF3F6FA, 0xFFFFFFFF, 0xFFDEE6F0, 0xFFBECBDB, 0xFFD5DEE9, 0xFF0E1A2B, 0xFF33445A, 0xFF4A5B71, 0xFF2F5FD0, 0xFF1A56C4, 0xFF2F5FD0),
        };

        /// <summary>The dark look and the light look chosen in Settings, by name.  A name that is none of them - or
        /// none at all, as before anybody chose - is the first of its list.</summary>
        public static string DarkName = "", LightName = "";

        /// <summary>The looks to choose from, the default first.</summary>
        internal static IReadOnlyList<Palette> Looks(bool light) => light ? Lights : Darks;

        internal static Palette Find(bool light, string name)
        {
            foreach (var p in Looks(light))
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p;
            return Looks(light)[0];
        }

        static Palette _applied;
        /// <summary>True when Windows is set to show apps in light mode (Settings > Personalisation > Colours).</summary>
        public static bool WindowsPrefersLight()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return k?.GetValue("AppsUseLightTheme") is int v && v != 0;
            }
            catch { return false; }
        }

        static bool _watching;

        /// <summary>Puts the colours of <paramref name="mode"/> in place: the dark look or the light look chosen
        /// (<see cref="DarkName"/>, <see cref="LightName"/>).  Returns true when the colours changed.</summary>
        public static bool Apply(ThemeMode mode)
        {
            Mode = mode;
            bool light = mode == ThemeMode.Classic || mode == ThemeMode.Light || (mode == ThemeMode.System && WindowsPrefersLight());
            var p = mode == ThemeMode.Classic ? Classic : mode == ThemeMode.ClassicDark ? ClassicDark : Find(light, light ? LightName : DarkName);
            bool changed = !ReferenceEquals(p, _applied);
            _applied = p;
            IsLight = light;
            if (mode == ThemeMode.System && !_watching)
            {
                _watching = true;
                // follow Windows when the user switches between light and dark there
                SystemEvents.UserPreferenceChanged += (s, e) =>
                {
                    if (e.Category != UserPreferenceCategory.General || Mode != ThemeMode.System) return;
                    Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (Mode == ThemeMode.System && WindowsPrefersLight() != IsLight && Apply(ThemeMode.System)) Changed?.Invoke();
                    }));
                };
            }
            if (!changed) return false;
            Branches = light ? LightBranches : DarkBranches;
            var res = Application.Current?.Resources;
            // XAML refers to these by name (DynamicResource) and so follows a new brush by itself; pages built in code
            // hold Live copies, which are recoloured at the end
            void Put(string key, uint argb)
            {
                if (res != null) res[key] = B(argb);
            }
            Brush Share(string key, uint argb)
            {
                var brush = B(argb);
                if (res != null) res[key] = brush;
                return brush;
            }
            void PutGradient(string key, uint a, uint b, Point start, Point end)
            {
                if (res != null) res[key] = Gradient(a, b, start, end);
            }
            bool classic = p == Classic || p == ClassicDark;
            if (res != null)
            {
                res["HeadingSize"] = classic ? 20d : 26d;
                res["SettingsInset"] = classic ? new Thickness(16, 12, 0, 0) : new Thickness(24, 18, 0, 0);
            }
            Put("TitleFill", classic ? p.Card : p.Panel);
            Put("Bg", p.Bg);
            Put("Panel", p.Panel);
            Put("FieldBackground", p == Classic ? p.Card : p.Panel);
            Surface = Share("CardBg", p.Card);
            Put("CardHover", p.CardHover);
            Elevated = Share("Elevated", p.Elevated);
            Put("BorderBrush", p.Border);
            // a card's edge: in a dark look the line a little nearer the card, so the cards sit together without a
            // drawn frame round each; a light look keeps its line, which is already faint against the page
            Put("CardLine", classic ? p.Line : p.Light ? p.Border : Mix(p.Card, p.Border, 0.62));
            Line = Share("Line", p.Line);
            Text = Share("Text", p.Text);
            Text2 = Share("Text2", p.Text2);
            Muted = Share("Muted", p.Muted);
            Accent = Share("Accent", p.Accent);
            Put("Accent2", p.Accent2);
            Put("AccentHover", p.AccentHover);
            Put("AccentSoft", p.AccentSoft);
            Put("FocusOutline", p == Classic ? p.Accent : p.Light ? 0xFF087A90 : 0xFF4FD8E8);
            Put("SelectionBg", p.Selection);
            Put("PrimaryInk", p.PrimaryInk);
            Put("ButtonFill", p.ButtonFill);
            Put("ButtonInk", p.ButtonInk);
            Put("Success", p.Success);
            Put("SuccessSoft", p.SuccessSoft);
            Warning = Share("Warning", p.Warning);
            Put("WarningSoft", p.WarningSoft);
            Put("DangerBrush", p.Danger);
            Put("DangerSoft", p.DangerSoft);
            Put("DangerText", p.DangerText);
            Put("DangerBorder", p.DangerBorder);
            Put("HoverOverlay", p.Hover);
            Put("PressOverlay", p.Press);
            Put("HeroBorder", p.HeroBorder);
            Track = Share("Track", p.Track);
            Put("Scrim", p.Scrim);
            Put("ScrimStrong", p.ScrimStrong);
            Put("ToastBg", p.ToastBg);
            Put("ToastText", p.ToastText);
            Put("ToastIcon", p.ToastIcon);
            Put("ScrollThumbBrush", p.Thumb);
            Put("ScrollThumbHover", p.ThumbHover);
            Put("ScrollThumbDrag", p.ThumbDrag);
            Put("AppBadgeText", p.AppBadge);
            Put("SegmentHostBg", p.SegHost);
            Put("SegmentOn", p.SegOn);
            Put("SegmentOnLine", p.SegOnLine);
            Put("FieldLine", p.FieldLine);
            Folder = Share("FolderIcon", p.Folder);
            File = Share("FileIcon", p.File);
            Meta = Share("MetaIcon", p.Meta);
            Put("ItemProtection", ProtectionInk(p));
            foreach (var category in FileTypes.All) Put("ItemInk" + category, ItemInk(p, category));
            Put("DiffGone", p.DiffGone);
            Put("DiffGoneText", p.DiffGoneText);
            Put("DiffAdd", p.DiffAdd);
            Put("DiffAddText", p.DiffAddText);
            var (tints, lines) = MarkColours(p);
            Put("MatchMark", tints[0]);
            for (int i = 1; i < tints.Length; i++) Put("GroupMark" + i, tints[i]);
            for (int i = 0; i < lines.Length; i++) Put("GroupLine" + (i + 1), lines[i]);
            PutGradient("AccentGradient", p.PrimaryA, p.PrimaryB, new Point(0, 0), new Point(1, 1));
            PutGradient("AccentGradientH", p.PrimaryA, p.PrimaryB, new Point(0, 0), new Point(1, 0));
            PutGradient("HeroGradient", p.HeroA, p.HeroB, new Point(0, 0), new Point(1, 1));

            Bucket = B(p.Bucket);
            TipBack = B(p.TipBack);
            TipText = B(0xFFF2F7FA);
            OnDark = B(0xF0FFFFFF);
            OnDarkSoft = B(0xBEFFFFFF);
            OnLight = B(0xEB0C1E2C);
            OnLightSoft = B(0xAF0C1E2C);
            FlatHover = B(light ? 0x140C1E2Cu : 0x12FFFFFFu);
            HoverTint = B(light ? 0x4CFFFFFFu : 0x3DFFFFFFu);
            HoverPen = Pen(B(p.ChartHover), 1.5);
            SelectPen = Pen(Accent, 2);
            uint zoomColour = IsLight ? 0xFF2454CE : 0xFF759BFF;
            MapZoomPen = Pen(Share("MapZoom", zoomColour), 2);
            SurfaceArgb = p.Card;
            ElevatedArgb = p.Elevated;
            BucketArgb = p.Bucket;
            LineArgb = p.Line;
            AccentArgb = p.Accent;
            TreeHeadArgb = p.TreeHead;
            TreeFrameArgb = p.TreeFrame;
            AccentColor = Visuals.FromArgb(p.Accent);
            SurfaceColor = Visuals.FromArgb(p.Card);
            WaterColor = Visuals.FromArgb(p.PrimaryB);
            WaterInkColor = Visuals.FromArgb(p.PrimaryInk);
            RecolorLive();
            return true;
        }

        static Brush Gradient(uint a, uint b, Point start, Point end)
        {
            var g = new LinearGradientBrush(Visuals.FromArgb(a), Visuals.FromArgb(b), start, end);
            g.Freeze();
            return g;
        }

        static Brush B(uint argb)
        {
            var b = new SolidColorBrush(Visuals.FromArgb(argb));
            b.Freeze();
            return b;
        }

        // ------------------------------------------------------------------ brushes for pages built in code

        static readonly Dictionary<string, Brush> LiveBrushes = new Dictionary<string, Brush>();
        static readonly List<Pen> LiveBrushHolders = new List<Pen>();

        /// <summary>
        /// The theme's brush of this name ("Text", "CardBg", "FolderIcon", ...) for a page built in code: it changes
        /// colour with the theme, so whatever is drawn with it follows a theme switch without being built again.
        /// (The brushes in the app's resources cannot do that: WPF freezes them as soon as they are used, so a switch
        /// puts new ones there - which XAML, referring to them by name, follows, but a page built in code would not.)
        /// One copy per name, kept here and recoloured by <see cref="Apply"/>; for use on the window's thread.
        /// </summary>
        public static Brush Live(string key)
        {
            if (LiveBrushes.TryGetValue(key, out var b)) return b;
            if (!(Application.Current?.TryFindResource(key) is Brush current)) return null;
            b = current.CloneCurrentValue();   // a copy of its own, not frozen
            // A brush that is not frozen knows what uses it, to tell it of a change.  WPF keeps several users weakly
            // but a single one strongly - and these brushes live as long as the app does, so the one page drawing
            // with a colour (the sunburst, with the file icon's) stayed in memory with its scan after the window had
            // gone to the notification area.  A first user that is never let go of - a pen nothing draws with - makes
            // every real user one of several.
            LiveBrushHolders.Add(new Pen(b, 1));
            LiveBrushes[key] = b;
            return b;
        }

        static void RecolorLive()
        {
            foreach (var kv in LiveBrushes)
            {
                var now = Application.Current?.TryFindResource(kv.Key);
                if (kv.Value is SolidColorBrush s && now is SolidColorBrush n) s.Color = n.Color;
                else if (kv.Value is GradientBrush g && now is GradientBrush ng && g.GradientStops.Count == ng.GradientStops.Count)
                    for (int i = 0; i < g.GradientStops.Count; i++) g.GradientStops[i].Color = ng.GradientStops[i].Color;
            }
        }

        static Pen Pen(Brush b, double thickness)
        {
            var p = new Pen(b, thickness);
            p.Freeze();
            return p;
        }
    }
}
