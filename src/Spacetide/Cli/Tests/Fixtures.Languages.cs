using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.UI;

namespace Spacetide.Cli
{
    static partial class Fixtures
    {
        static void LanguageFixture(StringBuilder sb, string dir)
        {
            var pt = CultureInfo.GetCultureInfo("pt-PT");
            var de = CultureInfo.GetCultureInfo("de-AT");
            Check(sb, Words.Resolve("", pt, de) == "pt" && Words.Resolve("en", pt, de) == "en" &&
                Words.Resolve("unknown", CultureInfo.InvariantCulture, de) == "de" &&
                Words.Resolve("", CultureInfo.GetCultureInfo("fi-FI"), de) == "en",
                "language follows the Windows UI, supports overrides and falls back to English");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, "settings.ini");
            foreach (var choice in Words.Languages)
            {
                var settings = new Settings { DisplayLanguage = choice.Code };
                File.WriteAllLines(file, settings.Entries().Select(kv => kv.Key + "=" + kv.Value));
                Check(sb, Settings.Read(file).DisplayLanguage == choice.Code, "language setting round trips for " + choice.Code);
                if (choice.Code == "en") continue;
                var labels = Words.Read(choice.Code);
                Check(sb, labels["Settings"] != "Settings" && labels["Display language"] != "Display language" &&
                    labels.Values.All(value => !string.IsNullOrWhiteSpace(value)), "read complete language pack for " + choice.Code);
            }
        }
    }
}
