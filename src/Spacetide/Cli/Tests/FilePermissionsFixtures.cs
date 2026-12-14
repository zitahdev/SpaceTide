using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Packaging;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Xml;
using Spacetide.Core;
using Spacetide.Core.Scanning;
using Spacetide.UI;

namespace Spacetide.Cli
{
    static class FilePermissionsFixtures
    {
        internal static void Run(StringBuilder report, string dir, Action<bool, string> check)
        {
            var guest = new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null);
            var rules = new FilePermissions(new RawSecurityDescriptor(
                "O:SYD:P(D;;WD;;;BG)(A;OICIIONPID;GRGX;;;S-1-5-21-111-222-333-4567)"));
            var deny = rules.Entries[0];
            var allow = rules.Entries[1];
            check(!rules.InheritanceEnabled && deny.Type == "Deny" && deny.Identity.Equals(guest)
                && deny.Rights.Contains("Change permissions") && deny.Scope == "Explicit (this item only)"
                && allow.Type == "Allow" && allow.Sid == "S-1-5-21-111-222-333-4567" && allow.Account == allow.Sid
                && allow.Rights == "Generic read, Generic execute" && allow.Scope == "Inherited (subfolders and files only, one level deep)",
                "Permissions retain entry order, SIDs, generic access, inheritance protection and propagation scope");

            var absent = new FilePermissions(new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent, guest, null, null, null));
            var empty = new FilePermissions(new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent, guest, null, null, new RawAcl(2, 0)));
            check(absent.Entries.Length == 0 && empty.Entries.Length == 0 && absent.EmptyMessage.Contains("no restrictions")
                && empty.EmptyMessage.Contains("No access is granted"), "Null and empty access lists have distinct meanings");

            var special = new RawAcl(GenericAcl.AclRevisionDS, 1);
            var objectType = new Guid("11111111-2222-3333-4444-555555555555");
            special.InsertAce(0, new ObjectAce(AceFlags.None, AceQualifier.AccessAllowed, 0x02000001, guest,
                ObjectAceFlags.ObjectAceTypePresent, objectType, Guid.Empty, true, null));
            var specialRow = new FilePermissions(new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent, guest, null, null, special)).Entries[0];
            check(specialRow.Type == "Allow (object callback)" && specialRow.Scope.Contains(objectType.ToString())
                && specialRow.Rights.Contains("read data") && specialRow.Rights.Contains("0x02000000"),
                "Object and callback restrictions and unrecognized rights remain visible");

            Directory.CreateDirectory(dir);
            try { FilePermissions.Read(dir); }
            catch (NotSupportedException)
            {
                string fs = VolumeInfo.ForPath(dir).FileSystem;
                check(!string.Equals(fs, "NTFS", StringComparison.OrdinalIgnoreCase), "Persistent ACLs unavailable on the fixture volume");
                return;
            }
            // Give this fixture a known ACL even when the temporary directory inherits a noncanonical one.
            using var identity = WindowsIdentity.GetCurrent();
            var security = new DirectorySecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new FileSystemAccessRule(identity.User, FileSystemRights.FullControl,
                InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(dir, security);
            dir = Directory.CreateDirectory(Path.Combine(dir, "report")).FullName;
            string file = Path.Combine(dir, "child.txt");
            File.WriteAllText(file, "sample");
            check(FilePermissions.Read(file).Owner != null, "The scratch file has a live owner");

            security = Directory.GetAccessControl(dir);
            security.AddAccessRule(new FileSystemAccessRule(guest, FileSystemRights.ReadAndExecute,
                InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit, PropagationFlags.None, AccessControlType.Allow));
            Directory.SetAccessControl(dir, security);
            var folder = FilePermissions.Read(dir);
            var child = FilePermissions.Read(file);
            check(folder.Entries.Any(e => e.Identity.Equals(guest) && e.Scope == "Explicit (this folder, subfolders and files)")
                && child.Entries.Any(e => e.Identity.Equals(guest) && e.Scope == "Inherited (this item only)")
                && child.Owner.Equals(File.GetAccessControl(file).GetOwner(typeof(SecurityIdentifier)))
                && child.ResolveAccounts().ContainsKey(guest), "Read a real folder and its child, including owner, inherited rules and account names");
            var acl = File.GetAccessControl(file);
            acl.SetAccessRuleProtection(true, true);
            // Windows makes the preserved inherited entries explicit when it writes the protected list.
            File.SetAccessControl(file, acl);
            acl = File.GetAccessControl(file);
            acl.PurgeAccessRules(guest);
            // The extra entries exercise a descriptor larger than the first buffer.
            for (int i = 0; i < 40; i++)
                acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier("S-1-5-21-111-222-333-" + (5000 + i)),
                    FileSystemRights.ReadData, AccessControlType.Allow));
            File.SetAccessControl(file, acl);
            var changed = FilePermissions.Read(file);
            check(!changed.InheritanceEnabled && changed.Entries.Length >= 41 && changed.Entries.All(e => e.Identity != guest)
                && changed.Entries.Any(e => e.Sid == "S-1-5-21-111-222-333-5039"),
                "Reopening reads the changed live ACL and every entry beyond the first buffer");
            try { FilePermissions.Read(Path.Combine(dir, "missing")); check(false, "Missing item reported"); }
            catch (Win32Exception ex) { check(ex.NativeErrorCode == 2, "Missing item reported separately from an empty access list"); }

            var ticks = new long[101];
            for (int i = 0; i < ticks.Length; i++)
            {
                long start = Stopwatch.GetTimestamp();
                FilePermissions.Read(dir);
                ticks[i] = Stopwatch.GetTimestamp() - start;
            }
            Array.Sort(ticks);
            report.AppendLine($"Permissions on a local folder ({folder.Entries.Length} entries, warm): " +
                $"{ticks[50] * 1000.0 / Stopwatch.Frequency:F3} ms median, {ticks[95] * 1000.0 / Stopwatch.Frequency:F3} ms p95 (101 reads, before name lookup)");
            Reports(dir, guest, check);
        }

        static void Reports(string dir, SecurityIdentifier guest, Action<bool, string> check)
        {
            string nested = Directory.CreateDirectory(Path.Combine(dir, "nested")).FullName;
            string special = Path.Combine(nested, "R&D_x0041_.txt");
            string gone = Path.Combine(nested, "moved.txt");
            foreach (string name in new[] { special, gone, Path.Combine(nested, "a"), Path.Combine(nested, "b") }) File.WriteAllText(name, "");
            var deny = File.GetAccessControl(special);
            deny.AddAccessRule(new FileSystemAccessRule(guest, FileSystemRights.WriteData, AccessControlType.Deny));
            File.SetAccessControl(special, deny);
            var tree = ScanEngine.Scan(new ScanOptions { Path = dir, Method = ScanMethod.Enumerate, LimitToFolder = true }, new ScanProgress(), default);
            File.Delete(gone);
            var selected = new[] { tree.FindByPath(dir) };
            PermissionReport Read(PermissionReport.Scope scope) => PermissionReport.Read(tree, selected, scope, false, new PermissionReport.Progress(), default);
            var folders = Read(PermissionReport.Scope.Folders);
            var direct = Read(PermissionReport.Scope.Children);
            var all = Read(PermissionReport.Scope.Everything);
            check(folders.Items.Length == 2 && direct.Items.Length == 3 && all.Items.Length == 7, "Report scopes cover the selected folder, immediate children and full branch");
            var shared = all.Items.Where(i => tree.GetName(i.Node) == "a" || tree.GetName(i.Node) == "b").ToArray();
            check(shared.Length == 2 && shared[0].Profile == shared[1].Profile, "Files with identical descriptors share one decoded profile");
            var filter = new PermissionReport.Filter { Account = guest.Value, Access = AceQualifier.AccessDenied, Permission = PermissionReport.Right.Write };
            var found = all.Find(filter, default);
            check(found.Rows.Count == 1 && tree.GetPath(all.Items[found.Rows[0]].Node) == special &&
                found.Summaries[all.Items[found.Rows[0]].Profile].Own.Contains("Deny W"), "Filter by account, deny and write on the same explicit rule");
            filter.Permission = PermissionReport.Right.Read;
            check(all.Find(filter, default).Rows.Count == 0, "An inherited allow cannot satisfy a denied read query");
            filter.Permission = PermissionReport.Right.Write;
            filter.Origin = PermissionReport.Source.Inherited;
            check(all.Find(filter, default).Rows.Count == 0, "Explicit permissions stay out of an inherited-only report");
            filter.Origin = PermissionReport.Source.Explicit;
            found = all.Find(filter, default);
            var errors = all.Find(new PermissionReport.Filter { ErrorsOnly = true }, default);
            check(errors.Rows.Count == 1 && tree.GetPath(all.Items[errors.Rows[0]].Node) == gone, "An unreadable report item retains its path and error");
            var protectedItems = all.Find(new PermissionReport.Filter { ProtectedOnly = true }, default);
            check(protectedItems.Rows.Count == 1 && tree.GetName(all.Items[protectedItems.Rows[0]].Node) == "child.txt", "A report can isolate items with inheritance disabled");
            var named = all.WithAccountNames(default);
            var person = named.Name(guest);
            check(person != guest.Value && named.Find(new PermissionReport.Filter { Account = person, Access = AceQualifier.AccessDenied }, default).Rows.Count == 1
                && named.Find(new PermissionReport.Filter { Owner = "absent-test-owner" }, default).Rows.Count == 0, "Resolved account and owner filters use the reported identities");
            string output = Path.Combine(dir, "permissions.");
            foreach (var ext in new[] { "xlsx", "csv", "html", "txt" }) PermissionExport.Write(output + ext, all, found, default);
            var csv = File.ReadAllLines(output + "csv");
            var txt = File.ReadAllLines(output + "txt");
            check(csv.Length == 2 && txt.Length == 2 && csv[1].Contains(special) && txt[1].Contains(guest.Value)
                && File.ReadAllText(output + "html").Contains("R&amp;D_x0041_.txt"), "CSV, text and escaped HTML export the matching ACE only");
            using (var workbook = Package.Open(output + "xlsx", FileMode.Open, FileAccess.Read))
            {
                var sheet = workbook.GetPart(new Uri("/xl/worksheets/sheet1.xml", UriKind.Relative));
                var xml = new XmlDocument();
                using (var stream = sheet.GetStream()) xml.Load(stream);
                check(xml.GetElementsByTagName("row").Count == 2 && xml.GetElementsByTagName("autoFilter").Count == 1 &&
                    xml.InnerText.Contains("R&D_x005F_x0041_.txt") && xml.InnerText.Contains(guest.Value) && xml.GetElementsByTagName("f").Count == 0,
                    "Excel workbook has a filterable header and literal text cells");
            }
            string original = File.ReadAllText(output + "csv");
            try { PermissionExport.Write(output + "csv", all, found, new CancellationToken(true)); check(false, "Canceled export stops"); }
            catch (OperationCanceledException) { check(File.ReadAllText(output + "csv") == original, "Canceled export preserves the previous report"); }
        }
    }
}
