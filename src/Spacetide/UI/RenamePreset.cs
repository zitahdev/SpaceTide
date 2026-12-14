using System;
using System.IO;
using System.Linq;
using System.Text;
using Spacetide.Core.Organize;
using Spacetide.Core.Rename;

namespace Spacetide.UI
{
    // Only rule settings belong here. No file list, sample name, selection or rename history.
    internal sealed class RenamePreset
    {
        internal const int NameLimit = 60;
        internal const string Prefix = "RenamePreset.";
        internal readonly string Name, Key, Value;
        readonly Rule[] _rules;
        internal int Count => _rules.Length;
        internal Rule[] CopyRules() => _rules.Select(r => r.Copy()).ToArray();

        // One stable, case-insensitive key per name lets Settings merge edits from other windows.
        internal RenamePreset(string name, Rule[] rules)
        {
            Name = name;
            Key = Prefix + BitConverter.ToString(Encoding.UTF8.GetBytes(name.ToUpperInvariant()));
            _rules = rules;
            using var bytes = new MemoryStream();
            using var w = new BinaryWriter(bytes);
            w.Write((byte)1);
            w.Write(name);
            w.Write(rules.Length);
            foreach (var r in rules)
            {
                w.Write((byte)r.Kind);
                w.Write((byte)r.Of);
                w.Write((byte)r.Case);
                w.Write((r.On ? 1 : 0) | (r.MatchCase ? 2 : 0) | (r.Pattern ? 4 : 0) | (r.KeepSpaces ? 8 : 0) |
                        (r.WholeName ? 16 : 0) | (r.AtEnd ? 32 : 0) | (r.PerFolder ? 64 : 0));
                w.Write(r.Count);
                w.Write(r.Start);
                w.Write(r.Digits);
                w.Write(r.Text);
                w.Write(r.With);
                w.Write(r.FromExtensions);
            }
            Value = Convert.ToBase64String(bytes.GetBuffer(), 0, (int)bytes.Length);
        }

        internal static bool ValidName(string name) => !string.IsNullOrWhiteSpace(name) &&
            name.Length <= NameLimit && !name.Any(char.IsControl);

        internal static RenamePreset Read(string encoded)
        {
            try
            {
                using var bytes = new MemoryStream(Convert.FromBase64String(encoded));
                using var reader = new BinaryReader(bytes, new UTF8Encoding(false, true));
                if (reader.ReadByte() != 1) return null;
                string name = reader.ReadString();
                int expected = reader.ReadInt32();
                if (!ValidName(name) || expected < 1) return null;
                var rules = new System.Collections.Generic.List<Rule>();
                while (bytes.Position < bytes.Length)
                {
                    var kind = (RuleKind)reader.ReadByte();
                    var date = (DateOf)reader.ReadByte();
                    var mode = (CaseMode)reader.ReadByte();
                    int flags = reader.ReadInt32(), count = reader.ReadInt32(), start = reader.ReadInt32(), digits = reader.ReadInt32();
                    if (kind > RuleKind.Name || date > DateOf.Taken || mode > CaseMode.Sentence ||
                        (uint)flags > 127 || (uint)count > 255 || (uint)start > 9999999 || (uint)digits > 9) return null;
                    rules.Add(new Rule(kind)
                    {
                        Of = date, Case = mode, On = (flags & 1) != 0, MatchCase = (flags & 2) != 0,
                        Pattern = (flags & 4) != 0, KeepSpaces = (flags & 8) != 0, WholeName = (flags & 16) != 0,
                        AtEnd = (flags & 32) != 0, PerFolder = (flags & 64) != 0,
                        Count = count, Start = start, Digits = digits,
                        Text = reader.ReadString(), With = reader.ReadString(), FromExtensions = reader.ReadString()
                    });
                }
                return rules.Count == expected ? new RenamePreset(name, rules.ToArray()) : null;
            }
            catch (Exception ex) when (ex is FormatException || ex is IOException || ex is ArgumentException)
            {
                return null; // Ignore one damaged entry without losing other presets or preferences.
            }
        }
    }
}
