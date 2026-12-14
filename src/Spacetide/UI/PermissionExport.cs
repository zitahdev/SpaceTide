using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Packaging;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using Spacetide.Core;
using Spacetide.UI.Views;

namespace Spacetide.UI
{
    internal static class PermissionExport
    {
        static readonly string[] Headers = { "Path", "Owner", "Owner SID", "Inheritance", "Account", "Account SID", "Type",
            "Explicit permissions", "Inherited permissions", "Applies to", "Access mask", "Status" };

        internal static void Write(string destination, PermissionReport data, PermissionReport.MatchesView matches, CancellationToken token)
        {
            data.CheckVersion();
            ExploreView.WriteExport(destination, temp =>
            {
                var rows = Rows(data, matches, token);
                string ext = Path.GetExtension(destination).ToLowerInvariant();
                if (ext == ".xlsx") WriteWorkbook(temp, rows);
                else
                {
                    using var writer = new StreamWriter(temp, false, new UTF8Encoding(true), 65536);
                    switch (ext)
                    {
                        case ".csv":
                            writer.WriteLine(string.Join(",", Headers));
                            foreach (var row in rows) writer.WriteLine(string.Join(",", Array.ConvertAll(row, Csv)));
                            break;
                        case ".txt":
                            writer.WriteLine(string.Join("\t", Headers));
                            foreach (var row in rows) writer.WriteLine(string.Join("\t", Array.ConvertAll(row,
                                s => s?.Replace("\t", "\\t").Replace("\r", "\\r").Replace("\n", "\\n"))));
                            break;
                        case ".html":
                        case ".htm":
                            writer.Write("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>SpaceTide permission report</title>" +
                                "<style>body{font:14px system-ui}table{border-collapse:collapse}th,td{text-align:left;padding:.4em .7em;border:1px solid #aaa}th{position:sticky;top:0;background:#edf2f5}</style>" +
                                "<h1>SpaceTide permission report</h1><table><thead><tr>");
                            foreach (var header in Headers) writer.Write("<th scope=\"col\">" + header + "</th>");
                            writer.Write("</tr></thead><tbody>");
                            foreach (var row in rows)
                            {
                                writer.Write("<tr>");
                                foreach (var field in row) writer.Write("<td>" + WebUtility.HtmlEncode(field) + "</td>");
                                writer.WriteLine("</tr>");
                            }
                            writer.Write("</tbody></table></html>");
                            break;
                        default: throw new NotSupportedException("Choose an Excel, CSV, HTML or text report.");
                    }
                }
                token.ThrowIfCancellationRequested();
                data.CheckVersion();
            });
        }

        static string Csv(string field)
        {
            if (!string.IsNullOrEmpty(field) && char.IsWhiteSpace(field[0]))
            {
                string trimmed = field.TrimStart();
                if (trimmed.Length > 0 && "=+-@".IndexOf(trimmed[0]) >= 0) field = "'" + field;
            }
            return Export.Quote(field);
        }

        static IEnumerable<string[]> Rows(PermissionReport data, PermissionReport.MatchesView matches, CancellationToken token)
        {
            foreach (int index in matches.Rows)
            {
                token.ThrowIfCancellationRequested();
                var item = data.Items[index];
                var acl = item.Profile.Acl;
                var row = new string[Headers.Length];
                row[0] = data.Tree.GetPath(item.Node);
                if (acl != null)
                {
                    row[1] = data.Name(acl.Owner); row[2] = acl.Owner?.Value;
                    row[3] = acl.InheritanceEnabled ? "Enabled" : "Disabled";
                }
                if (acl == null || acl.Entries.Length == 0)
                {
                    row[11] = item.Profile.Error ?? acl.EmptyMessage;
                    yield return row;
                    continue;
                }
                foreach (var entry in acl.Entries)
                {
                    if (!data.Matches(entry, matches.Filter)) continue;
                    row[4] = data.Name(entry.Identity); row[5] = entry.Sid; row[6] = entry.Type;
                    row[7] = entry.Inherited ? null : entry.Rights; row[8] = entry.Inherited ? entry.Rights : null;
                    row[9] = entry.Scope; row[10] = entry.Mask == null ? null : "0x" + entry.AccessMask.ToString("X8");
                    yield return row;
                }
            }
        }

        const string SheetNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly Regex LiteralEscape = new Regex(@"_x[0-9a-fA-F]{4}_", RegexOptions.CultureInvariant);
        static string ExcelText(string value)
        {
            if (value.IndexOf("_x", StringComparison.Ordinal) >= 0) value = LiteralEscape.Replace(value, m => "_x005F" + m.Value);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if (XmlConvert.IsXmlChar(c)) continue;
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1])) { i++; continue; }
                value = value.Substring(0, i) + $"_x{(int)c:X4}_" + value.Substring(i + 1);
                i += 6;
            }
            return value;
        }

        static XmlWriter Xml(PackagePart part) => XmlWriter.Create(part.GetStream(FileMode.Create, FileAccess.Write),
            new XmlWriterSettings { CloseOutput = true, Encoding = new UTF8Encoding(false) });

        static void WriteWorkbook(string file, IEnumerable<string[]> rows)
        {
            const string type = "application/vnd.openxmlformats-officedocument.spreadsheetml.";
            using var package = Package.Open(file, FileMode.Create, FileAccess.ReadWrite);
            var book = package.CreatePart(new Uri("/xl/workbook.xml", UriKind.Relative), type + "sheet.main+xml", CompressionOption.Fast);
            package.CreateRelationship(book.Uri, TargetMode.Internal, RelNs + "/officeDocument", "rId1");
            using var data = rows.GetEnumerator();
            bool more = data.MoveNext();
            int sheets = 0;
            do
            {
                sheets++;
                var part = package.CreatePart(new Uri($"/xl/worksheets/sheet{sheets}.xml", UriKind.Relative), type + "worksheet+xml", CompressionOption.Fast);
                book.CreateRelationship(PackUriHelper.GetRelativeUri(book.Uri, part.Uri), TargetMode.Internal, RelNs + "/worksheet", "rId" + sheets);
                using var x = Xml(part);
                x.WriteStartElement("worksheet", SheetNs);
                x.WriteStartElement("sheetViews", SheetNs); x.WriteStartElement("sheetView", SheetNs); x.WriteAttributeString("workbookViewId", "0");
                x.WriteStartElement("pane", SheetNs); x.WriteAttributeString("ySplit", "1"); x.WriteAttributeString("topLeftCell", "A2");
                x.WriteAttributeString("state", "frozen"); x.WriteEndElement(); x.WriteEndElement(); x.WriteEndElement();
                x.WriteStartElement("cols", SheetNs);
                for (int i = 1; i <= Headers.Length; i++)
                {
                    x.WriteStartElement("col", SheetNs); x.WriteAttributeString("min", i.ToString(CultureInfo.InvariantCulture));
                    x.WriteAttributeString("max", i.ToString(CultureInfo.InvariantCulture)); x.WriteAttributeString("width", i == 1 ? "60" : "28");
                    x.WriteAttributeString("customWidth", "1"); x.WriteEndElement();
                }
                x.WriteEndElement();
                x.WriteStartElement("sheetData", SheetNs);
                void Row(string[] cells)
                {
                    x.WriteStartElement("row", SheetNs);
                    foreach (string cell in cells)
                    {
                        x.WriteStartElement("c", SheetNs); x.WriteAttributeString("t", "inlineStr");
                        x.WriteStartElement("is", SheetNs); x.WriteStartElement("t", SheetNs);
                        x.WriteAttributeString("xml", "space", null, "preserve");
                        if (!string.IsNullOrEmpty(cell)) x.WriteString(ExcelText(cell));
                        x.WriteEndElement(); x.WriteEndElement(); x.WriteEndElement();
                    }
                    x.WriteEndElement();
                }
                Row(Headers);
                int count = 1;
                while (more && count < 1048576) { Row(data.Current); count++; more = data.MoveNext(); }
                x.WriteEndElement();
                x.WriteStartElement("autoFilter", SheetNs); x.WriteAttributeString("ref", "A1:L" + count.ToString(CultureInfo.InvariantCulture));
                x.WriteEndElement(); x.WriteEndElement();
            } while (more);
            using var workbook = Xml(book);
            workbook.WriteStartElement("workbook", SheetNs);
            workbook.WriteStartElement("sheets", SheetNs);
            for (int i = 1; i <= sheets; i++)
            {
                string id = i.ToString(CultureInfo.InvariantCulture);
                workbook.WriteStartElement("sheet", SheetNs); workbook.WriteAttributeString("name", i == 1 ? "Permissions" : "Permissions " + id);
                workbook.WriteAttributeString("sheetId", id); workbook.WriteAttributeString("r", "id", RelNs, "rId" + id);
                workbook.WriteEndElement();
            }
            workbook.WriteEndElement(); workbook.WriteEndElement();
        }
    }
}
