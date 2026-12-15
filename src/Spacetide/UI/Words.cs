using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Windows.Markup;

namespace Spacetide.UI
{
    /// <summary>Only labels and messages go through this lookup. Paths, queries and saved identifiers stay literal.</summary>
    internal static class Words
    {
        internal static readonly (string Label, string Code)[] Languages =
        {
            ("English", "en"), ("العربية", "ar"), ("Deutsch", "de"), ("Español", "es"),
            ("Français", "fr"), ("हिन्दी", "hi"), ("Bahasa Indonesia", "id"), ("Italiano", "it"),
            ("日本語", "ja"), ("한국어", "ko"), ("Português (Brasil)", "pt"), ("Русский", "ru"),
            ("简体中文", "zh"), ("বাংলা", "bn"), ("Čeština", "cs"), ("فارسی", "fa"),
            ("Bahasa Melayu", "ms"), ("Nederlands", "nl"), ("Polski", "pl"), ("Svenska", "sv"),
            ("ไทย", "th"), ("Türkçe", "tr"), ("Українська", "uk"), ("اردو", "ur"), ("Tiếng Việt", "vi")
        };

        static Dictionary<string, string> _labels;
        internal static bool Translated => _labels != null;

        internal static string Preference(string code)
        {
            foreach (var language in Languages)
                if (string.Equals(language.Code, code, StringComparison.OrdinalIgnoreCase)) return language.Code;
            return "";
        }

        internal static string Resolve(string preference, CultureInfo display, CultureInfo installed)
        {
            string code = Preference(preference);
            if (code != "") return code;
            var windows = display == CultureInfo.InvariantCulture ? installed : display;
            code = Preference(windows.TwoLetterISOLanguageName);
            return code == "" ? "en" : code;
        }

        // Capture the choice once per launch, before WPF creates the window or its controls. Regional
        // number and date formats remain independent of the language used for the interface.
        internal static void Initialize(string preference)
        {
            string code = Resolve(preference, CultureInfo.CurrentUICulture, CultureInfo.InstalledUICulture);
            _labels = code == "en" ? null : Read(code);
        }

        internal static Dictionary<string, string> Read(string code)
        {
            var labels = new Dictionary<string, string>(StringComparer.Ordinal);
            using var english = Open("en");
            using var translated = Open(code);
            while (english.ReadLine() is string key)
            {
                string label = translated.ReadLine();
                if (label == null) throw new InvalidDataException("Missing label in " + code);
                labels.Add(key, label.Length == 0 ? key : label);
            }
            if (translated.ReadLine() != null) throw new InvalidDataException("Extra label in " + code);
            return labels;
        }

        static StreamReader Open(string code)
        {
            var stream = typeof(Words).Assembly.GetManifestResourceStream("Languages." + code);
            return new StreamReader(new DeflateStream(stream, CompressionMode.Decompress));
        }

        internal static string Age(long time)
        {
            string age = Core.Format.Age(time);
            if (_labels == null || age.Length == 0) return age;
            return age == "just now" || age == "yesterday" ? Get(age) : Core.Format.FromFileTime(time).ToLocalTime().ToString("g");
        }

        internal static string Get(string english) =>
            _labels != null && english != null && _labels.TryGetValue(english, out string label) ? label : english;
    }

    [MarkupExtensionReturnType(typeof(string))]
    public sealed class TrExtension : MarkupExtension
    {
        readonly string _english;
        public TrExtension(string english) => _english = english;
        public override object ProvideValue(IServiceProvider serviceProvider) => Words.Get(_english);
    }
}
